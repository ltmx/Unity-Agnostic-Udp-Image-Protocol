using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

namespace QuestVision.StreamUdp
{
	public struct CompletedJpegFrame
	{
		public uint                FrameId;
		public byte[]              JpegBytes;
		public StreamFrameMetadata Meta;
	}

	public sealed class StreamUdpJpegIngest
	{
		private const int ReceiveBufferBytes = 2 * 1024 * 1024;

		private UdpClient _udp;
		private Thread    _recvThread;
		private volatile bool _running;

		private readonly Dictionary<uint, ReassemblyBuffer> _frames = new();
		private readonly ConcurrentQueue<CompletedJpegFrame> _readyQueue = new();

		private long _lifetimeUdpPackets;
		private long _lifetimeUdpBytes;
		private long _lifetimeAssembledJpegFrames;
		private long _lifetimeDecodedJpegFrames;
		private readonly object _recvDiagLock = new();
		private string _lastRemoteEndPoint = "—";
		private string _lastPacketUtc       = "—";

		private volatile bool _firstDatagramLogged;
		private int _listenPort;

		public bool LogEachUdpPacket { get; set; }
		public bool LogFirstDatagram { get; set; } = true;
		public bool VerboseChunkLogs { get; set; }

		public bool TryStart(int listenPort, out string errorMessage)
		{
			errorMessage = null;
			_listenPort = listenPort;
			try
			{
				_udp = new UdpClient();
				_udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
				_udp.Client.Bind(new IPEndPoint(IPAddress.Any, listenPort));
				_udp.Client.ReceiveBufferSize = ReceiveBufferBytes;
				_udp.Client.ReceiveTimeout = 1000;

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_WSA
				const int SIO_UDP_CONNRESET = -1744830452;
				try { _udp.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null); } catch { }
#endif
			}
			catch(Exception ex)
			{
				errorMessage = ex.Message;
				_udp = null;
				return false;
			}

			_running = true;
			_recvThread = new Thread(ReceiveLoop) { IsBackground = true, Name = "UDP-Recv" };
			_recvThread.Start();
			return true;
		}

		public void Stop()
		{
			_running = false;
			try
			{
				_udp?.Close();
			}
			catch
			{
				/* ignored */
			}

			_udp = null;
			_recvThread?.Join(500);
			_recvThread = null;
		}

		public bool TryDequeue(out CompletedJpegFrame frame) => _readyQueue.TryDequeue(out frame);

		public void EvictStaleFrames()
		{
			DateTime cutoff = DateTime.UtcNow.AddSeconds(-2);
			var toRemove = new List<uint>();

			lock(_frames)
			{
				foreach(KeyValuePair<uint, ReassemblyBuffer> kv in _frames)
					if(kv.Value.LastPacket < cutoff)
						toRemove.Add(kv.Key);

				foreach(uint id in toRemove)
					_frames.Remove(id);
			}

			if(toRemove.Count > 0)
				Debug.LogWarning($"[Receiver] Evicted {toRemove.Count} stale frame(s).");
		}

		public void NotifyDecodedFrame()
		{
			Interlocked.Increment(ref _lifetimeDecodedJpegFrames);
		}

		public UdpReceiveDebugSnapshot GetSnapshot()
		{
			int inFlight;
			lock(_frames)
				inFlight = _frames.Count;

			string lastEp, lastUtc;
			lock(_recvDiagLock)
			{
				lastEp = _lastRemoteEndPoint;
				lastUtc = _lastPacketUtc;
			}

			return new UdpReceiveDebugSnapshot
			{
				TotalUdpPackets = Volatile.Read(ref _lifetimeUdpPackets),
				TotalUdpBytes = Volatile.Read(ref _lifetimeUdpBytes),
				TotalAssembledJpegFrames = Volatile.Read(ref _lifetimeAssembledJpegFrames),
				TotalDecodedJpegFrames = Volatile.Read(ref _lifetimeDecodedJpegFrames),
				InFlightReassemblyFrames = inFlight,
				LastRemoteEndPoint = lastEp,
				LastPacketTimeUtc = lastUtc
			};
		}

		public bool HasReceivedAnyUdpPacket() => Volatile.Read(ref _lifetimeUdpPackets) > 0;

		private sealed class ReassemblyBuffer
		{
			public readonly byte[]              Data;
			public readonly bool[]              Received;
			public readonly ushort              TotalChunks;
			public          ushort              ReceivedCount;
			public          DateTime            LastPacket;
			public readonly int                 HeaderSize;
			public          StreamFrameMetadata StreamMetadata;

			public ReassemblyBuffer(int totalBytes, ushort totalChunks, int headerSize, StreamFrameMetadata meta)
			{
				Data = new byte[totalBytes];
				Received = new bool[totalChunks];
				TotalChunks = totalChunks;
				LastPacket = DateTime.UtcNow;
				HeaderSize = headerSize;
				StreamMetadata = meta;
			}

			public bool IsComplete => ReceivedCount == TotalChunks;
		}

		private void ReceiveLoop()
		{
			IPEndPoint any = new(IPAddress.Any, 0);
			Debug.Log("[Receiver] ReceiveLoop started.");

			while(_running)
			{
				try
				{
					byte[] packet = _udp.Receive(ref any);
					Interlocked.Increment(ref _lifetimeUdpPackets);
					Interlocked.Add(ref _lifetimeUdpBytes, packet.Length);
					lock(_recvDiagLock)
					{
						_lastRemoteEndPoint = any.ToString();
						_lastPacketUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
					}

					if(!_firstDatagramLogged)
					{
						_firstDatagramLogged = true;
						if(LogFirstDatagram)
							Debug.Log($"[Receiver] First UDP datagram from {any} (UDP has no connect/accept; this is the first bytes received). " +
									$"Sender should be targeting this PC on port {_listenPort}.");
					}

					if(LogEachUdpPacket)
						Debug.Log($"[Receiver] Packet from {any} — size: {packet.Length} bytes.");

					if(packet.Length < StreamUdpProtocol.HeaderV1Size)
					{
						Debug.LogWarning($"[Receiver] Packet too small ({packet.Length} < {StreamUdpProtocol.HeaderV1Size}), discarding.");
						continue;
					}

					uint frameId = packet.ToUInt32(0);
					ushort chunkIndex = packet.ToUInt16(4);
					ushort totalChunks = packet.ToUInt16(6);
					int totalBytes = packet.ToInt32(8);

					int headerSize = StreamUdpProtocol.DetectHeaderSize(packet, packet.Length);
					if(packet.Length < headerSize)
					{
						Debug.LogWarning($"[Receiver] Packet shorter than header ({packet.Length} < {headerSize}), discarding.");
						continue;
					}

					if(totalChunks == 0 || chunkIndex >= totalChunks)
					{
						Debug.LogWarning($"[Receiver] Invalid chunk index {chunkIndex}/{totalChunks}, discarding.");
						continue;
					}

					int payloadSize = packet.Length - headerSize;
					int writeOffset = chunkIndex * StreamUdpProtocol.ChunkSize;

					if(VerboseChunkLogs)
						Debug.Log(
							$"[Receiver] Header parsed — frameId: {frameId}, chunk: {chunkIndex}/{totalChunks - 1}, totalBytes: {totalBytes}, hdr={headerSize}, payloadSize: {payloadSize}, writeOffset: {writeOffset}.");

					lock(_frames)
					{
						uint newestSeen = GetNewestFrameId();

						if(newestSeen > frameId && newestSeen - frameId > 30)
						{
							Debug.LogWarning($"[Receiver] Late frame discarded — frameId: {frameId} is {newestSeen - frameId} behind newestSeen: {newestSeen}.");
							continue;
						}

						if(!_frames.TryGetValue(frameId, out ReassemblyBuffer buf))
						{
							StreamFrameMetadata meta = headerSize == StreamUdpProtocol.HeaderV2Size
								? StreamUdpProtocol.ReadMetadataV2(packet)
								: StreamUdpProtocol.LegacyV1();
							buf = new ReassemblyBuffer(totalBytes, totalChunks, headerSize, meta);
							_frames[frameId] = buf;
						}
						else
						{
							headerSize = buf.HeaderSize;
							if(packet.Length < headerSize)
								continue;
							payloadSize = packet.Length - headerSize;
						}

						buf.LastPacket = DateTime.UtcNow;

						if(!buf.Received[chunkIndex])
						{
							if(writeOffset + payloadSize > buf.Data.Length)
							{
								Debug.LogWarning($"[Receiver] Chunk write out of range frameId={frameId} offset={writeOffset} len={payloadSize}.");
								continue;
							}

							Buffer.BlockCopy(packet, headerSize, buf.Data, writeOffset, payloadSize);
							buf.Received[chunkIndex] = true;
							buf.ReceivedCount++;
						}

						if(buf.IsComplete)
						{
							byte[] jpeg = (byte[])buf.Data.Clone();
							StreamFrameMetadata meta = buf.StreamMetadata;
							_frames.Remove(frameId);
							Interlocked.Increment(ref _lifetimeAssembledJpegFrames);
							_readyQueue.Enqueue(new CompletedJpegFrame { FrameId = frameId, JpegBytes = jpeg, Meta = meta });
						}
					}
				}
				catch(SocketException ex)
				{
					if(!_running)
						break;
						
					if(ex.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock or SocketError.ConnectionReset)
					{
						if(LogEachUdpPacket)
							Debug.Log($"[Receiver] Tick: 0 packets received in the last second... still waiting for incoming stream on port {_listenPort}.");
						continue;
					}
					
					Debug.Log($"[Receiver] SocketException — code: {ex.SocketErrorCode}, message: {ex.Message}. Exiting receive loop.");
					break;
				}
				catch(Exception e)
				{
					Debug.LogWarning($"[Receiver] Recv error: {e.Message}\n{e.StackTrace}");
				}
			}

			Debug.Log("[Receiver] ReceiveLoop exited.");
		}

		private uint GetNewestFrameId()
		{
			uint max = 0;
			foreach(uint id in _frames.Keys)
				if(id > max)
					max = id;
			return max;
		}
	}
}
