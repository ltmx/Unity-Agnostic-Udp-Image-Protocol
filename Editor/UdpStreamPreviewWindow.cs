using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace QuestVision.StreamUdp.Editor
{
	public class UdpStreamPreviewWindow : EditorWindow
	{
		StreamTcpJpegIngest ingest;
		StreamUdpDiscoveryHost discoveryHost;

		IntegerField listenPortField;
		IntegerField discoveryPortField;
		Toggle discoveryToggle;
		Toggle discoveryLogToggle;
		Toggle verboseLogToggle;

		Toggle recordToggle;
		TextField sessionPrefixField;
		Toggle sidecarToggle;

		string sessionRootPath;
		string imagesDir;
		string posesJsonlPath;
		int recordSequence;
		bool recordingStartFailed;

		Button startButton;
		Button stopButton;
		Button configureFirewallButton;
		Button refreshFirewallButton;

		Label localIpLabel;
		Label firewallLabel;

		Image previewImage;
		Label previewPlaceholder;

		Label statusLabel;

		VisualElement pillUdp;
		VisualElement pillBytes;
		VisualElement pillInflight;
		VisualElement pillDecoded;
		VisualElement pillLast;

		Texture2D previewTex;

		bool listening;
		float lastEditorTime;
		float evictAccum;
		float waitHintAccum;
		bool firewallIsConfigured;

		void OnEnable() =>
			lastEditorTime = (float)EditorApplication.timeSinceStartup;

		void CreateGUI()
		{
			VisualElement root = rootVisualElement.Background(new Color(0.13f, 0.13f, 0.14f));

			ScrollView scroll = new ScrollView(ScrollViewMode.Vertical)
				.FlexGrow(1)
				.Padding(0, 0, 0, 4)
				.AddTo(root);

			VisualElement body = scroll.contentContainer.Padding(10, 10, 8, 8);
			body.Add(MakePreviewHeader());
			body.Add(MakeFirewallSection());

			Foldout conn = StreamUdpEditorUi.MakeSectionFoldout("Connection");
			localIpLabel = new Label(FormatLocalIpSummary())
				.Font(10).TextColor(new Color(0.6f, 0.75f, 0.85f))
				.Margin(0, 0, 6, 0);
			conn.Add(localIpLabel);

			VisualElement listenRow = StreamUdpEditorUi.MakeIntField("Listen port", 9000, 1, 65535, _ => RefreshFirewallStatus());
			listenPortField = listenRow.Q<IntegerField>();
			conn.Add(listenRow);
			VisualElement discoveryRow = StreamUdpEditorUi.MakeIntField("Discovery port", 9001, 1, 65535, _ => RefreshFirewallStatus());
			discoveryPortField = discoveryRow.Q<IntegerField>();
			conn.Add(discoveryRow);

			VisualElement discRow = new VisualElement().FlexRow().AlignItems(Align.Center).Margin(0, 0, 4, 0);
			discoveryToggle = new Toggle("Discovery broadcast") { value = true };
			discoveryToggle.FlexGrow(1).Font(11);
			discRow.Add(discoveryToggle);
			conn.Add(discRow);

			VisualElement discLogRow = new VisualElement().FlexRow().AlignItems(Align.Center).Margin(0, 0, 4, 0);
			discoveryLogToggle = new Toggle("Log discovery broadcasts") { value = true };
			discoveryLogToggle.FlexGrow(1).Font(11);
			discLogRow.Add(discoveryLogToggle);

			verboseLogToggle = new Toggle("Verbose WebSocket logs") { value = false };
			verboseLogToggle.FlexGrow(1).Font(11);
			verboseLogToggle.RegisterValueChangedCallback(evt => 
			{
				if (ingest != null)
				{
					ingest.LogEachTcpPacket = evt.newValue;
					ingest.VerboseChunkLogs = evt.newValue;
				}
			});
			discLogRow.Add(verboseLogToggle);
			conn.Add(discLogRow);

			VisualElement ctrlRow = new VisualElement().FlexRow().Margin(0, 0, 10, 4);
			startButton = new Button(StartListening).Text("▶  Start")
				.StyleActionButton(new Color(0.1f, 0.42f, 0.2f)).FlexGrow(1).Height(32).Font(12, FontStyle.Bold).AddTo(ctrlRow);
			stopButton = new Button(StopListening).Text("■  Stop")
				.StyleActionButton(new Color(0.5f, 0.12f, 0.1f)).Width(90).Height(32).Margin(6, 0, 0, 0).Enabled(false).AddTo(ctrlRow);
			conn.Add(ctrlRow);
			body.Add(conn);

			Foldout recording = StreamUdpEditorUi.MakeSectionFoldout("Disk recording (StreamingAssets/Splats)");
			recordToggle = (Toggle)StreamUdpEditorUi.MakeToggle("Save each decoded frame to disk", false, _ => { });
			recording.Add(recordToggle);

			VisualElement prefixRow = new VisualElement().FlexRow().AlignItems(Align.Center).Margin(0, 0, 3, 0);
			new Label("Session prefix").Width(220).Font(11).TextColor(new Color(0.75f, 0.75f, 0.78f)).FlexShrink(0).AddTo(prefixRow);
			sessionPrefixField = new TextField { value = "" };
			sessionPrefixField.tooltip = "Prepended to the session folder name (e.g. quest_run).";
			sessionPrefixField.FlexGrow(1).Font(10);
			prefixRow.Add(sessionPrefixField);
			recording.Add(prefixRow);

			sidecarToggle = (Toggle)StreamUdpEditorUi.MakeToggle("Write per-frame JSON sidecar next to each image", true, _ => { });
			recording.Add(sidecarToggle);
			body.Add(recording);

			Foldout stats = StreamUdpEditorUi.MakeSectionFoldout("Statistics");
			pillUdp = StreamUdpEditorUi.MakeStatPill("WS Conns", "—", new Color(0.25f, 0.55f, 0.75f));
			pillBytes = StreamUdpEditorUi.MakeStatPill("Bytes", "—", new Color(0.45f, 0.5f, 0.75f));
			pillInflight = StreamUdpEditorUi.MakeStatPill("In-flight", "—", new Color(0.55f, 0.4f, 0.75f));
			pillDecoded = StreamUdpEditorUi.MakeStatPill("Decoded", "—", new Color(0.3f, 0.75f, 0.45f));
			pillLast = StreamUdpEditorUi.MakeStatPill("Last remote", "—", new Color(0.65f, 0.55f, 0.3f));
			new VisualElement().FlexRow(Wrap.Wrap).Margin(0, 0, 2, 0)
				.With(pillUdp).With(pillBytes).With(pillInflight).With(pillDecoded).With(pillLast).AddTo(stats);
			body.Add(stats);

			Foldout previewFold = StreamUdpEditorUi.MakeSectionFoldout("Preview");
			VisualElement previewBox = new VisualElement()
				.Background(new Color(0.06f, 0.06f, 0.07f))
				.BorderRadius(4).BorderWidth(1).BorderColor(new Color(0.2f, 0.35f, 0.48f))
				.Padding(6).FlexGrow(1).MinHeight(280);

			previewImage = new Image { scaleMode = ScaleMode.ScaleToFit };
			previewImage.FlexGrow(1).MinHeight(260);
			previewImage.style.display = DisplayStyle.None;
			previewBox.Add(previewImage);

			previewPlaceholder = new Label("Start listening to show the last decoded frame.")
				.Font(11).TextColor(new Color(0.45f, 0.55f, 0.62f)).UnityTextAlign(TextAnchor.MiddleCenter)
				.FlexGrow(1).MinHeight(260);
			previewBox.Add(previewPlaceholder);

			previewFold.Add(previewBox);
			body.Add(previewFold);

			statusLabel = new Label("Idle").TextColor(new Color(0.5f, 0.5f, 0.5f)).Font(10).Margin(0, 0, 0, 6).AddTo(body);

			SyncUiListeningState();
			RefreshFirewallStatus();
		}

		VisualElement MakeFirewallSection()
		{
			VisualElement section = new VisualElement()
				.Background(new Color(0.12f, 0.15f, 0.18f))
				.BorderRadius(4)
				.BorderWidth(1)
				.BorderColor(new Color(0.2f, 0.35f, 0.48f))
				.Padding(8, 8, 6, 6)
				.Margin(0, 0, 8, 0);

			new Label("Windows Firewall").Font(11, FontStyle.Bold)
				.TextColor(new Color(0.55f, 0.8f, 0.95f))
				.Margin(0, 0, 4, 0)
				.AddTo(section);

			new Label("Allow inbound TCP on the stream port and UDP on stream + discovery ports.")
				.Font(10)
				.TextColor(new Color(0.6f, 0.68f, 0.74f))
				.Margin(0, 0, 6, 0)
				.AddTo(section);

			VisualElement btnRow = new VisualElement().FlexRow().AlignItems(Align.Center).Margin(0, 0, 4, 0);
			configureFirewallButton = new Button(ConfigureFirewall).Text("Configure")
				.StyleActionButton(new Color(0.15f, 0.35f, 0.5f))
				.FlexGrow(1)
				.Height(30)
				.Font(11, FontStyle.Bold)
				.AddTo(btnRow);
			configureFirewallButton.tooltip = "Create one inbound UDP firewall rule (accept UAC once). Safe to click again — removes duplicates.";

			refreshFirewallButton = new Button(RefreshFirewallStatus).Text("Refresh")
				.StyleActionButton(new Color(0.22f, 0.22f, 0.26f))
				.Width(88)
				.Height(30)
				.Margin(6, 0, 0, 0)
				.Font(11)
				.AddTo(btnRow);
			section.Add(btnRow);

			firewallLabel = new Label().Font(10).Margin(0, 0, 0, 0).AddTo(section);
			return section;
		}

		static VisualElement MakePreviewHeader()
		{
			VisualElement header = new VisualElement().Background(new Color(0.06f, 0.12f, 0.18f))
				.Padding(12, 12, 10, 10)
				.Margin(0, 0, 0, 8)
				.BorderBottom(2, new Color(0.2f, 0.45f, 0.65f))
				.BorderTopRadius(4);

			new Label("WebSocket Stream Preview").Font(16, FontStyle.Bold)
				.TextColor(new Color(0.35f, 0.85f, 0.95f)).AddTo(header);
			new Label("Last JPEG frame from WebSocket stream (UDP discovery, WS payload on port 9000)").Font(10)
				.TextColor(new Color(0.55f, 0.72f, 0.82f)).AddTo(header);
			return header;
		}

		static string FormatLocalIpSummary()
		{
			var addrs = StreamUdpNetworkUtils.GetActiveIPv4Addresses();
			if(addrs.Count == 0)
				return "This PC: no active IPv4 addresses found.";

			var sb = new StringBuilder("This PC IPv4: ");
			for(int i = 0; i < addrs.Count; i++)
			{
				if(i > 0)
					sb.Append(", ");
				sb.Append(addrs[i].Address);
			}

			return sb.ToString();
		}

		void StartListening()
		{
			if(listening)
				return;

			int lp = listenPortField.value;
			int dp = discoveryPortField.value;

			localIpLabel?.Text(FormatLocalIpSummary());
			Debug.Log(StreamUdpNetworkUtils.FormatLocalIPv4ListForLog());

			ingest = new StreamTcpJpegIngest();
			ingest.LogEachTcpPacket = verboseLogToggle.value;
			ingest.VerboseChunkLogs = verboseLogToggle.value;
			
			// Attempt to bind explicitly to 0.0.0.0 (IPAddress.Any)
			if(!ingest.TryStart(lp, out string err))
			{
				SetStatus($"Cannot bind port {lp}: {err}", new Color(0.95f, 0.45f, 0.35f));
				ingest = null;
				return;
			}

			RefreshFirewallStatus();

			discoveryHost = null;
			if(discoveryToggle.value)
			{
				discoveryHost = new StreamUdpDiscoveryHost();
				if(!discoveryHost.TryStart(dp, discoveryLogToggle.value, out string hostErr))
				{
					Debug.LogWarning($"[UDP Preview] Discovery host on :{dp} failed: {hostErr}");
					discoveryHost.Dispose();
					discoveryHost = null;
				}
				else if(StreamUdpPreviewFirewall.IsSupported && !firewallIsConfigured)
					Debug.LogWarning($"[UDP Preview] Configure firewall for inbound UDP {lp} and {dp} (Windows Firewall section).");
			}

			listening = true;
			lastEditorTime = (float)EditorApplication.timeSinceStartup;
			evictAccum = 0f;
			waitHintAccum = 0f;
			EditorApplication.update += OnEditorUpdate;

			string disc = discoveryToggle.value
				? $"discovery host :{dp} (broadcast + subnet + gateway + beacon reply)"
				: "discovery off";
			SetStatus($"Listening on WebSocket *:{lp}, {disc}", new Color(0.45f, 0.85f, 0.55f));
			SyncUiListeningState();
		}

		void StopListening()
		{
			if(!listening)
				return;

			EditorApplication.update -= OnEditorUpdate;
			listening = false;

			StopRecordingSession();

			ingest?.Stop();
			ingest = null;
			discoveryHost?.Dispose();
			discoveryHost = null;

			if(previewTex)
			{
				DestroyImmediate(previewTex);
				previewTex = null;
			}

			if(previewImage != null)
			{
				previewImage.image = null;
				previewImage.style.display = DisplayStyle.None;
			}

			if(previewPlaceholder != null)
				previewPlaceholder.style.display = DisplayStyle.Flex;

			SetStatus("Stopped", new Color(0.55f, 0.55f, 0.58f));
			SyncUiListeningState();
			RefreshStats();
		}

		void OnDisable() =>
			StopListening();

		void OnEditorUpdate()
		{
			if(!listening || ingest == null)
				return;

			TickRecordingSession();

			float now = (float)EditorApplication.timeSinceStartup;
			float dt = Mathf.Max(0f, now - lastEditorTime);
			lastEditorTime = now;

			if(discoveryToggle.value && discoveryHost != null)
				discoveryHost.Tick(dt, 1f);

			CompletedJpegFrame last = default;
			bool got = false;
			while(ingest.TryDequeue(out CompletedJpegFrame f))
			{
				last = f;
				got = true;
			}

			if(got)
				DecodeAndShow(last);

			evictAccum += dt;
			if(evictAccum >= 2f)
			{
				evictAccum = 0f;
				ingest.EvictStaleFrames();
			}

			// Throttle UI updates to ~10fps to avoid editor lag
			if(Mathf.FloorToInt(now * 10) > Mathf.FloorToInt((now - dt) * 10))
			{
				RefreshStats();
				UpdateListeningStatus();
			}
			waitHintAccum += dt;
		}

		void UpdateListeningStatus()
		{
			if(ingest == null)
				return;

			UdpReceiveDebugSnapshot s = ingest.GetSnapshot();
			if(s.TotalDecodedJpegFrames > 0)
			{
				string remote = string.IsNullOrEmpty(s.LastRemoteEndPoint) ? "sender" : s.LastRemoteEndPoint;
				SetStatus($"Receiving from {remote}", new Color(0.45f, 0.85f, 0.55f));
				waitHintAccum = 0f;
				return;
			}

			if(s.TotalUdpPackets > 0)
			{
				SetStatus("Receiving WebSocket — decode pending", new Color(0.85f, 0.75f, 0.35f));
				waitHintAccum = 0f;
				return;
			}

			int lp = listenPortField?.value ?? 9000;
			int dp = discoveryPortField?.value ?? 9001;
			string hint = discoveryToggle.value
				? $"Listening :{lp}, broadcasting discovery :{dp} — waiting for sender"
				: $"Listening :{lp} — discovery off, sender needs static IP";

			if(waitHintAccum >= 5f)
			{
				if(StreamUdpPreviewFirewall.IsSupported && !firewallIsConfigured)
					hint += " — click Configure firewall (Windows section)";
			}

			SetStatus(hint, new Color(0.55f, 0.72f, 0.82f));
		}

		void DecodeAndShow(CompletedJpegFrame pending)
		{
			byte[] jpeg = pending.JpegBytes;

			if(!StreamUdpJpegCodec.TryDecodeToTexture(jpeg, ref previewTex))
			{
				SetStatus("JPEG decode failed", new Color(0.95f, 0.55f, 0.35f));
				return;
			}

			ingest.NotifyDecodedFrame();
			previewImage.image = previewTex;
			previewImage.style.display = DisplayStyle.Flex;
			if(previewPlaceholder != null)
				previewPlaceholder.style.display = DisplayStyle.None;

			if(sessionRootPath != null)
				SaveRecordedFrame(jpeg, pending, previewTex.width, previewTex.height);
		}

		void TickRecordingSession()
		{
			if(!recordToggle.value)
				recordingStartFailed = false;

			if(recordToggle.value && sessionRootPath == null && !recordingStartFailed)
				StartRecordingSession();
			else if(!recordToggle.value && sessionRootPath != null)
				StopRecordingSession();
		}

		void StartRecordingSession()
		{
			try
			{
				Directory.CreateDirectory(Application.streamingAssetsPath);

				string splatsRoot = Path.Combine(Application.streamingAssetsPath, "Splats");
				Directory.CreateDirectory(splatsRoot);

				string prefix = sessionPrefixField != null ? sessionPrefixField.value : "";
				var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
				string sessionName = string.IsNullOrWhiteSpace(prefix) ? stamp : $"{prefix.Trim()}_{stamp}";

				sessionRootPath = Path.Combine(splatsRoot, sessionName);
				imagesDir = Path.Combine(sessionRootPath, "images");
				Directory.CreateDirectory(imagesDir);
				posesJsonlPath = Path.Combine(sessionRootPath, "poses.jsonl");
				recordSequence = 0;

				string manifestPort = listenPortField != null ? listenPortField.value.ToString() : "9000";
				var manifest = new SessionManifest
				{
					created_utc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
					listen_port = manifestPort,
					unity_version = Application.unityVersion
				};
				File.WriteAllText(Path.Combine(sessionRootPath, "session.json"), JsonUtility.ToJson(manifest, true));

				Debug.Log($"[UDP Preview] Recording session → {sessionRootPath}");
				AssetDatabase.Refresh();
			}
			catch(Exception ex)
			{
				Debug.LogError($"[UDP Preview] Failed to start recording session: {ex.Message}");
				sessionRootPath = null;
				imagesDir = null;
				posesJsonlPath = null;
				recordingStartFailed = true;
			}
		}

		void StopRecordingSession()
		{
			if(sessionRootPath == null)
				return;
			Debug.Log($"[UDP Preview] Recording stopped. Session: {sessionRootPath}  (frames saved: {recordSequence})");
			sessionRootPath = null;
			imagesDir = null;
			posesJsonlPath = null;
			AssetDatabase.Refresh();
		}

		void SaveRecordedFrame(byte[] jpegBytes, CompletedJpegFrame pending, int width, int height)
		{
			if(imagesDir == null || posesJsonlPath == null)
				return;

			recordSequence++;
			var stem = $"frame_{recordSequence:000000}";
			var imageFile = $"{stem}.jpg";
			string imagePath = Path.Combine(imagesDir, imageFile);

			try
			{
				File.WriteAllBytes(imagePath, jpegBytes);
			}
			catch(Exception ex)
			{
				Debug.LogWarning($"[UDP Preview] Failed to write {imagePath}: {ex.Message}");
				return;
			}

			var utc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
			StreamFrameMetadata m = pending.Meta;
			var record = new FramePoseRecord
			{
				stream_frame_id = pending.FrameId,
				record_index = recordSequence,
				width = width,
				height = height,
				image_file = Path.Combine("images", imageFile).Replace('\\', '/'),
				captured_utc = utc,
				codec = "jpeg",
				coordinate_system = "unity-left-handed",
				stream_protocol = m.protocol_version,
				px = m.px, py = m.py, pz = m.pz,
				qx = m.qx, qy = m.qy, qz = m.qz, qw = m.qw,
				fx = m.fx, fy = m.fy, cx = m.cx, cy = m.cy
			};

			string line = JsonUtility.ToJson(record);
			try
			{
				File.AppendAllText(posesJsonlPath, line + "\n");
			}
			catch(Exception ex)
			{
				Debug.LogWarning($"[UDP Preview] Failed to append poses.jsonl: {ex.Message}");
			}

			if(sidecarToggle == null || !sidecarToggle.value)
				return;

			try
			{
				File.WriteAllText(Path.Combine(imagesDir, stem + ".json"), JsonUtility.ToJson(record, true));
			}
			catch(Exception ex)
			{
				Debug.LogWarning($"[UDP Preview] Failed to write sidecar JSON: {ex.Message}");
			}
		}

		void RefreshStats()
		{
			if(pillUdp == null)
				return;

			if(ingest == null)
			{
				StreamUdpEditorUi.SetStatValue(pillUdp, "—");
				StreamUdpEditorUi.SetStatValue(pillBytes, "—");
				StreamUdpEditorUi.SetStatValue(pillInflight, "—");
				StreamUdpEditorUi.SetStatValue(pillDecoded, "—");
				StreamUdpEditorUi.SetStatValue(pillLast, "—");
				return;
			}

			UdpReceiveDebugSnapshot s = ingest.GetSnapshot();
			
			// Only update if values changed to avoid UI layout overhead
			if(s.TotalUdpPackets.ToString() != (pillUdp.Q<Label>("pill_val")?.text))
			{
				StreamUdpEditorUi.SetStatValue(pillUdp, s.TotalUdpPackets.ToString());
				StreamUdpEditorUi.SetStatValue(pillBytes, s.TotalUdpBytes.ToString());
				StreamUdpEditorUi.SetStatValue(pillInflight, s.InFlightReassemblyFrames.ToString());
				StreamUdpEditorUi.SetStatValue(pillDecoded, s.TotalDecodedJpegFrames.ToString());
				string last = string.IsNullOrEmpty(s.LastRemoteEndPoint) ? "—" : s.LastRemoteEndPoint;
				StreamUdpEditorUi.SetStatValue(pillLast, last);
			}
		}

		void SetStatus(string msg, Color color) =>
			statusLabel?.Text(msg).TextColor(color);

		void SyncUiListeningState()
		{
			bool on = listening;
			startButton?.SetEnabled(!on);
			stopButton?.SetEnabled(on);
			listenPortField?.SetEnabled(!on);
			discoveryPortField?.SetEnabled(!on);
			discoveryToggle?.SetEnabled(!on);
			discoveryLogToggle?.SetEnabled(!on);
		}

		void ConfigureFirewall()
		{
			int lp = listenPortField?.value ?? 9000;
			int dp = discoveryPortField?.value ?? 9001;

			if(!StreamUdpPreviewFirewall.TryConfigure(lp, dp, out string message))
			{
				SetStatus(message, new Color(0.95f, 0.45f, 0.35f));
				Debug.LogWarning($"[UDP Preview] {message}");
				return;
			}

			SetStatus(message, new Color(0.55f, 0.75f, 0.9f));
			Debug.Log($"[UDP Preview] {message}");
			RefreshFirewallStatus();
		}

		void RefreshFirewallStatus()
		{
			if(firewallLabel == null)
				return;

			int lp = listenPortField?.value ?? 9000;
			int dp = discoveryPortField?.value ?? 9001;
			StreamUdpPreviewFirewall.StatusSnapshot status = StreamUdpPreviewFirewall.QueryStatus(lp, dp);
			firewallIsConfigured = status.Status == StreamUdpPreviewFirewall.FirewallStatus.Configured;

			firewallLabel.text = status.Status switch
			{
				StreamUdpPreviewFirewall.FirewallStatus.Configured => $"Firewall: {status.Detail}",
				StreamUdpPreviewFirewall.FirewallStatus.Duplicates => $"Firewall: {status.Detail}",
				StreamUdpPreviewFirewall.FirewallStatus.NotConfigured =>
					$"Firewall: {status.Detail} Click Configure once (accept UAC).",
				_ => $"Firewall: {status.Detail}"
			};

			firewallLabel.style.color = status.Status switch
			{
				StreamUdpPreviewFirewall.FirewallStatus.Configured => new Color(0.5f, 0.85f, 0.55f),
				StreamUdpPreviewFirewall.FirewallStatus.Duplicates => new Color(0.95f, 0.75f, 0.35f),
				StreamUdpPreviewFirewall.FirewallStatus.NotConfigured => new Color(0.85f, 0.55f, 0.45f),
				StreamUdpPreviewFirewall.FirewallStatus.Unsupported => new Color(0.55f, 0.55f, 0.58f),
				_ => new Color(0.65f, 0.75f, 0.85f)
			};

			bool enabled = StreamUdpPreviewFirewall.IsSupported;
			configureFirewallButton?.SetEnabled(enabled);
			refreshFirewallButton?.SetEnabled(enabled);
		}

		[Serializable]
		class FramePoseRecord
		{
			public long stream_frame_id;
			public int record_index;
			public int width;
			public int height;
			public string image_file;
			public string captured_utc;
			public string codec;
			public string coordinate_system;
			public int stream_protocol;
			public float px, py, pz;
			public float qx, qy, qz, qw;
			public float fx, fy, cx, cy;
		}

		[Serializable]
		class SessionManifest
		{
			public string created_utc;
			public string listen_port;
			public string unity_version;
		}

		[MenuItem("Tools/WebSocket Stream Preview")]
		public static void Open()
		{
			var w = GetWindow<UdpStreamPreviewWindow>("WebSocket Stream Preview");
			w.minSize = new Vector2(480, 620);
		}
	}
}
