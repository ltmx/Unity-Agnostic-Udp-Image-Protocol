using System;
using B = System.Buffer;

namespace QuestVision.StreamUdp
{
	public static class BitConverterExtensions
	{
		public static float ToSingle(this byte[] packet, int dstOffset) => BitConverter.ToSingle(packet, dstOffset);

		public static byte[] Write(this byte[] buf, int dstOff, ushort v)
		{
			B.BlockCopy(BitConverter.GetBytes(v), 0, buf, dstOff, 2);
			return buf;
		}

		public static byte[] Write(this byte[] buf, int dstOff, uint v)
		{
			B.BlockCopy(BitConverter.GetBytes(v), 0, buf, dstOff, 4);
			return buf;
		}

		public static byte[] Write(this byte[] buf, int dstOff, int v)
		{
			B.BlockCopy(BitConverter.GetBytes(v), 0, buf, dstOff, 4);
			return buf;
		}

		public static byte[] Write(this byte[] buf, int dstOff, float v)
		{
			B.BlockCopy(BitConverter.GetBytes(v), 0, buf, dstOff, 4);
			return buf;
		}

		public static uint ToUInt32(this byte[] data, int startIndex) => BitConverter.ToUInt32(data, startIndex);
		public static ushort ToUInt16(this byte[] data, int startIndex) => BitConverter.ToUInt16(data, startIndex);
		public static int ToInt32(this byte[] data, int startIndex) => BitConverter.ToInt32(data, startIndex);
	}
}
