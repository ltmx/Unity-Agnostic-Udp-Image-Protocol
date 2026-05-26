using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace QuestVision.StreamUdp
{
	public static class StreamUdpJpegCodec
	{
		/// Encodes RGB24 pixels to JPEG. Must run on the main thread (Unity ImageConversion requirement).
		public static byte[] EncodeRgb24(NativeArray<byte> rgb24, int width, int height, int quality)
		{
			quality = Mathf.Clamp(quality, 1, 100);
			NativeArray<byte> jpg = ImageConversion.EncodeNativeArrayToJPG(
				rgb24, GraphicsFormat.R8G8B8_UNorm, (uint)width, (uint)height, 0, quality);
			try
			{
				var managed = new byte[jpg.Length];
				jpg.CopyTo(managed);
				return managed;
			}
			finally
			{
				if (jpg.IsCreated)
					jpg.Dispose();
			}
		}

		/// Convenience for managed RGB24 buffers (e.g. camera callback). Main thread only.
		public static byte[] EncodeRgb24(byte[] rgb24, int width, int height, int quality)
		{
			var native = new NativeArray<byte>(rgb24, Allocator.Temp);
			try
			{
				return EncodeRgb24(native, width, height, quality);
			}
			finally
			{
				native.Dispose();
			}
		}

		public static byte[] RgbaToRgb24(byte[] rgba)
		{
			byte[] rgb = new byte[rgba.Length / 4 * 3];
			for (int i = 0; i < rgba.Length; i += 4)
			{
				int idx = i / 4 * 3;
				rgb[idx] = rgba[i];
				rgb[idx + 1] = rgba[i + 1];
				rgb[idx + 2] = rgba[i + 2];
			}

			return rgb;
		}

		public static bool TryDecodeToTexture(byte[] jpegBytes, ref Texture2D texture)
		{
			if (jpegBytes == null || jpegBytes.Length == 0)
				return false;

			var decoded = new Texture2D(2, 2, TextureFormat.RGB24, false);
			if (!decoded.LoadImage(jpegBytes, false))
			{
				Object.Destroy(decoded);
				return false;
			}

			if (texture)
			{
#if UNITY_EDITOR
				Object.DestroyImmediate(texture);
#else
				Object.Destroy(texture);
#endif
				
			}
				
			texture = decoded;
			return true;
		}
	}
}
