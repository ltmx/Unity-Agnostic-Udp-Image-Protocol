using System;
using System.Net;
using System.Net.NetworkInformation;
using BC = System.BitConverter;

namespace QuestVision.StreamUdp
{
	/// Shared UDP framing for camera JPEG stream. V1 = 12-byte header; V2 adds fixed pose + intrinsics.
	public static class StreamUdpProtocol
	{
		public const int ChunkSize = 1200;

		public const int HeaderV1Size = 12;

		/// Little-endian ushort at offset 12 after the V1 fields.
		public const ushort ProtocolVersionV2 = 2;

		/// V1 (12) + ushort ver + ushort reserved + 3 pos + 4 rot + fx fy cx cy.
		public const int HeaderV2Size = 60;

		const int OffsetProtocolVersion = 12;
		const int OffsetPosX            = 16;
		const int OffsetQx              = 28;
		const int OffsetFx              = 44;

		/// Return 12 for legacy sender or 60 when V2 marker is present.
		public static int DetectHeaderSize(byte[] packet, int packetLength)
		{
			if (packetLength < HeaderV2Size)
				return HeaderV1Size;
			var ver = BC.ToUInt16(packet, OffsetProtocolVersion);
			return ver == ProtocolVersionV2 ? HeaderV2Size : HeaderV1Size;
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

		public static StreamFrameMetadata LegacyV1()
		{
			return new StreamFrameMetadata
			{
				protocol_version = 1,
				px = 0,
				py = 0,
				pz = 0,
				qx = 0,
				qy = 0,
				qz = 0,
				qw = 1f,
				fx = -1f,
				fy = -1f,
				cx = -1f,
				cy = -1f
			};
		}

		public static IPAddress TryComputeIPv4Broadcast(UnicastIPAddressInformation ua)
		{
			try
			{
				byte[] addr = ua.Address.GetAddressBytes();
				if (addr.Length != 4)
					return null;

				byte[] maskBytes = null;
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_STANDALONE && !UNITY_EDITOR_OSX && !UNITY_EDITOR_LINUX
				try
				{
					if (ua.IPv4Mask != null)
						maskBytes = ua.IPv4Mask.GetAddressBytes();
				}
				catch(NotImplementedException) { }
#endif
				if (maskBytes is not { Length: 4 })
				{
					int prefix = ua.PrefixLength;
					if (prefix is <= 0 or > 32)
						return null;
					uint mask = prefix == 0 ? 0u : uint.MaxValue << 32 - prefix;
					maskBytes = new byte[4];
					maskBytes[0] = (byte)(mask >> 24);
					maskBytes[1] = (byte)(mask >> 16);
					maskBytes[2] = (byte)(mask >> 8);
					maskBytes[3] = (byte)mask;
				}

				return new IPAddress(new[]
				{
					(byte)(addr[0] | ~maskBytes[0]), (byte)(addr[1] | ~maskBytes[1]), (byte)(addr[2] | ~maskBytes[2]), (byte)(addr[3] | ~maskBytes[3])
				});
			}
			catch
			{
				return null;
			}
		}
	}

	[Serializable]
	public struct StreamFrameMetadata
	{
		public ushort protocol_version;
		///  Camera Transform Positions
		public float  px, py, pz;
		///  Camera Transform Rotations
		public float  qx, qy, qz, qw;
		/// Camera Focal Lengths in Pixels
		/// focal_length = sensor_half_size / tan(fov/2)
		/// For a 1920×1080 camera with 60° vertical FOV:
		/// fy = 540 / tan(30°) = 540 / 0.577 ≈ 935 px
		/// fx = 960 / tan(~90.4°/2) ≈ 935 px  (wider FOV, wider image — roughly same)
		public float fx, fy;
		
		// Principal Point coords, the point where the camera's optical axis pierces the image plane.
		public float cx, cy;
	}
}
