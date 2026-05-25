using System;
using UnityEngine;

namespace QuestVision.StreamUdp
{
	/// Periodic RECEIVER_HERE announcements via broadcast, subnet broadcast, and gateway unicast.
	public sealed class StreamUdpDiscoveryBroadcaster : IDisposable
	{
		private float _accumulator;
		private bool  _disposed;

		public void Dispose() => _disposed = true;

		public void ResetTimer() => _accumulator = 0f;

		public void Tick(float deltaTime, float intervalSeconds, int discoveryPort, bool logDiscoveryBroadcasts)
		{
			if(_disposed)
				return;

			_accumulator += deltaTime;
			if(_accumulator < intervalSeconds)
				return;
			_accumulator = 0f;

			StreamUdpDiscoveryTransport.SendStats stats =
				StreamUdpDiscoveryTransport.AnnounceReceiverEverywhere(discoveryPort);

			if(logDiscoveryBroadcasts)
				Debug.Log($"[Receiver] Discovery announce → :{discoveryPort}  total={stats.Total}  " +
				          $"(global={stats.GlobalBroadcast} subnet={stats.SubnetBroadcast} if={stats.InterfaceBroadcast} gateway={stats.GatewayUnicast})");
		}
	}
}
