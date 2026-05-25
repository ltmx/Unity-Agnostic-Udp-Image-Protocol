namespace QuestVision.StreamUdp
{
	/// Thread-safe snapshot from <see cref="StreamUdpReceiver.GetReceiveDebugSnapshot"/> or ingest.
	public struct UdpReceiveDebugSnapshot
	{
		public long TotalUdpPackets;
		public long TotalUdpBytes;

		/// Full JPEG blobs handed to the main thread (reassembly complete).
		public long TotalAssembledJpegFrames;

		/// Successful <c>LoadImage</c> decodes (lifetime).
		public long TotalDecodedJpegFrames;

		public int    InFlightReassemblyFrames;
		public string LastRemoteEndPoint;
		public string LastPacketTimeUtc;
	}
}
