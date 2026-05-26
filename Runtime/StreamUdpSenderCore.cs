using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace QuestVision.StreamUdp
{
	/// Discovery listener, send thread, and V2 chunked UDP framing for JPEG payloads.
	public sealed class StreamUdpSenderCore : IDisposable
	{
		public const string DiscoveryMessage = "RECEIVER_HERE";

		public int    StreamPort    { get; set; } = 9000;
		public int    DiscoveryPort { get; set; } = 9001;
		public string ReceiverIP    { get; set; }
		public bool   AllowDiscoveryToOverrideStaticIp { get; set; } = true;
		public bool   LogStreamDestination { get; set; } = true;
		public bool   LogEachCompletedFrame { get; set; } = true;

		public long TotalSentFrames { get; private set; }
		public long TotalSentBytes  { get; private set; }

		private UdpClient  _udp;
		private UdpClient  _discoveryClient;
		private IPEndPoint _endpoint;
		private readonly object _endpointLock = new();

		private Thread _sendThread;
		private Thread _discoveryThread;

		private int _discoveryDatagramCount;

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
			_discoveryThread = new Thread(DiscoveryLoop) { IsBackground = true, Name = "UDP-Discovery" };
			_discoveryThread.Start();

			if(LogStreamDestination)
			{
				string label = string.IsNullOrEmpty(configLabel) ? "stream" : configLabel;
				Debug.Log($"[Sender] Config: sending {label} to PC at <address>:{StreamPort}  " +
				          $"| device discovery *:{DiscoveryPort} ({StreamUdpDiscovery.ReceiverPrefix} in, {StreamUdpDiscovery.SenderBeacon} out via broadcast/subnet/gateway)  " +
				          $"| static receiverIP field = \"{ReceiverIP}\"  (Android: adb logcat -s Unity)");
			}
		}

		public void BeginSending()
		{
			_udp?.Close();
			_udp = new UdpClient(AddressFamily.InterNetwork);
			_udp.Client.SendBufferSize = 2 * 1024 * 1024;

			lock(_endpointLock)
			{
				if(_endpoint == null && !string.IsNullOrWhiteSpace(ReceiverIP) &&
				   IPAddress.TryParse(ReceiverIP.Trim(), out IPAddress ip))
					_endpoint = new IPEndPoint(ip, StreamPort);
			}

			if(_sendThread != null && _sendThread.IsAlive)
				return;

			_running = true;
			_sendThread = new Thread(SendLoop) { IsBackground = true, Name = "UDP-Send" };
			_sendThread.Start();
		}

		public void LogStreamTarget(int camW, int camH)
		{
			IPEndPoint ep;
			lock(_endpointLock)
				ep = _endpoint;
			if(!LogStreamDestination || ep == null) return;
			Debug.Log($"[Sender] Stream target: UDP → {ep.Address}:{StreamPort}  (protocol v2)  video {camW}x{camH}  " +
			          $"per-datagram: header {StreamUdpProtocol.HeaderV2Size} B + up to {StreamUdpProtocol.ChunkSize} B JPEG payload.");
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
				protocol_version = StreamUdpProtocol.ProtocolVersionV2,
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
			_udp?.Close();
			_udp = null;
		}

		private void DiscoveryLoop()
		{
			try
			{
				_discoveryClient = new UdpClient(AddressFamily.InterNetwork);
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
				Debug.Log($"[Sender] Discovery: listening on *:{localPort} for PC (broadcasts + unicast replies; beacons → :{DiscoveryPort})…");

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
						Debug.Log($"[Sender] Discovery: received from {remote} → using PC {logIp}:{StreamPort}");
					}
					ApplyDiscoveredReceiver(receiverIp ?? remote.Address);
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

		private void ApplyDiscoveredReceiver(IPAddress address)
		{
			lock(_endpointLock)
			{
				if(!AllowDiscoveryToOverrideStaticIp && _endpoint != null)
					return;

				var next = new IPEndPoint(address, StreamPort);
				if(_endpoint != null && _endpoint.Address.Equals(next.Address))
					return;

				_endpoint = next;
				if(LogStreamDestination)
					Debug.Log($"[Sender] Discovery: receiver at {address} — streaming to {address}:{StreamPort}.");
				try
				{
					OnEndpointDiscovered?.Invoke(address.ToString(), StreamPort);
				}
				catch(Exception ex)
				{
					Debug.LogWarning($"[Sender] OnEndpointDiscovered handler error: {ex.Message}");
				}
			}
		}

		private void SendLoop()
		{
			byte[] lastSent = null;

			while(_running)
			{
				byte[] data;
				uint frameId;
				StreamFrameMetadata meta;
				IPEndPoint ep;

				lock(_lock)
				{
					data = _pendingData;
					frameId = _pendingFrameId;
					meta = _pendingMeta;
				}

				lock(_endpointLock)
					ep = _endpoint;

				if(data == null || ReferenceEquals(data, lastSent) || ep == null)
				{
					Thread.Sleep(1);
					continue;
				}

				lastSent = data;
				SendFrame(data, frameId, meta, ep);
			}
		}

		private void SendFrame(byte[] payload, uint frameId, StreamFrameMetadata meta, IPEndPoint ep)
		{
			int totalBytes = payload.Length;
			var totalChunks = (ushort)Mathf.CeilToInt((float)totalBytes / StreamUdpProtocol.ChunkSize);

			for(ushort i = 0; i < totalChunks; i++)
			{
				int offset = i * StreamUdpProtocol.ChunkSize;
				int payloadSize = Mathf.Min(StreamUdpProtocol.ChunkSize, totalBytes - offset);
				var packet = new byte[StreamUdpProtocol.HeaderV2Size + payloadSize];

				StreamUdpProtocol.WriteHeaderV2(packet, frameId, i, totalChunks, totalBytes, meta);
				Buffer.BlockCopy(payload, offset, packet, StreamUdpProtocol.HeaderV2Size, payloadSize);

				try
				{
					_udp.Send(packet, packet.Length, ep);
				}
				catch(Exception e)
				{
					Debug.LogWarning($"[Sender] Send error: {e.Message}");
				}

				if(i % 10 == 9) Thread.Sleep(1);
			}

			TotalSentFrames++;
			TotalSentBytes += totalBytes;

			if(LogEachCompletedFrame)
				Debug.Log($"[Sender] Sent frame {frameId}  → UDP {ep.Address}:{StreamPort}  {totalBytes} B  {totalChunks} chunks  (v2 JPEG)");
		}
	}
}
