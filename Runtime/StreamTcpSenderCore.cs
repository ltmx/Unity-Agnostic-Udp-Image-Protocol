using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace QuestVision.StreamUdp
{
	/// <summary>
	/// Uses UDP for discovery, but a continuous TCP socket for the JPEG payload stream.
	/// </summary>
	public sealed class StreamTcpSenderCore : IDisposable
	{
		public const string DiscoveryMessage = "RECEIVER_HERE";

		public int    StreamPort    { get; set; } = 9000; // Used for TCP now
		public int    DiscoveryPort { get; set; } = 9001; // Used for UDP discovery
		public string ReceiverIP    { get; set; }
		public bool   AllowDiscoveryToOverrideStaticIp { get; set; } = true;
		public bool   LogStreamDestination { get; set; } = true;
		public bool   LogEachCompletedFrame { get; set; } = true;

		public long TotalSentFrames { get; private set; }
		public long TotalSentBytes  { get; private set; }
		public string LastConnectError { get; private set; }
		public bool IsStreamConnected => IsWebSocketConnected();

		private TcpClient  _tcp;
		private NetworkStream _tcpStream;
		private UdpClient  _discoveryClient;
		private IPEndPoint _endpoint;
		private IPEndPoint _alternateEndpoint;
		private readonly object _endpointLock = new();

		private Thread _sendThread;
		private Thread _discoveryThread;

		private int _discoveryDatagramCount;
		private int _connectFailCount;
		private DateTime _lastConnectFailLogTime = DateTime.MinValue;

		private byte[]              _pendingData;
		private uint                _pendingFrameId;
		private StreamFrameMetadata _pendingMeta;
		private readonly object     _lock = new();
		private bool                _running;

		public bool IsRunning => _running;
		public bool HasEndpoint
		{
			get
			{
				lock(_endpointLock)
					return _endpoint != null;
			}
		}

		public event Action<string, int> OnEndpointDiscovered;

		public bool TryGetEndpoint(out string address, out int port)
		{
			lock(_endpointLock)
			{
				if(_endpoint == null)
				{
					address = null;
					port = 0;
					return false;
				}

				address = _endpoint.Address.ToString();
				port = _endpoint.Port;
				return true;
			}
		}

		public void Start(string configLabel = null)
		{
			_running = true;
			_discoveryThread = new Thread(DiscoveryLoop) { IsBackground = true, Name = "TCP-Discovery" };
			_discoveryThread.Start();

			if(LogStreamDestination)
			{
				string label = string.IsNullOrEmpty(configLabel) ? "stream" : configLabel;
				Debug.Log($"[Sender] Config: sending {label} via WebSocket to PC at <address>:{StreamPort}  " +
				          $"| device discovery UDP *:{DiscoveryPort} ({StreamUdpDiscovery.ReceiverPrefix} in, {StreamUdpDiscovery.SenderBeacon} out via broadcast/subnet/gateway)  " +
				          $"| static receiverIP field = \"{ReceiverIP}\"  (Android: adb logcat -s Unity)");
			}
		}

		public void BeginSending()
		{
			lock(_endpointLock)
			{
				if(_endpoint == null && !string.IsNullOrWhiteSpace(ReceiverIP) &&
				   IPAddress.TryParse(ReceiverIP.Trim(), out IPAddress ip))
					_endpoint = new IPEndPoint(ip, StreamPort);
			}

			if(_sendThread != null && _sendThread.IsAlive)
				return;

			_running = true;
			_sendThread = new Thread(SendLoop) { IsBackground = true, Name = "TCP-Send" };
			_sendThread.Start();
		}

		public void LogStreamTarget(int camW, int camH)
		{
			IPEndPoint ep;
			lock(_endpointLock)
				ep = _endpoint;
			if(!LogStreamDestination || ep == null) return;
			Debug.Log($"[Sender] Stream target: WebSocket → {ep.Address}:{StreamPort}  (protocol v2)  video {camW}x{camH}  " +
			          $"per-frame: header {StreamTcpProtocol.HeaderV2Size} B + JPEG payload inside WS binary frame.");
		}

		public void QueueFrame(byte[] jpegBytes, uint frameId, in StreamFrameMetadata meta)
		{
			lock(_lock)
			{
				_pendingData = jpegBytes;
				_pendingFrameId = frameId;
				_pendingMeta = meta;
			}
		}

		public static StreamFrameMetadata BuildFrameMetadata(Camera poseCamera, Transform poseSource, int w, int h, ref bool loggedMissingPose)
		{
			var m = new StreamFrameMetadata
			{
				protocol_version = StreamTcpProtocol.ProtocolVersionV2,
				fx = -1f,
				fy = -1f,
				cx = -1f,
				cy = -1f,
				qx = 0f,
				qy = 0f,
				qz = 0f,
				qw = 1f
			};

			Transform t = null;
			if(poseCamera)
				t = poseCamera.transform;
			else if(poseSource)
				t = poseSource;

			if(t)
			{
				m.px = t.position.x;
				m.py = t.position.y;
				m.pz = t.position.z;
				m.qx = t.rotation.x;
				m.qy = t.rotation.y;
				m.qz = t.rotation.z;
				m.qw = t.rotation.w;
			}
			else if(!loggedMissingPose)
			{
				loggedMissingPose = true;
				Debug.LogWarning("[Sender] No poseCamera or poseSource — sending identity pose; intrinsics -1.");
			}

			if(!poseCamera)
				return m;

			float vRad = poseCamera.fieldOfView * Mathf.Deg2Rad;
			float hDeg = Camera.VerticalToHorizontalFieldOfView(poseCamera.fieldOfView, poseCamera.aspect);
			float hRad = hDeg * Mathf.Deg2Rad;
			m.fy = h * 0.5f / Mathf.Tan(0.5f * vRad);
			m.fx = w * 0.5f / Mathf.Tan(0.5f * hRad);
			m.cx = w * 0.5f;
			m.cy = h * 0.5f;

			return m;
		}

		public void Dispose()
		{
			_running = false;
			try
			{
				_discoveryClient?.Close();
			}
			catch { }

			_sendThread?.Join(500);
			_discoveryThread?.Join(1500);
			DisconnectTcp();
		}

		private bool IsWebSocketConnected()
		{
			if(_tcp == null || _tcpStream == null)
				return false;

			try
			{
				Socket socket = _tcp.Client;
				return socket != null && socket.Connected;
			}
			catch
			{
				return false;
			}
		}

		private void DisconnectTcp()
		{
			try { _tcpStream?.Close(); } catch { }
			try { _tcp?.Close(); } catch { }
			_tcpStream = null;
			_tcp = null;
		}

		private void DiscoveryLoop()
		{
			try
			{
				_discoveryClient = new UdpClient();
				_discoveryClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
				_discoveryClient.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
				_discoveryClient.EnableBroadcast = true;
				_discoveryClient.Client.ReceiveTimeout = 500;

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_WSA
				const int SIO_UDP_CONNRESET = -1744830452;
				try { _discoveryClient.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null); } catch { }
#endif

				var localEndPoint = _discoveryClient.Client.LocalEndPoint as IPEndPoint;
				int localPort = localEndPoint?.Port ?? DiscoveryPort;
				Debug.Log($"[Sender] Discovery: listening UDP on *:{localPort} for PC (broadcasts + unicast replies; beacons → :{DiscoveryPort})…");

				byte[] beaconPayload = StreamUdpDiscovery.BuildSenderBeaconPayload();
				int beaconTicks = 0;

				while(_running)
				{
					if(beaconTicks++ % 4 == 0)
					{
						StreamUdpDiscoveryTransport.SendStats stats =
							StreamUdpDiscoveryTransport.SendPayloadFromBoundClient(_discoveryClient, beaconPayload, DiscoveryPort);
						if(LogStreamDestination && beaconTicks <= 4)
							Debug.Log($"[Sender] Beacon: {StreamUdpDiscovery.SenderBeacon} from :{localPort} → :{DiscoveryPort}  total={stats.Total}");
					}

					IPEndPoint remote = new(IPAddress.Any, 0);
					byte[] data;
					try
					{
						data = _discoveryClient.Receive(ref remote);
					}
					catch(SocketException ex)
					{
						if(!_running)
							break;
						if(ex.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock or SocketError.ConnectionReset)
							continue;
						break;
					}

					if(!StreamUdpDiscovery.TryParseReceiverAddress(data, remote.Address, out IPAddress receiverIp))
					{
						int n = Interlocked.Increment(ref _discoveryDatagramCount);
						if(n <= 3 && LogStreamDestination)
							Debug.LogWarning($"[Sender] Discovery: ignored datagram from {remote} — \"{Encoding.UTF8.GetString(data)}\"");
						continue;
					}

					if(LogStreamDestination)
					{
						string logIp = receiverIp != null ? receiverIp.ToString() : remote.Address.ToString();
						Debug.Log($"[Sender] Discovery: received from {remote} → embedded {logIp}, UDP source {remote.Address}");
					}
					ApplyDiscoveredReceiver(receiverIp, remote.Address);
				}
			}
			catch(Exception ex)
			{
				if(_running)
					Debug.LogWarning($"[Sender] Discovery loop error: {ex.Message}");
			}
			finally
			{
				try
				{
					_discoveryClient?.Close();
				}
				catch { }

				_discoveryClient = null;
			}
		}

		private void ApplyDiscoveredReceiver(IPAddress embeddedIp, IPAddress packetSource)
		{
			IPAddress connectIp = PickConnectAddress(embeddedIp, packetSource);
			if(connectIp == null)
				return;

			lock(_endpointLock)
			{
				if(!AllowDiscoveryToOverrideStaticIp && _endpoint != null)
					return;

				var next = new IPEndPoint(connectIp, StreamPort);
				IPEndPoint alternate = null;
				if(embeddedIp != null && !embeddedIp.Equals(connectIp))
					alternate = new IPEndPoint(embeddedIp, StreamPort);
				else if(packetSource != null && !packetSource.Equals(connectIp) &&
				        !packetSource.Equals(IPAddress.Any) && !packetSource.Equals(IPAddress.Broadcast))
					alternate = new IPEndPoint(packetSource, StreamPort);

				if(_endpoint != null && _endpoint.Address.Equals(next.Address) &&
				   EqualsAlternate(_alternateEndpoint, alternate))
					return;

				_endpoint = next;
				_alternateEndpoint = alternate;
				DisconnectTcp();
				if(LogStreamDestination)
				{
					string alt = alternate != null ? $", fallback {alternate.Address}" : string.Empty;
					Debug.Log($"[Sender] Discovery: TCP target {connectIp}:{StreamPort}{alt}.");
				}
				try
				{
					OnEndpointDiscovered?.Invoke(connectIp.ToString(), StreamPort);
				}
				catch(Exception ex)
				{
					Debug.LogWarning($"[Sender] OnEndpointDiscovered handler error: {ex.Message}");
				}
			}
		}

		private static bool EqualsAlternate(IPEndPoint a, IPEndPoint b) =>
			a == null ? b == null : b != null && a.Address.Equals(b.Address);

		private static IPAddress PickConnectAddress(IPAddress embeddedIp, IPAddress packetSource)
		{
			if(packetSource != null && !packetSource.Equals(IPAddress.Any) && !packetSource.Equals(IPAddress.Broadcast))
				return packetSource;
			return embeddedIp;
		}

		private bool TryConnectWebSocket(IPEndPoint ep, out Exception error)
		{
			error = null;
			try
			{
				DisconnectTcp();

				_tcp = new TcpClient(AddressFamily.InterNetwork);
				var result = _tcp.BeginConnect(ep.Address, ep.Port, null, null);
				var success = result.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(3000));
				if(!success)
					throw new SocketException((int)SocketError.TimedOut);

				_tcp.EndConnect(result);
				_tcp.NoDelay = true;
				_tcpStream = _tcp.GetStream();

				byte[] keyBytes = new byte[16];
				new System.Random().NextBytes(keyBytes);
				string clientKey = Convert.ToBase64String(keyBytes);
				byte[] req = StreamWebSocketProtocol.CreateClientHandshake(ep.Address.ToString(), ep.Port, clientKey);
				_tcpStream.Write(req, 0, req.Length);

				byte[] resBuf = new byte[1024];
				int resRead = _tcpStream.Read(resBuf, 0, resBuf.Length);
				string resText = Encoding.UTF8.GetString(resBuf, 0, resRead);
				if(!resText.Contains("101 Switching Protocols"))
					throw new Exception($"WebSocket handshake failed: {resText.Trim()}");

				LastConnectError = null;
				_connectFailCount = 0;
				if(LogStreamDestination)
					Debug.Log($"[Sender] WebSocket connected to {ep.Address}:{ep.Port}");
				return true;
			}
			catch(Exception ex)
			{
				DisconnectTcp();
				error = ex;
				return false;
			}
		}

		private static string FormatConnectError(Exception ex)
		{
			string msg = ex.Message;
			if(ex is SocketException se &&
			   (se.SocketErrorCode == SocketError.HostUnreachable ||
			    se.NativeErrorCode == 113 ||
			    msg.Contains("(113)")))
				return $"{msg} — host unreachable at the network layer (not a PC firewall block). " +
				       "Common causes: router Wi‑Fi client/AP isolation, guest network, or mesh node isolation. " +
				       "Try disabling isolation, USB tethering, or PC mobile hotspot.";

			if(ex is SocketException { SocketErrorCode: SocketError.TimedOut })
				return $"{msg} — timed out (PC preview not listening, firewall dropping TCP, or network blocking).";

			if(ex is SocketException { SocketErrorCode: SocketError.ConnectionRefused })
				return $"{msg} — nothing listening on that port (start WebSocket Stream Preview on PC).";

			return msg;
		}

		private void SendLoop()
		{
			byte[] lastSent = null;
			if(LogStreamDestination)
				Debug.Log("[Sender] SendLoop started — waiting for endpoint and frames.");

			while(_running)
			{
				byte[] data;
				uint frameId;
				StreamFrameMetadata meta;
				IPEndPoint ep;
				IPEndPoint altEp;

				lock(_lock)
				{
					data = _pendingData;
					frameId = _pendingFrameId;
					meta = _pendingMeta;
				}

				lock(_endpointLock)
				{
					ep = _endpoint;
					altEp = _alternateEndpoint;
				}

				if(data == null || ReferenceEquals(data, lastSent) || ep == null)
				{
					Thread.Sleep(2);
					continue;
				}

				if(!IsWebSocketConnected())
				{
					if(!TryConnectWebSocket(ep, out Exception primaryError) &&
					   (altEp == null || altEp.Address.Equals(ep.Address) || !TryConnectWebSocket(altEp, out primaryError)))
					{
						LastConnectError = FormatConnectError(primaryError);
						int fails = Interlocked.Increment(ref _connectFailCount);
						DateTime now = DateTime.UtcNow;
						if(fails == 1 || (now - _lastConnectFailLogTime).TotalSeconds >= 5)
						{
							_lastConnectFailLogTime = now;
							string alt = altEp != null && !altEp.Address.Equals(ep.Address) ? $", fallback {altEp.Address}" : string.Empty;
							Debug.LogWarning($"[Sender] WebSocket connect to {ep.Address}:{ep.Port}{alt} failed ({fails}×): {LastConnectError}");
						}
						Thread.Sleep(500);
						continue;
					}
				}

				if(SendFrame(data, frameId, meta, ep))
					lastSent = data;
			}
		}

		private bool SendFrame(byte[] payload, uint frameId, StreamFrameMetadata meta, IPEndPoint ep)
		{
			int totalBytes = payload.Length;
			var appPacket = new byte[StreamTcpProtocol.HeaderV2Size + totalBytes];
			
			StreamTcpProtocol.WriteHeaderV2(appPacket, frameId, totalBytes, meta);
			Buffer.BlockCopy(payload, 0, appPacket, StreamTcpProtocol.HeaderV2Size, totalBytes);

			// Wrap in WebSocket frame
			byte[] wsFrame = StreamWebSocketProtocol.WrapClientFrame(appPacket, 0, appPacket.Length, out int frameLength);

			try
			{
				_tcpStream.Write(wsFrame, 0, frameLength);
				TotalSentFrames++;
				TotalSentBytes += totalBytes;

				if(LogEachCompletedFrame)
					Debug.Log($"[Sender] Sent frame {frameId}  → WS {ep.Address}:{StreamPort}  {totalBytes} B  (v2 JPEG)");
				return true;
			}
			catch(Exception e)
			{
				LastConnectError = e.Message;
				Debug.LogWarning($"[Sender] WS Send error (disconnecting): {e.Message}");
				DisconnectTcp();
				return false;
			}
		}
	}
}