namespace ScreenLink.Core.Protocol;

/// <summary>
/// 发送端打包器：把一帧编码数据切成 UDP 包，并生成 FEC 冗余包。
/// 对应方案文档 §3.3 / §3.4。
/// </summary>
public sealed class MediaPacketizer
{
    private uint _nextSeq;
    private ushort _nextFrameId;

    /// <summary>已发送的帧数。</summary>
    public long FramesSent { get; private set; }

    /// <summary>已发送的包数。</summary>
    public long PacketsSent { get; private set; }

    /// <summary>已发送的字节数（含包头）。</summary>
    public long BytesSent { get; private set; }

    public MediaPacketizer(uint startSeq = 1, ushort startFrameId = 0)
    {
        _nextSeq = startSeq;
        _nextFrameId = startFrameId;
    }

    /// <summary>
    /// 打包一帧。frameData 为编码后的裸码流（H.264/HEVC/AV1）。
    /// </summary>
    public List<byte[]> Packetize(ReadOnlySpan<byte> frameData, bool keyFrame, ulong ptsUs)
    {
        int total = frameData.Length;
        int packetCount = (total + ProtocolConstants.MaxPayloadSize - 1) / ProtocolConstants.MaxPayloadSize;
        if (packetCount == 0) packetCount = 1;

        ushort frameId = _nextFrameId++;
        uint frameStartSeq = _nextSeq;

        var payloads = new List<byte[]>(packetCount);
        var output = new List<byte[]>(packetCount + (packetCount + ProtocolConstants.FecGroupSize - 1) / ProtocolConstants.FecGroupSize);

        for (int i = 0; i < packetCount; i++)
        {
            int offset = i * ProtocolConstants.MaxPayloadSize;
            int len = Math.Min(ProtocolConstants.MaxPayloadSize, Math.Max(0, total - offset));
            var payload = frameData.Slice(offset, len).ToArray();
            payloads.Add(payload);

            byte flags = 0;
            if (i == 0) flags |= (byte)PacketFlags.FirstOfFrame;
            if (keyFrame && i == 0) flags |= (byte)PacketFlags.KeyFrame;
            if (i == packetCount - 1) flags |= (byte)PacketFlags.FrameEnd;

            var header = new MediaHeader
            {
                Magic = ProtocolConstants.Magic,
                Type = (byte)PacketType.Video,
                Flags = flags,
                Stream = 0,
                Sequence = _nextSeq++,
                PtsUs = ptsUs,
                FrameId = frameId,
                PayloadLength = (ushort)len,
                FecGroup = (uint)(i / ProtocolConstants.FecGroupSize)
            };
            output.Add(Pack(header, payload));
        }

        // 生成 FEC 冗余包
        int groupCount = (packetCount + ProtocolConstants.FecGroupSize - 1) / ProtocolConstants.FecGroupSize;
        for (int g = 0; g < groupCount; g++)
        {
            int from = g * ProtocolConstants.FecGroupSize;
            int to = Math.Min(packetCount, from + ProtocolConstants.FecGroupSize);
            var group = payloads.GetRange(from, to - from);
            var parity = FecCodec.Encode(frameStartSeq + (uint)from, group);

            var header = new MediaHeader
            {
                Magic = ProtocolConstants.Magic,
                Type = (byte)PacketType.Fec,
                Flags = (byte)PacketFlags.Parity,
                Stream = 0,
                Sequence = _nextSeq++,
                PtsUs = ptsUs,
                FrameId = frameId,
                PayloadLength = (ushort)parity.Length,
                FecGroup = (uint)g
            };
            output.Add(Pack(header, parity));
        }

        long bytes = 0;
        foreach (var p in output) bytes += p.Length;
        BytesSent += bytes;
        PacketsSent += output.Count;
        FramesSent++;

        return output;
    }

    private static byte[] Pack(in MediaHeader header, ReadOnlySpan<byte> payload)
    {
        var buf = new byte[ProtocolConstants.HeaderSize + payload.Length];
        var h = header;
        h.PayloadLength = (ushort)payload.Length;
        h.WriteTo(buf);
        payload.CopyTo(buf.AsSpan(ProtocolConstants.HeaderSize));
        return buf;
    }
}