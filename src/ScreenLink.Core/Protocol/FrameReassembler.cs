namespace ScreenLink.Core.Protocol;

public sealed class ReassembledFrame
{
    public ushort FrameId { get; init; }
    public ulong PtsUs { get; init; }
    public bool KeyFrame { get; init; }
    public byte[] Data { get; init; } = Array.Empty<byte>();
    /// <summary>该帧是否经历过 FEC 恢复（用于统计）。</summary>
    public int FecRecoveredPackets { get; init; }
}

/// <summary>
/// 接收端重组器：处理乱序、FEC 恢复、超时清理，输出完整帧。
/// 对应方案文档 §3.4 / §3.5。
/// </summary>
public sealed class FrameReassembler
{
    private const int MaxFramesInFlight = 6;
    private static readonly TimeSpan FrameTimeout = TimeSpan.FromMilliseconds(600);

    private sealed class FrameAssembly
    {
        public ushort FrameId;
        public uint StartSeq = uint.MaxValue;
        public uint EndSeq = uint.MaxValue;
        /// <summary>是否已知帧起始序号。未知时绝不能交付，否则会把半帧当整帧。</summary>
        public bool StartKnown;
        public ulong PtsUs;
        public bool KeyFrame;
        public bool HasEnd;
        public long CreatedTicks;
        public int FecRecovered;

        public readonly Dictionary<uint, byte[]> Packets = new();
        public readonly Dictionary<uint, byte[]> Parities = new();
    }

    private readonly Dictionary<ushort, FrameAssembly> _frames = new();
    private readonly object _lock = new();

    public long PacketsReceived { get; private set; }
    public long PacketsLost { get; private set; }
    public long FecRecoveredCount { get; private set; }
    public long FramesDelivered { get; private set; }
    public long BytesReceived { get; private set; }

    /// <summary>提交一个 UDP 数据报，返回本次可交付的完整帧（通常 0 或 1 个）。</summary>
    public IReadOnlyList<ReassembledFrame> Push(ReadOnlySpan<byte> datagram)
    {
        if (!MediaHeader.TryParse(datagram, out var header)) return Array.Empty<ReassembledFrame>();

        var result = new List<ReassembledFrame>(1);
        lock (_lock)
        {
            BytesReceived += datagram.Length;

            if (header.PacketType == PacketType.Fec)
            {
                var asm = GetOrCreate(header.FrameId);
                var parity = datagram.Slice(ProtocolConstants.HeaderSize, header.PayloadLength).ToArray();
                asm.Parities[header.FecGroup] = parity;

                // 第 0 组冗余包的负载里带有帧起始序号，据此确定帧起点。
                // 这解决了"帧结束包比首包先到"导致的半帧误判。
                if (header.FecGroup == 0 && parity.Length >= 4)
                {
                    uint frameStartSeq = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(parity);
                    asm.StartSeq = frameStartSeq;
                    asm.StartKnown = true;
                }

                TryRecoverAll(asm);
                TryEmit(asm, result);
            }
            else if (header.PacketType == PacketType.Video)
            {
                var asm = GetOrCreate(header.FrameId);
                var payload = datagram.Slice(ProtocolConstants.HeaderSize, header.PayloadLength).ToArray();
                asm.Packets[header.Sequence] = payload;
                PacketsReceived++;
                if ((header.Flags & (byte)PacketFlags.FirstOfFrame) != 0)
                {
                    asm.StartSeq = header.Sequence;
                    asm.StartKnown = true;
                }
                else if (asm.StartKnown && header.Sequence < asm.StartSeq)
                {
                    // 异常：收到比已知起点更小的序号，说明之前的判断有误，修正
                    asm.StartSeq = header.Sequence;
                }
                if (header.IsFrameEnd) { asm.HasEnd = true; asm.EndSeq = header.Sequence; }
                if (header.IsKeyFrame) asm.KeyFrame = true;
                asm.PtsUs = header.PtsUs;

                TryRecoverAll(asm);
                TryEmit(asm, result);
            }
            else if (header.PacketType == PacketType.Probe || header.PacketType == PacketType.Nack)
            {
                // 由传输层处理，这里忽略
            }

            CleanupExpired();
        }
        return result;
    }

    private FrameAssembly GetOrCreate(ushort frameId)
    {
        if (_frames.TryGetValue(frameId, out var asm)) return asm;
        asm = new FrameAssembly { FrameId = frameId, CreatedTicks = Environment.TickCount64 };
        _frames[frameId] = asm;
        return asm;
    }

    /// <summary>循环尝试 FEC 恢复，直到没有新进展。</summary>
    private void TryRecoverAll(FrameAssembly asm)
    {
        if (asm.Parities.Count == 0) return;
        bool progressed = true;
        while (progressed)
        {
            progressed = false;
            foreach (var parity in asm.Parities.Values)
            {
                if (FecCodec.TryRecover(parity, seq => asm.Packets.TryGetValue(seq, out var p) ? p : null,
                        out uint seq, out byte[] payload))
                {
                    if (!asm.Packets.ContainsKey(seq))
                    {
                        asm.Packets[seq] = payload;
                        // 若恢复出的恰好是更靠前的包（例如首包丢失被还原），修正起始序号
                        if (seq < asm.StartSeq) asm.StartSeq = seq;
                        asm.FecRecovered++;
                        FecRecoveredCount++;
                        progressed = true;
                    }
                }
            }
        }
    }

    private void TryEmit(FrameAssembly asm, List<ReassembledFrame> output)
    {
        if (!asm.HasEnd) return;
        if (!asm.StartKnown || asm.StartSeq == uint.MaxValue) return;

        // 检查区间内是否连续
        for (uint seq = asm.StartSeq; seq <= asm.EndSeq; seq++)
            if (!asm.Packets.ContainsKey(seq)) return; // 仍有缺失，等待 NACK 或超时

        int totalLen = 0;
        for (uint seq = asm.StartSeq; seq <= asm.EndSeq; seq++) totalLen += asm.Packets[seq].Length;

        var data = new byte[totalLen];
        int offset = 0;
        for (uint seq = asm.StartSeq; seq <= asm.EndSeq; seq++)
        {
            var p = asm.Packets[seq];
            Buffer.BlockCopy(p, 0, data, offset, p.Length);
            offset += p.Length;
        }

        output.Add(new ReassembledFrame
        {
            FrameId = asm.FrameId,
            PtsUs = asm.PtsUs,
            KeyFrame = asm.KeyFrame,
            Data = data,
            FecRecoveredPackets = asm.FecRecovered
        });
        FramesDelivered++;
        _frames.Remove(asm.FrameId);
    }

    private void CleanupExpired()
    {
        if (_frames.Count <= MaxFramesInFlight) return;
        long now = Environment.TickCount64;
        var expired = new List<ushort>();
        foreach (var kv in _frames)
        {
            if (now - kv.Value.CreatedTicks > FrameTimeout.TotalMilliseconds) expired.Add(kv.Key);
        }
        foreach (var id in expired)
        {
            // 统计丢失的包数
            var asm = _frames[id];
            if (asm.HasEnd && asm.StartSeq != uint.MaxValue)
            {
                for (uint s = asm.StartSeq; s <= asm.EndSeq; s++)
                    if (!asm.Packets.ContainsKey(s)) PacketsLost++;
            }
            _frames.Remove(id);
        }
    }

    /// <summary>取出未完成帧中缺失的包序号，用于构造 NACK。</summary>
    public IReadOnlyList<uint> GetMissingSequences(uint maxRecent = 32)
    {
        var missing = new List<uint>();
        lock (_lock)
        {
            foreach (var asm in _frames.Values)
            {
                if (!asm.HasEnd || asm.StartSeq == uint.MaxValue) continue;
                for (uint s = asm.StartSeq; s <= asm.EndSeq; s++)
                {
                    if (!asm.Packets.ContainsKey(s)) missing.Add(s);
                    if (missing.Count >= maxRecent) return missing;
                }
            }
        }
        return missing;
    }

    public void Reset()
    {
        lock (_lock) _frames.Clear();
    }
}