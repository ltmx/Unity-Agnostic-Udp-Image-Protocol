using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace QuestVision.StreamUdp
{
	public class StreamUdpReceiver : MonoBehaviour
	{
		[SerializeField] private int listenPort    = 9000;
		[SerializeField] private int discoveryPort = 9001;

		private const string DiscoveryMessage  = "RECEIVER_HERE";
		private const float  BroadcastInterval = 1f;

		public RawImage      outputRawImage;
		public RenderTexture outputRenderTexture;

		[Header("Debug")] [Tooltip("Every ~2s: decoded frame count and in-flight reassembly count.")]
		public bool showStatsInLog = true;

		[Tooltip("Include UDP packet/byte totals and last remote in the periodic line.")]
		public bool showReceiveDiagnosticsInPeriodicLog = true;

		[Tooltip("Logs every single UDP datagram (very noisy).")]
		public bool logEachUdpPacket = false;

		[Tooltip("Logs every successful JPEG decode (noisy).")]
		public bool logEachDecodedFrame = false;

		[Tooltip("On startup: how we listen and that UDP is connectionless (no TCP handshake).")]
		public bool logListenAndProtocolNote = true;

		[Tooltip("One-time log when the first UDP datagram arrives (confirms path from device → PC).")]
		public bool logFirstDatagram = true;

		[Tooltip("Each ~1s: log that we are broadcasting discovery so the sender can find this PC (noisy).")]
		public bool logDiscoveryBroadcasts = false;

		[Header("Disk recording (StreamingAssets/Splats/…)")] [Tooltip("When enabled, creates a new session folder and saves each decoded frame.")]
		public bool recordToDisk = false;

		[Tooltip("Prepended to the session folder name (e.g. quest_run).")]
		public string sessionPrefix = "";

		[Tooltip("Write images/<stem>.json next to each .jpg with dimensions and ids.")]
		public bool writePerFrameJsonSidecar = true;

		private StreamUdpJpegIngest       _ingest;
		private StreamUdpDiscoveryHost    _discoveryHost;

		private Texture2D _decodeTex;
		private int       _framesDecoded;
		private float     _statsTimer;

		private string _sessionRootPath;
		private string _imagesDir;
		private string _posesJsonlPath;
		private int    _recordSequence;
		private bool   _recordingStartFailed;

		private void Awake()
		{
			_ingest = new StreamUdpJpegIngest
			{
				LogEachUdpPacket = logEachUdpPacket,
				LogFirstDatagram = logFirstDatagram
			};

			if(!_ingest.TryStart(listenPort, out string err))
			{
				Debug.LogError($"[Receiver] Failed to bind UDP port {listenPort}: {err}");
				enabled = false;
				return;
			}

			_discoveryHost = new StreamUdpDiscoveryHost();
			if(!_discoveryHost.TryStart(discoveryPort, logDiscoveryBroadcasts, out string hostErr))
			{
				Debug.LogWarning($"[Receiver] Discovery host on :{discoveryPort} failed: {hostErr}");
				_discoveryHost.Dispose();
				_discoveryHost = null;
			}

			LogLocalAddresses();

			if(logListenAndProtocolNote)
			{
				Debug.Log($"[Receiver] Bound to UDP *:{listenPort} (all interfaces) — JPEG stream packets expected here. " +
				          "UDP is connectionless: there is no connection request or accept; any incoming datagram is handled.\n" +
				          $"[Receiver] Discovery host on :{discoveryPort}: {StreamUdpDiscovery.ReceiverPrefix} announce (broadcast/subnet/gateway) + {StreamUdpDiscovery.SenderBeacon} reply every {BroadcastInterval}s.");
			}
			else
				Debug.Log($"[Receiver] Listening on UDP port {listenPort}");
		}

		private void OnDestroy()
		{
			_ingest?.Stop();
			_ingest = null;
			_discoveryHost?.Dispose();
			_discoveryHost = null;
			if(_decodeTex)
				Destroy(_decodeTex);
			StopRecordingSession();
		}

		private static void LogLocalAddresses() => Debug.Log(StreamUdpNetworkUtils.FormatLocalIPv4ListForLog());

		private void Update()
		{
			if(_ingest == null)
				return;

			if(!recordToDisk)
				_recordingStartFailed = false;

			if(recordToDisk && _sessionRootPath == null && !_recordingStartFailed)
				StartRecordingSession();
			else if(!recordToDisk && _sessionRootPath != null)
				StopRecordingSession();

			_discoveryHost?.Tick(Time.deltaTime, BroadcastInterval);

			if(_ingest.TryDequeue(out CompletedJpegFrame pending))
				DecodeAndDisplay(pending);

			_statsTimer += Time.unscaledDeltaTime;
			if(_statsTimer <= 2f)
				return;
			_statsTimer = 0f;
			_ingest.EvictStaleFrames();

			if(showStatsInLog)
			{
				UdpReceiveDebugSnapshot s = _ingest.GetSnapshot();
				string line = "[Receiver] Decoded " + _framesDecoded + " frames in last ~2s  | In-flight: " + s.InFlightReassemblyFrames;
				if(showReceiveDiagnosticsInPeriodicLog)
					line += "  | " + BuildPeriodicReceiveDiagSuffix(s);
				Debug.Log(line);
			}

			_framesDecoded = 0;
		}

		private string BuildPeriodicReceiveDiagSuffix(UdpReceiveDebugSnapshot s)
		{
			return "UDP pkts: " + s.TotalUdpPackets + "  bytes: " + s.TotalUdpBytes + "  assembled→queue: " + s.TotalAssembledJpegFrames +
			       "  decoded(lifetime): " + s.TotalDecodedJpegFrames + "  last: " + s.LastRemoteEndPoint + " @ " + s.LastPacketTimeUtc;
		}

		public UdpReceiveDebugSnapshot GetReceiveDebugSnapshot() => _ingest != null ? _ingest.GetSnapshot() : default;

		public void LogReceiveDiagnostics()
		{
			if(_ingest == null)
				return;
			UdpReceiveDebugSnapshot s = _ingest.GetSnapshot();
			Debug.Log("[Receiver] Diagnostics — UDP packets: " + s.TotalUdpPackets + "  total bytes: " + s.TotalUdpBytes + "  full JPEG frames queued: " +
			          s.TotalAssembledJpegFrames + "  JPEG decode OK (lifetime): " + s.TotalDecodedJpegFrames + "  in-flight reassembly: " +
			          s.InFlightReassemblyFrames + "  last remote: " + s.LastRemoteEndPoint + "  last packet: " + s.LastPacketTimeUtc +
			          "  (UDP is not TCP; 'no connection' is normal.)");
		}

		private void DecodeAndDisplay(CompletedJpegFrame pending)
		{
			byte[] jpeg = pending.JpegBytes;
			if(logEachDecodedFrame)
				Debug.Log($"[Receiver] Decoded {jpeg.Length} JPEG bytes.");

			if(!StreamUdpJpegCodec.TryDecodeToTexture(jpeg, ref _decodeTex))
			{
				Debug.LogWarning("[Receiver] Failed to decode JPEG.");
				return;
			}

			_ingest.NotifyDecodedFrame();

			if(outputRawImage)
				outputRawImage.texture = _decodeTex;

			if(outputRenderTexture)
				Graphics.Blit(_decodeTex, outputRenderTexture);

			if(_sessionRootPath != null)
				SaveRecordedFrame(jpeg, pending, _decodeTex.width, _decodeTex.height);

			_framesDecoded++;
		}

		private void StartRecordingSession()
		{
			try
			{
				Directory.CreateDirectory(Application.streamingAssetsPath);

				string splatsRoot = Path.Combine(Application.streamingAssetsPath, "Splats");
				Directory.CreateDirectory(splatsRoot);

				var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
				string sessionName = string.IsNullOrWhiteSpace(sessionPrefix) ? stamp : $"{sessionPrefix.Trim()}_{stamp}";

				_sessionRootPath = Path.Combine(splatsRoot, sessionName);
				_imagesDir = Path.Combine(_sessionRootPath, "images");
				Directory.CreateDirectory(_imagesDir);
				_posesJsonlPath = Path.Combine(_sessionRootPath, "poses.jsonl");
				_recordSequence = 0;

				var manifest = new SessionManifest
				{
					created_utc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
					listen_port = listenPort.ToString(),
					unity_version = Application.unityVersion
				};
				File.WriteAllText(Path.Combine(_sessionRootPath, "session.json"), JsonUtility.ToJson(manifest, true));

				Debug.Log($"[Receiver] Recording session → {_sessionRootPath}");
			}
			catch(Exception ex)
			{
				Debug.LogError($"[Receiver] Failed to start recording session: {ex.Message}");
				_sessionRootPath = null;
				_imagesDir = null;
				_posesJsonlPath = null;
				_recordingStartFailed = true;
			}
		}

		private void StopRecordingSession()
		{
			if(_sessionRootPath == null) return;
			Debug.Log($"[Receiver] Recording stopped. Session: {_sessionRootPath}  (frames saved: {_recordSequence})");
			_sessionRootPath = null;
			_imagesDir = null;
			_posesJsonlPath = null;
		}

		private void SaveRecordedFrame(byte[] jpegBytes, CompletedJpegFrame pending, int width, int height)
		{
			if(_imagesDir == null || _posesJsonlPath == null) return;

			_recordSequence++;
			var stem = $"frame_{_recordSequence:000000}";
			var imageFile = $"{stem}.jpg";
			string imagePath = Path.Combine(_imagesDir, imageFile);

			try
			{
				File.WriteAllBytes(imagePath, jpegBytes);
			}
			catch(Exception ex)
			{
				Debug.LogWarning($"[Receiver] Failed to write {imagePath}: {ex.Message}");
				return;
			}

			var utc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
			StreamFrameMetadata m = pending.Meta;
			var record = new FramePoseRecord
			{
				stream_frame_id = pending.FrameId,
				record_index = _recordSequence,
				width = width,
				height = height,
				image_file = Path.Combine("images", imageFile).Replace('\\', '/'),
				captured_utc = utc,
				codec = "jpeg",
				coordinate_system = "unity-left-handed",
				stream_protocol = m.protocol_version,
				px = m.px,
				py = m.py,
				pz = m.pz,
				qx = m.qx,
				qy = m.qy,
				qz = m.qz,
				qw = m.qw,
				fx = m.fx,
				fy = m.fy,
				cx = m.cx,
				cy = m.cy
			};

			string line = JsonUtility.ToJson(record);
			try
			{
				File.AppendAllText(_posesJsonlPath, line + "\n");
			}
			catch(Exception ex)
			{
				Debug.LogWarning($"[Receiver] Failed to append poses.jsonl: {ex.Message}");
			}

			if(!writePerFrameJsonSidecar)
				return;

			try
			{
				File.WriteAllText(Path.Combine(_imagesDir, stem + ".json"), JsonUtility.ToJson(record, true));
			}
			catch(Exception ex)
			{
				Debug.LogWarning($"[Receiver] Failed to write sidecar JSON: {ex.Message}");
			}
		}

		public bool HasReceivedAnyUdpPacket() => _ingest != null && _ingest.HasReceivedAnyUdpPacket();

#if UNITY_EDITOR
		[ContextMenu("Debug/Log UDP receive diagnostics")]
		private void ContextMenuLogReceiveDiagnostics() => LogReceiveDiagnostics();
#endif

		[Serializable]
		private class FramePoseRecord
		{
			public long   stream_frame_id;
			public int    record_index;
			public int    width;
			public int    height;
			public string image_file;
			public string captured_utc;
			public string codec;
			public string coordinate_system;
			public int    stream_protocol;
			public float  px, py, pz;
			public float  qx, qy, qz, qw;
			public float  fx, fy, cx, cy;
		}

		[Serializable]
		private class SessionManifest
		{
			public string created_utc;
			public string listen_port;
			public string unity_version;
		}
	}
}
