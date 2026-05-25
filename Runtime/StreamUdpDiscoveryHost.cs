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
		private UdpClient _listener;
		private Thread    _thread;
		private volatile bool _running;
		private float     _accumulator;
		private bool      _disposed;
		private int       _discoveryPort;
		private bool      _logActivity;

		public bool TryStart(int discoveryPort, bool logActivity, out string errorMessage)
		{
			errorMessage = null;
			_discoveryPort = discoveryPort;
			_logActivity = logActivity;

			try
			{
				_listener = new UdpClient(discoveryPort);
				_listener.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
			}
			catch(Exception ex)
			{
				errorMessage = ex.Message;
				_listener = null;
				return false;
			}

			_running = true;
			_thread = new Thread(ListenLoop) { IsBackground = true, Name = "UDP-Discovery-Host" };
			_thread.Start();

			Debug.Log($"[Receiver] Discovery host on *:{discoveryPort} — announces {StreamUdpDiscovery.ReceiverPrefix} " +
			          $"(broadcast + subnet + gateway unicast) and replies to {StreamUdpDiscovery.SenderBeacon}.");
			return true;
		}

		public void Dispose()
		{
			if(_disposed)
				return;
			_disposed = true;
			_running = false;
			try
			{
				_listener?.Close();
			}
			catch
			{
				/* ignored */
			}

			_listener = null;
			_thread?.Join(500);
			_thread = null;
		}

		public void Tick(float deltaTime, float intervalSeconds)
		{
			if(_disposed)
				return;

			_accumulator += deltaTime;
			if(_accumulator < intervalSeconds)
				return;
			_accumulator = 0f;

			StreamUdpDiscoveryTransport.SendStats stats =
				StreamUdpDiscoveryTransport.AnnounceReceiverEverywhere(_discoveryPort);

			if(_logActivity)
				Debug.Log($"[Receiver] Discovery announce → :{_discoveryPort}  total={stats.Total}  " +
				          $"(global={stats.GlobalBroadcast} subnet={stats.SubnetBroadcast} if={stats.InterfaceBroadcast} gateway={stats.GatewayUnicast})");
		}

		private void ListenLoop()
		{
			IPEndPoint any = new(IPAddress.Any, 0);
			while(_running)
			{
				try
				{
					byte[] data = _listener.Receive(ref any);
					if(!StreamUdpDiscovery.IsSenderBeacon(data))
						continue;

					IPAddress replyFrom = StreamUdpDiscoveryTransport.PickLocalReplyAddress(any.Address);
					if(replyFrom == null)
						continue;

					byte[] payload = StreamUdpDiscovery.BuildReceiverPayload(replyFrom.ToString());
					if(!StreamUdpDiscoveryTransport.TrySendUnicast(replyFrom, payload, any.Address, _discoveryPort))
						continue;

					if(_logActivity)
						Debug.Log($"[Receiver] Discovery host: unicast reply {replyFrom} → {any.Address}:{_discoveryPort} (beacon from {any}).");
				}
				catch(SocketException ex)
				{
					if(!_running)
						break;
					if(ex.SocketErrorCode is SocketError.Interrupted or SocketError.OperationAborted)
						break;
				}
				catch(ObjectDisposedException)
				{
					break;
				}
				catch(Exception ex)
				{
					if(_running)
						Debug.LogWarning($"[Receiver] Discovery host error: {ex.Message}");
				}
			}
		}
	}
}
