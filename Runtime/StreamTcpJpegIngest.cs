using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace QuestVision.StreamUdp
{
	public sealed class StreamTcpJpegIngest
	{
		private TcpListener _listener;
		private TcpClient   _client;
		private Thread      _acceptThread;
		private Thread      _recvThread;
		private volatile bool _running;

		private readonly ConcurrentQueue<CompletedJpegFrame> _readyQueue = new();

		private long _lifetimeTcpConnections;
		private long _lifetimeTcpBytes;
		private long _lifetimeAssembledJpegFrames;
		private long _lifetimeDecodedJpegFrames;
		private readonly object _recvDiagLock = new();
		private string _lastRemoteEndPoint = "—";
		private string _lastPacketUtc       = "—";

		private int _listenPort;

		public bool LogEachTcpPacket { get; set; }
		public bool VerboseChunkLogs { get; set; }

		public bool TryStart(int listenPort, out string errorMessage)
		{
			errorMessage = null;
			_listenPort = listenPort;
			try
			{
				_listener = new TcpListener(IPAddress.Any, listenPort);
				_listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
				_listener.Start();
			}
			catch(Exception ex)
			{
				errorMessage = ex.Message;
				_listener = null;
				return false;
			}

			_running = true;
			_acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "WS-Accept" };
			_acceptThread.Start();
			return true;
		}

		public void Stop()
		{
			_running = false;
			try { _listener?.Stop(); } catch { }
			try { _client?.Close(); } catch { }

			_listener = null;
			_client = null;
			_acceptThread?.Join(500);
			_recvThread?.Join(500);
			_acceptThread = null;
			_recvThread = null;
		}

		public bool TryDequeue(out CompletedJpegFrame frame) => _readyQueue.TryDequeue(out frame);

		public void EvictStaleFrames()
		{
			while(_readyQueue.Count > 10)
				_readyQueue.TryDequeue(out _);
		}

		public void NotifyDecodedFrame() =>
			Interlocked.Increment(ref _lifetimeDecodedJpegFrames);

		public UdpReceiveDebugSnapshot GetSnapshot()
		{
			string lastEp, lastUtc;
			lock(_recvDiagLock)
			{
				lastEp = _lastRemoteEndPoint;
				lastUtc = _lastPacketUtc;
			}

			return new UdpReceiveDebugSnapshot
			{
				TotalUdpPackets = Volatile.Read(ref _lifetimeTcpConnections),
				TotalUdpBytes = Volatile.Read(ref _lifetimeTcpBytes),
				TotalAssembledJpegFrames = Volatile.Read(ref _lifetimeAssembledJpegFrames),
				TotalDecodedJpegFrames = Volatile.Read(ref _lifetimeDecodedJpegFrames),
				InFlightReassemblyFrames = 0,
				LastRemoteEndPoint = lastEp,
				LastPacketTimeUtc = lastUtc
			};
		}

		public bool HasReceivedAnyTcpPacket() => Volatile.Read(ref _lifetimeTcpConnections) > 0;

		private void AcceptLoop()
		{
			Debug.Log($"[Receiver] WebSocket AcceptLoop started on port {_listenPort}.");

			while(_running)
			{
				try
				{
					TcpClient newClient = _listener.AcceptTcpClient();
					Debug.Log($"[Receiver] TCP connection from {newClient.Client.RemoteEndPoint} — awaiting WebSocket handshake.");

					if(_client != null)
					{
						try { _client.Close(); } catch { }
						_recvThread?.Join(100);
					}

					_client = newClient;
					_recvThread = new Thread(ReceiveLoop) { IsBackground = true, Name = "WS-Recv" };
					_recvThread.Start(_client);
				}
				catch(SocketException ex)
				{
					if(!_running) break;
					if(ex.SocketErrorCode == SocketError.Interrupted) break;
					Debug.LogWarning($"[Receiver] WS Accept Error: {ex.Message}");
				}
				catch(Exception ex)
				{
					if(_running) Debug.LogWarning($"[Receiver] WS Accept Exception: {ex.Message}");
				}
			}

			Debug.Log("[Receiver] WebSocket AcceptLoop exited.");
		}

		private void ReceiveLoop(object clientObj)
		{
			TcpClient client = (TcpClient)clientObj;
			NetworkStream stream = client.GetStream();
			string remoteEp = client.Client.RemoteEndPoint?.ToString() ?? "Unknown";

			try
			{
				if(!TryPerformWebSocketHandshake(stream, out string handshakeErr))
				{
					Debug.LogWarning($"[Receiver] WebSocket handshake failed from {remoteEp}: {handshakeErr}");
					return;
				}

				Interlocked.Increment(ref _lifetimeTcpConnections);
				lock(_recvDiagLock)
				{
					_lastRemoteEndPoint = remoteEp;
					_lastPacketUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
				}

				Debug.Log($"[Receiver] WebSocket connected from {remoteEp}.");

				while(_running && client.Connected)
				{
					if(!TryReadWebSocketBinaryFrame(stream, out byte[] payload))
						break;

					if(payload == null || payload.Length < StreamTcpProtocol.HeaderV2Size)
					{
						if(LogEachTcpPacket)
							Debug.LogWarning($"[Receiver] WS payload too small ({payload?.Length ?? 0} bytes).");
						continue;
					}

					Interlocked.Add(ref _lifetimeTcpBytes, payload.Length);
					lock(_recvDiagLock)
						_lastPacketUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

					uint frameId = payload.ToUInt32(0);
					int jpegSize = payload.ToInt32(4);

					if(jpegSize <= 0 || StreamTcpProtocol.HeaderV2Size + jpegSize > payload.Length)
					{
						Debug.LogWarning($"[Receiver] WS invalid frame {frameId}: jpegSize={jpegSize}, payload={payload.Length}.");
						continue;
					}

					if(VerboseChunkLogs)
						Debug.Log($"[Receiver] WS frame {frameId}, jpeg {jpegSize} B.");

					StreamFrameMetadata meta = StreamTcpProtocol.ReadMetadataV2(payload);
					byte[] jpeg = new byte[jpegSize];
					Buffer.BlockCopy(payload, StreamTcpProtocol.HeaderV2Size, jpeg, 0, jpegSize);

					if(LogEachTcpPacket)
						Debug.Log($"[Receiver] WS frame {frameId} complete: {jpegSize} bytes JPEG.");

					Interlocked.Increment(ref _lifetimeAssembledJpegFrames);
					_readyQueue.Enqueue(new CompletedJpegFrame { FrameId = frameId, JpegBytes = jpeg, Meta = meta });
				}
			}
			catch(Exception ex)
			{
				if(_running)
					Debug.LogWarning($"[Receiver] WS Receive Exception: {ex.Message}");
			}
			finally
			{
				try { stream.Close(); } catch { }
				try { client.Close(); } catch { }
				Debug.Log($"[Receiver] WebSocket ReceiveLoop exited for {remoteEp}.");
			}
		}

		private static bool TryPerformWebSocketHandshake(NetworkStream stream, out string error)
		{
			error = null;
			byte[] buf = new byte[4096];
			int total = 0;

			while(total < buf.Length)
			{
				int read = stream.Read(buf, total, buf.Length - total);
				if(read <= 0)
				{
					error = "Connection closed during handshake.";
					return false;
				}

				total += read;
				string soFar = Encoding.UTF8.GetString(buf, 0, total);
				int headerEnd = soFar.IndexOf("\r\n\r\n", StringComparison.Ordinal);
				if(headerEnd < 0)
					continue;

				string headers = soFar.Substring(0, headerEnd);
				if(!headers.StartsWith("GET ", StringComparison.OrdinalIgnoreCase))
				{
					error = "Expected HTTP GET upgrade request.";
					return false;
				}

				string clientKey = ExtractHeaderValue(headers, "Sec-WebSocket-Key");
				if(string.IsNullOrEmpty(clientKey))
				{
					error = "Missing Sec-WebSocket-Key.";
					return false;
				}

				string acceptKey = StreamWebSocketProtocol.ComputeAcceptKey(clientKey);
				byte[] response = StreamWebSocketProtocol.CreateServerHandshakeResponse(acceptKey);
				stream.Write(response, 0, response.Length);
				return true;
			}

			error = "Handshake headers too large.";
			return false;
		}

		private static string ExtractHeaderValue(string headers, string headerName)
		{
			foreach(string line in headers.Split('\n'))
			{
				string trimmed = line.Trim('\r');
				int colon = trimmed.IndexOf(':');
				if(colon <= 0) continue;
				string name = trimmed.Substring(0, colon).Trim();
				if(!name.Equals(headerName, StringComparison.OrdinalIgnoreCase)) continue;
				return trimmed.Substring(colon + 1).Trim();
			}

			return null;
		}

		private static bool TryReadWebSocketBinaryFrame(NetworkStream stream, out byte[] payload)
		{
			payload = null;
			byte[] header = new byte[2];
			if(!ReadExact(stream, header, 0, 2))
				return false;

			byte opcode = (byte)(header[0] & 0x0F);
			bool masked = (header[1] & 0x80) != 0;
			int payloadLen = header[1] & 0x7F;

			if(payloadLen == 126)
			{
				byte[] ext = new byte[2];
				if(!ReadExact(stream, ext, 0, 2)) return false;
				payloadLen = (ext[0] << 8) | ext[1];
			}
			else if(payloadLen == 127)
			{
				byte[] ext = new byte[8];
				if(!ReadExact(stream, ext, 0, 8)) return false;
				// Only support 32-bit lengths (Unity JPEG frames)
				if(ext[0] != 0 || ext[1] != 0 || ext[2] != 0 || ext[3] != 0)
				{
					Debug.LogWarning("[Receiver] WS frame length exceeds 32-bit limit.");
					return false;
				}

				payloadLen = (ext[4] << 24) | (ext[5] << 16) | (ext[6] << 8) | ext[7];
			}

			if(opcode == 0x8) // Close
				return false;

			if(opcode != 0x2 && opcode != 0x0) // Binary or continuation
			{
				// Skip non-binary control/text frames
				byte[] maskKey = masked ? new byte[4] : null;
				if(masked && !ReadExact(stream, maskKey, 0, 4)) return false;
				byte[] skip = new byte[payloadLen];
				if(!ReadExact(stream, skip, 0, payloadLen)) return false;
				if(masked) StreamWebSocketProtocol.Unmask(skip, 0, payloadLen, maskKey);
				return TryReadWebSocketBinaryFrame(stream, out payload);
			}

			byte[] mask = null;
			if(masked)
			{
				mask = new byte[4];
				if(!ReadExact(stream, mask, 0, 4)) return false;
			}

			payload = new byte[payloadLen];
			if(!ReadExact(stream, payload, 0, payloadLen)) return false;

			if(masked)
				StreamWebSocketProtocol.Unmask(payload, 0, payloadLen, mask);

			return true;
		}

		private static bool ReadExact(NetworkStream stream, byte[] buffer, int offset, int size)
		{
			int totalRead = 0;
			while(totalRead < size)
			{
				int read = stream.Read(buffer, offset + totalRead, size - totalRead);
				if(read == 0)
					return false;
				totalRead += read;
			}

			return true;
		}
	}
}
