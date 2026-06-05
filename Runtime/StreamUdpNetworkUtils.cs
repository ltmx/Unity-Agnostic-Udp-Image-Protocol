using System.Collections.Generic;
using System.Linq;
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
	
	public enum ADDRESSFAM
	{
		IPv4,
		IPv6
	}

	public static class StreamUdpNetworkUtils
	{
		public static string GetIPv4Address()
		{
			return GetIP(ADDRESSFAM.IPv4);
		}

		static bool IsValidInterface(NetworkInterface item)
		{
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
			return item.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet && item.OperationalStatus == OperationalStatus.Up;
#else
    return true;
#endif
		}

		static string GetIP(ADDRESSFAM addFam)
		{
			if(addFam == ADDRESSFAM.IPv6 && !Socket.OSSupportsIPv6)
				return null;

			var output = "";

			foreach(NetworkInterface item in NetworkInterface.GetAllNetworkInterfaces())
			{
				if(IsValidInterface(item))
				{
					AddressFamily targetFamily = addFam == ADDRESSFAM.IPv4 
						? AddressFamily.InterNetwork 
						: AddressFamily.InterNetworkV6;
					
					foreach(UnicastIPAddressInformation ip in item.GetIPProperties().UnicastAddresses)
					{
						if (ip.Address.AddressFamily == targetFamily)
							output = ip.Address.ToString();
					}
				}
			}

			return output;
		}

		public static List<LocalIPv4Info> GetActiveIPv4Addresses()
		{
			return (from ni in NetworkInterface.GetAllNetworkInterfaces() 
				where ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback
				from ua in ni.GetIPProperties().UnicastAddresses 
				where ua.Address.AddressFamily == AddressFamily.InterNetwork 
				where !IPAddress.IsLoopback(ua.Address) let bcast = StreamUdpProtocol.TryComputeIPv4Broadcast(ua) 
				select new LocalIPv4Info(ua.Address, bcast, ni.Name, ni.NetworkInterfaceType)).ToList();
		}

		public static string FormatLocalIPv4ListForLog()
		{
			var sb = new StringBuilder("[Receiver] Local IPv4 addresses (PC should broadcast discovery from these):\n");
			foreach(LocalIPv4Info info in GetActiveIPv4Addresses())
				sb.AppendLine($"  • {info.Address,-16}  {info.InterfaceName}  ({info.InterfaceType})");
			return sb.ToString();
		}
	}
}
