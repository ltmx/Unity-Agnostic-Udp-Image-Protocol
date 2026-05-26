using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using UnityEngine;

namespace QuestVision.StreamUdp
{
	/// PC-side discovery: announces RECEIVER_HERE on all paths and replies to SENDER_HERE on the same port.
	public sealed class StreamUdpDiscoveryHost : IDisposable
	{
		UdpClient listener;
		Thread thread;
		volatile bool running;
		float accumulator;
		bool disposed;
		int discoveryPort;
		bool logActivity;

		volatile int beaconRepliesSinceLog;
		volatile int beaconRepliesTotal;
		string lastBeaconReplyDetail;

		string pendingAnnounceLog;
		int loggedFirstAnnounce;

		public bool TryStart(int discoveryPort, bool logActivity, out string errorMessage)
		{
			errorMessage = null;
			this.discoveryPort = discoveryPort;
			this.logActivity = logActivity;

			try
			{
				listener = new UdpClient();
				listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
				listener.Client.Bind(new IPEndPoint(IPAddress.Any, discoveryPort));
				listener.Client.ReceiveTimeout = 500;

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_WSA
				const int SIO_UDP_CONNRESET = -1744830452;
				try { listener.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null); } catch { }
#endif
			}
			catch(Exception ex)
			{
				errorMessage = ex.Message;
				listener = null;
				return false;
			}

			running = true;
			thread = new Thread(ListenLoop) { IsBackground = true, Name = "UDP-Discovery-Host" };
			thread.Start();

			Debug.Log($"[Receiver] Discovery host on *:{discoveryPort} — announces {StreamUdpDiscovery.ReceiverPrefix} " +
			          $"(broadcast + subnet + gateway unicast) and replies to {StreamUdpDiscovery.SenderBeacon}.");
			return true;
		}

		public void Dispose()
		{
			if(disposed)
				return;
			disposed = true;
			running = false;
			try
			{
				listener?.Close();
			}
			catch
			{
				/* ignored */
			}

			listener = null;
			thread?.Join(500);
			thread = null;
		}

		public void Tick(float deltaTime, float intervalSeconds)
		{
			if(disposed)
				return;

			FlushBeaconReplyLog();
			FlushAnnounceLog();
		}

		void FlushAnnounceLog()
		{
			if(!logActivity)
				return;

			string msg = Interlocked.Exchange(ref pendingAnnounceLog, null);
			if(msg != null)
				Debug.Log(msg);
		}

		void FlushBeaconReplyLog()
		{
			if(!logActivity)
				return;

			int count = Interlocked.Exchange(ref beaconRepliesSinceLog, 0);
			if(count <= 0)
				return;

			string detail = lastBeaconReplyDetail ?? "—";
			Debug.Log(count == 1
				? $"[Receiver] Discovery host: unicast reply {detail}."
				: $"[Receiver] Discovery host: unicast reply ×{count} (last {detail}).");
		}

		void ListenLoop()
		{
			IPEndPoint any = new(IPAddress.Any, 0);
			int lastAnnounce = Environment.TickCount - 2000;

			while(running)
			{
				int now = Environment.TickCount;
				if(now - lastAnnounce >= 2000 || now < lastAnnounce)
				{
					lastAnnounce = now;
					StreamUdpDiscoveryTransport.SendStats stats =
						StreamUdpDiscoveryTransport.AnnounceReceiverEverywhere(discoveryPort);

					if(logActivity && Interlocked.CompareExchange(ref loggedFirstAnnounce, 1, 0) == 0)
					{
						Interlocked.Exchange(ref pendingAnnounceLog, 
							$"[Receiver] Discovery announce → :{discoveryPort}  total={stats.Total}  " +
							$"(global={stats.GlobalBroadcast} subnet={stats.SubnetBroadcast} if={stats.InterfaceBroadcast} gateway={stats.GatewayUnicast})");
					}
				}

				try
				{
					byte[] data = listener.Receive(ref any);
					if(!StreamUdpDiscovery.IsSenderBeacon(data))
						continue;

					IPAddress replyFrom = StreamUdpDiscoveryTransport.PickLocalReplyAddress(any.Address);
					if(replyFrom == null)
						continue;

					byte[] payload = StreamUdpDiscovery.BuildReceiverPayload(replyFrom.ToString());
					bool sent = StreamUdpDiscoveryTransport.TrySendUnicast(replyFrom, payload, any.Address, any.Port);
					if(!sent && any.Port != discoveryPort)
						sent = StreamUdpDiscoveryTransport.TrySendUnicast(replyFrom, payload, any.Address, discoveryPort);

					if(!sent)
						continue;

					int total = Interlocked.Increment(ref beaconRepliesTotal);
					if(logActivity)
					{
						Interlocked.Increment(ref beaconRepliesSinceLog);
						lastBeaconReplyDetail = $"{replyFrom} → {any.Address}:{any.Port} (beacon from {any})";
						if(total == 5)
							Debug.LogWarning("[Receiver] Discovery replies sent but no WebSocket yet — ensure preview is listening and firewall allows inbound TCP on the stream port.");
					}
				}
				catch(SocketException ex)
				{
					if(!running)
						break;
					if(ex.SocketErrorCode is SocketError.Interrupted or SocketError.OperationAborted)
						break;
					if(ex.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock or SocketError.ConnectionReset)
						continue;
					
					Thread.Sleep(10);
				}
				catch(ObjectDisposedException)
				{
					break;
				}
				catch(Exception ex)
				{
					if(running)
						Debug.LogWarning($"[Receiver] Discovery host error: {ex.Message}");
				}
			}
		}
	}
}
