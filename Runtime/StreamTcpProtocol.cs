using System;
using System.Net;
using System.Net.NetworkInformation;
using BC = System.BitConverter;

namespace QuestVision.StreamUdp
{
	/// <summary>
	/// Simplified framing for TCP stream (no chunking required).
	/// Reuses the same metadata structure as UDP.
	/// </summary>
	public static class StreamTcpProtocol
	{
		public const ushort ProtocolVersionV2 = 2;
		public const int HeaderV2Size = 52; // 4 (frameId) + 4 (bytes) + 2 (ver) + 2 (res) + 12 (pos) + 16 (rot) + 16 (intrinsics)

		private const int OffsetFrameId         = 0;
		private const int OffsetTotalBytes      = 4;
		private const int OffsetProtocolVersion = 8;
		private const int OffsetReserved        = 10;
		private const int OffsetPosX            = 12;
		private const int OffsetQx              = 24;
		private const int OffsetFx              = 40;

		public static void WriteHeaderV2(byte[] packet, uint frameId, int totalPayloadBytes, in StreamFrameMetadata meta)
		{
			packet.Write(OffsetFrameId, frameId)
			.Write(OffsetTotalBytes, totalPayloadBytes)
			.Write(OffsetProtocolVersion, ProtocolVersionV2)
			.Write(OffsetReserved, (ushort)0)
			.Write(OffsetPosX, meta.px)
			.Write(OffsetPosX + 4, meta.py)
			.Write(OffsetPosX + 8, meta.pz)
			.Write(OffsetQx, meta.qx)
			.Write(OffsetQx + 4, meta.qy)
			.Write(OffsetQx + 8, meta.qz)
			.Write(OffsetQx + 12, meta.qw)
			.Write(OffsetFx, meta.fx)
			.Write(OffsetFx + 4, meta.fy)
			.Write(OffsetFx + 8, meta.cx)
			.Write(OffsetFx + 12, meta.cy);
		}

		public static StreamFrameMetadata ReadMetadataV2(byte[] data)
		{
			return new StreamFrameMetadata
			{
				protocol_version = ProtocolVersionV2,
				px = data.ToSingle(OffsetPosX),
				py = data.ToSingle(OffsetPosX + 4),
				pz = data.ToSingle(OffsetPosX + 8),
				qx = data.ToSingle(OffsetQx),
				qy = data.ToSingle(OffsetQx + 4),
				qz = data.ToSingle(OffsetQx + 8),
				qw = data.ToSingle(OffsetQx + 12),
				fx = data.ToSingle(OffsetFx),
				fy = data.ToSingle(OffsetFx + 4),
				cx = data.ToSingle(OffsetFx + 8),
				cy = data.ToSingle(OffsetFx + 12)
			};
		}
	}
}
