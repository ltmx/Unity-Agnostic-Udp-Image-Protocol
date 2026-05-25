using System.Net;
using System.Text;

namespace QuestVision.StreamUdp
{
	/// Builds and parses RECEIVER_HERE / SENDER_HERE discovery payloads.
	public static class StreamUdpDiscovery
	{
		public const string ReceiverPrefix = "RECEIVER_HERE";
		public const string SenderBeacon   = "SENDER_HERE";
		public const char   Separator      = '|';

		public static byte[] BuildReceiverPayload(string receiverIPv4)
		{
			if(string.IsNullOrWhiteSpace(receiverIPv4))
				return Encoding.UTF8.GetBytes(ReceiverPrefix);
			return Encoding.UTF8.GetBytes($"{ReceiverPrefix}{Separator}{receiverIPv4.Trim()}");
		}

		public static byte[] BuildSenderBeaconPayload() => Encoding.UTF8.GetBytes(SenderBeacon);

		public static bool IsSenderBeacon(byte[] data)
		{
			if(data == null || data.Length == 0)
				return false;
			return Encoding.UTF8.GetString(data) == SenderBeacon;
		}

		public static bool TryParseReceiverAddress(byte[] data, IPAddress packetSource, out IPAddress receiver)
		{
			receiver = null;
			if(data == null || data.Length == 0)
				return false;

			string msg = Encoding.UTF8.GetString(data);
			int sep = msg.IndexOf(Separator);
			if(sep >= 0 && msg.StartsWith(ReceiverPrefix))
			{
				string ipText = msg.Substring(sep + 1);
				if(IPAddress.TryParse(ipText, out IPAddress embedded))
				{
					receiver = embedded;
					return true;
				}
			}

			if(msg != ReceiverPrefix)
				return false;

			receiver = packetSource;
			return true;
		}
	}
}
