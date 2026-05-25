using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace QuestVision.StreamUdp
{
	public readonly struct LocalIPv4Info
	{
		public readonly IPAddress Address;
		public readonly IPAddress SubnetBroadcast;
		public readonly string    InterfaceName;
		public readonly NetworkInterfaceType InterfaceType;

		public LocalIPv4Info(IPAddress address, IPAddress subnetBroadcast, string interfaceName, NetworkInterfaceType interfaceType)
		{
			Address = address;
			SubnetBroadcast = subnetBroadcast;
			InterfaceName = interfaceName;
			InterfaceType = interfaceType;
		}
	}

	public static class StreamUdpNetworkUtils
	{
		public static string GetIPv4Address()
		{
			return GetIP(ADDRESSFAM.IPv4);
		}

		public static string GetIP(ADDRESSFAM addFam)
		{
			if(addFam == ADDRESSFAM.IPv6 && !Socket.OSSupportsIPv6)
				return null;

			var output = "";

			foreach(NetworkInterface item in NetworkInterface.GetAllNetworkInterfaces())
			{
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
				var wireless = NetworkInterfaceType.Wireless80211;
				var ethernet = NetworkInterfaceType.Ethernet;

				if((item.NetworkInterfaceType == wireless || item.NetworkInterfaceType == ethernet) &&
				   item.OperationalStatus == OperationalStatus.Up)
#endif
				{
					foreach(UnicastIPAddressInformation ip in item.GetIPProperties().UnicastAddresses)
					{
						if(addFam == ADDRESSFAM.IPv4)
						{
							if(ip.Address.AddressFamily == AddressFamily.InterNetwork)
								output = ip.Address.ToString();
						}
						else if(addFam == ADDRESSFAM.IPv6)
						{
							if(ip.Address.AddressFamily == AddressFamily.InterNetworkV6)
								output = ip.Address.ToString();
						}
					}
				}
			}

			return output;
		}

		public static List<LocalIPv4Info> GetActiveIPv4Addresses()
		{
			var list = new List<LocalIPv4Info>();
			foreach(NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
			{
				if(ni.OperationalStatus != OperationalStatus.Up ||
				   ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
					continue;

				foreach(UnicastIPAddressInformation ua in ni.GetIPProperties().UnicastAddresses)
				{
					if(ua.Address.AddressFamily != AddressFamily.InterNetwork)
						continue;
					if(IPAddress.IsLoopback(ua.Address))
						continue;

					IPAddress bcast = StreamUdpProtocol.TryComputeIPv4Broadcast(ua);
					list.Add(new LocalIPv4Info(ua.Address, bcast, ni.Name, ni.NetworkInterfaceType));
				}
			}

			return list;
		}

		public static string FormatLocalIPv4ListForLog()
		{
			var sb = new StringBuilder("[Receiver] Local IPv4 addresses (PC should broadcast discovery from these):\n");
			foreach(LocalIPv4Info info in GetActiveIPv4Addresses())
				sb.AppendLine($"  • {info.Address,-16}  {info.InterfaceName}  ({info.InterfaceType})");
			return sb.ToString();
		}
	}

	public enum ADDRESSFAM
	{
		IPv4,
		IPv6
	}
}
