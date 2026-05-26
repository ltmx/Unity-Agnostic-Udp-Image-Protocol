using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace QuestVision.StreamUdp
{
	/// Sends discovery datagrams over every practical path: global broadcast, per-interface broadcast,
	/// subnet broadcast, and default-gateway unicast (phone hotspot / USB tether / PC hotspot).
	public static class StreamUdpDiscoveryTransport
	{
		public struct SendStats
		{
			public int GlobalBroadcast;
			public int SubnetBroadcast;
			public int InterfaceBroadcast;
			public int GatewayUnicast;
			public int Total;

			public void Add(SendStats other)
			{
				GlobalBroadcast += other.GlobalBroadcast;
				SubnetBroadcast += other.SubnetBroadcast;
				InterfaceBroadcast += other.InterfaceBroadcast;
				GatewayUnicast += other.GatewayUnicast;
				Total += other.Total;
			}
		}

		public static SendStats AnnounceReceiverEverywhere(int discoveryPort)
		{
			var total = new SendStats();
			
			// To avoid Windows Strong Host Model dropping packets that cross interfaces,
			// we must explicitly broadcast each interface's IP only out of that specific interface.
			foreach(LocalIPv4Info info in StreamUdpNetworkUtils.GetActiveIPv4Addresses())
			{
				byte[] payload = StreamUdpDiscovery.BuildReceiverPayload(info.Address.ToString());

				if(info.SubnetBroadcast != null &&
				   TrySendFromInterface(info.Address, payload, info.SubnetBroadcast, discoveryPort))
				{
					total.SubnetBroadcast++;
					total.Total++;
				}

				if(TrySendFromInterface(info.Address, payload, IPAddress.Broadcast, discoveryPort))
				{
					total.InterfaceBroadcast++;
					total.Total++;
				}
			}

			// We also do a generic unbound broadcast as a fallback, but we do NOT include an IP,
			// so the phone will use the packet's source IP.
			if(TrySendUnbound(StreamUdpDiscovery.BuildReceiverPayload(null), IPAddress.Broadcast, discoveryPort))
			{
				total.GlobalBroadcast++;
				total.Total++;
			}

			return total;
		}

		public static SendStats BeaconSenderEverywhere(int discoveryPort) =>
			SendPayloadAllPaths(StreamUdpDiscovery.BuildSenderBeaconPayload(), discoveryPort);

		public static SendStats SendPayloadFromBoundClient(UdpClient client, byte[] payload, int destinationPort)
		{
			if(client == null)
				return SendPayloadAllPaths(payload, destinationPort);

			var stats = new SendStats();
			if(payload == null || payload.Length == 0 || destinationPort <= 0)
				return stats;

			var localEndPoint = client.Client.LocalEndPoint as IPEndPoint;
			IPAddress localIp = localEndPoint?.Address;

			if(TrySendFromClient(client, payload, IPAddress.Broadcast, destinationPort))
			{
				stats.GlobalBroadcast++;
				stats.Total++;
			}

			List<LocalIPv4Info> locals = StreamUdpNetworkUtils.GetActiveIPv4Addresses();
			foreach(LocalIPv4Info info in locals)
			{
				if(localIp != null && !localIp.Equals(IPAddress.Any) && !localIp.Equals(IPAddress.IPv6Any) &&
				   !info.Address.Equals(localIp))
					continue;

				if(TrySendFromClient(client, payload, IPAddress.Broadcast, destinationPort))
				{
					stats.InterfaceBroadcast++;
					stats.Total++;
				}

				if(info.SubnetBroadcast != null &&
				   TrySendFromClient(client, payload, info.SubnetBroadcast, destinationPort))
				{
					stats.SubnetBroadcast++;
					stats.Total++;
				}
			}

			foreach(IPAddress gateway in GetDefaultGateways())
			{
				if(TrySendFromClient(client, payload, gateway, destinationPort))
				{
					stats.GatewayUnicast++;
					stats.Total++;
				}
			}

			return stats;
		}

		public static SendStats SendPayloadAllPaths(byte[] payload, int destinationPort)
		{
			var stats = new SendStats();
			if(payload == null || payload.Length == 0 || destinationPort <= 0)
				return stats;

			if(TrySendUnbound(payload, IPAddress.Broadcast, destinationPort))
			{
				stats.GlobalBroadcast++;
				stats.Total++;
			}

			List<LocalIPv4Info> locals = StreamUdpNetworkUtils.GetActiveIPv4Addresses();
			foreach(LocalIPv4Info info in locals)
			{
				if(TrySendFromInterface(info.Address, payload, IPAddress.Broadcast, destinationPort))
				{
					stats.InterfaceBroadcast++;
					stats.Total++;
				}

				if(info.SubnetBroadcast != null &&
				   TrySendFromInterface(info.Address, payload, info.SubnetBroadcast, destinationPort))
				{
					stats.SubnetBroadcast++;
					stats.Total++;
				}
			}

			foreach(IPAddress gateway in GetDefaultGateways())
			{
				if(TrySendUnbound(payload, gateway, destinationPort))
				{
					stats.GatewayUnicast++;
					stats.Total++;
				}

				foreach(LocalIPv4Info info in locals)
				{
					if(!TrySendFromInterface(info.Address, payload, gateway, destinationPort))
						continue;
					stats.GatewayUnicast++;
					stats.Total++;
				}
			}

			return stats;
		}

		public static IPAddress PickLocalReplyAddress(IPAddress remoteIp)
		{
			List<LocalIPv4Info> locals = StreamUdpNetworkUtils.GetActiveIPv4Addresses();
			if(locals.Count == 0)
				return null;

			foreach(LocalIPv4Info info in locals)
			{
				if(SharesSubnet(info.Address, remoteIp, info))
					return info.Address;
			}

			return locals[0].Address;
		}

		public static bool TrySendUnicast(IPAddress localIp, byte[] payload, IPAddress destination, int port)
		{
			try
			{
				using var client = new UdpClient(new IPEndPoint(localIp, 0));
				client.Send(payload, payload.Length, new IPEndPoint(destination, port));
				return true;
			}
			catch(SocketException)
			{
				return false;
			}
		}

		static bool TrySendUnbound(byte[] payload, IPAddress destination, int port)
		{
			try
			{
				using var client = new UdpClient(AddressFamily.InterNetwork);
				client.EnableBroadcast = true;
				client.Send(payload, payload.Length, new IPEndPoint(destination, port));
				return true;
			}
			catch(SocketException)
			{
				return false;
			}
		}

		static bool TrySendFromInterface(IPAddress localIp, byte[] payload, IPAddress destination, int port)
		{
			try
			{
				using var client = new UdpClient(new IPEndPoint(localIp, 0));
				client.EnableBroadcast = true;
				return TrySendFromClient(client, payload, destination, port);
			}
			catch(SocketException)
			{
				return false;
			}
		}

		static bool TrySendFromClient(UdpClient client, byte[] payload, IPAddress destination, int port)
		{
			try
			{
				client.Send(payload, payload.Length, new IPEndPoint(destination, port));
				return true;
			}
			catch(SocketException)
			{
				return false;
			}
		}

		static List<IPAddress> GetDefaultGateways()
		{
			return (from ni in NetworkInterface.GetAllNetworkInterfaces()
				where ni.OperationalStatus == OperationalStatus.Up
				from gw in ni.GetIPProperties().GatewayAddresses
				where gw.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(gw.Address) &&
				      !gw.Address.Equals(IPAddress.Any)
				select gw.Address).Distinct().ToList();
		}

		static bool SharesSubnet(IPAddress local, IPAddress remote, LocalIPv4Info info)
		{
			foreach(UnicastIPAddressInformation ua in NetworkInterface.GetAllNetworkInterfaces()
			         .Where(n => n.Name == info.InterfaceName)
			         .SelectMany(n => n.GetIPProperties().UnicastAddresses))
			{
				if(!ua.Address.Equals(local))
					continue;

				byte[] addr = local.GetAddressBytes();
				byte[] rem = remote.GetAddressBytes();
				if(addr.Length != 4 || rem.Length != 4)
					return false;

				byte[] mask = ua.IPv4Mask?.GetAddressBytes();
				if(mask is not { Length: 4 })
				{
					int prefix = ua.PrefixLength;
					if(prefix is <= 0 or > 32)
						return false;
					uint m = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
					mask = new byte[] { (byte)(m >> 24), (byte)(m >> 16), (byte)(m >> 8), (byte)m };
				}

				for(int i = 0; i < 4; i++)
				{
					if((addr[i] & mask[i]) != (rem[i] & mask[i]))
						return false;
				}

				return true;
			}

			return false;
		}
	}
}
