using System;
using System.Security.Cryptography;
using System.Text;

namespace QuestVision.StreamUdp
{
	public static class StreamWebSocketProtocol
	{
		private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

		public static string ComputeAcceptKey(string clientKey)
		{
			using (var sha1 = SHA1.Create())
			{
				byte[] hashBytes = sha1.ComputeHash(Encoding.UTF8.GetBytes(clientKey + WebSocketGuid));
				return Convert.ToBase64String(hashBytes);
			}
		}

		public static byte[] CreateClientHandshake(string host, int port, string key)
		{
			string req = $"GET /stream HTTP/1.1\r\n" +
			             $"Host: {host}:{port}\r\n" +
			             $"Upgrade: websocket\r\n" +
			             $"Connection: Upgrade\r\n" +
			             $"Sec-WebSocket-Key: {key}\r\n" +
			             $"Sec-WebSocket-Version: 13\r\n\r\n";
			return Encoding.UTF8.GetBytes(req);
		}

		public static byte[] CreateServerHandshakeResponse(string acceptKey)
		{
			string res = $"HTTP/1.1 101 Switching Protocols\r\n" +
			             $"Upgrade: websocket\r\n" +
			             $"Connection: Upgrade\r\n" +
			             $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";
			return Encoding.UTF8.GetBytes(res);
		}

		/// <summary>
		/// Wraps binary payload in a WebSocket frame (Client to Server requires masking).
		/// </summary>
		public static byte[] WrapClientFrame(byte[] payload, int payloadOffset, int payloadLength, out int frameLength)
		{
			// Max header size for masking = 2 + 8 (ext payload) + 4 (mask) = 14 bytes
			byte[] frame = new byte[14 + payloadLength];
			
			frame[0] = 0x82; // FIN + Binary opcode
			
			int headerOffset;
			if (payloadLength <= 125)
			{
				frame[1] = (byte)(payloadLength | 0x80); // 0x80 = Mask bit
				headerOffset = 2;
			}
			else if (payloadLength <= 65535)
			{
				frame[1] = (byte)(126 | 0x80);
				frame[2] = (byte)(payloadLength >> 8);
				frame[3] = (byte)(payloadLength & 0xFF);
				headerOffset = 4;
			}
			else
			{
				frame[1] = (byte)(127 | 0x80);
				// Unity runs on 32-bit/64-bit systems, but payloadLength is int, so upper 4 bytes are 0
				frame[2] = frame[3] = frame[4] = frame[5] = 0;
				frame[6] = (byte)(payloadLength >> 24);
				frame[7] = (byte)(payloadLength >> 16);
				frame[8] = (byte)(payloadLength >> 8);
				frame[9] = (byte)(payloadLength & 0xFF);
				headerOffset = 10;
			}

			// Generate random mask key
			byte[] maskKey = new byte[4];
			new System.Random().NextBytes(maskKey);
			Buffer.BlockCopy(maskKey, 0, frame, headerOffset, 4);
			headerOffset += 4;

			// Copy and mask payload
			for (int i = 0; i < payloadLength; i++)
			{
				frame[headerOffset + i] = (byte)(payload[payloadOffset + i] ^ maskKey[i % 4]);
			}

			frameLength = headerOffset + payloadLength;
			return frame;
		}

		/// <summary>
		/// Unmasks payload in-place (Server receiving from Client)
		/// </summary>
		public static void Unmask(byte[] buffer, int offset, int length, byte[] maskKey)
		{
			for (int i = 0; i < length; i++)
			{
				buffer[offset + i] ^= maskKey[i % 4];
			}
		}
	}
}