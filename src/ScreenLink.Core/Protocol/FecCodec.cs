using System.Buffers.Binary;

namespace ScreenLink.Core.Protocol;

/// <summary>
/// XOR 前向纠错编解码器。对应方案文档 §3.4。
///
/// 冗余包负载布局（小端序）：
///   [0..4)   帧起始序号 (u32)
///   [4..8)   组内数据包数量 (u32)
///   [8..)    每个数据包的长度表 (u16 × count)
///   其后     XOR 数据，长度为组内最大包长
///
/// 长度表的目的是让接收端能精确还原，否则补零会使码流损坏。
/// </summary>
public static class FecCodec
{
    private const int FixedHeader = 8;

    /// <summary>生成一个冗余包负载。payloads 为该组的全部数据包负载。</summary>
    public static byte[] Encode(uint frameStartSeq, IReadOnlyList<byte[]> payloads)
    {
        if (payloads.Count == 0) throw new ArgumentException("组内至少需要一个包", nameof(payloads));
        if (payloads.Count > ProtocolConstants.FecGroupSize)
            throw new ArgumentException($"组内包数不得超过 {ProtocolConstants.FecGroupSize}", nameof(payloads));

        int count = payloads.Count;
        int maxLen = 0;
        foreach (var p in payloads)
            if (p.Length > maxLen) maxLen = p.Length;

        var buf = new byte[FixedHeader + count * 2 + maxLen];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0), frameStartSeq);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4), (uint)count);

        int lenTableOffset = FixedHeader;
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(lenTableOffset + i * 2), (ushort)payloads[i].Length);
            var p = payloads[i];
            for (int j = 0; j < p.Length; j++)
                buf[FixedHeader + count * 2 + j] ^= p[j];
        }
        return buf;
    }

    /// <summary>
    /// 尝试用冗余包恢复组内唯一缺失的包。
    /// 返回 true 时 recoveredSeq / recoveredPayload 为恢复结果。
    /// </summary>
    public static bool TryRecover(
        ReadOnlySpan<byte> parityPayload,
        Func<uint, byte[]?> lookup,
        out uint recoveredSeq,
        out byte[] recoveredPayload)
    {
        recoveredSeq = 0;
        recoveredPayload = Array.Empty<byte>();

        if (parityPayload.Length < FixedHeader) return false;

        uint startSeq = BinaryPrimitives.ReadUInt32LittleEndian(parityPayload.Slice(0));
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(parityPayload.Slice(4));
        if (count <= 0 || count > ProtocolConstants.FecGroupSize) return false;

        int lenTableOffset = FixedHeader;
        int dataOffset = FixedHeader + count * 2;
        if (parityPayload.Length < dataOffset) return false;

        int xorLen = parityPayload.Length - dataOffset;
        var xor = parityPayload.Slice(dataOffset, xorLen).ToArray();

        int missingIndex = -1;
        for (int i = 0; i < count; i++)
        {
            uint seq = startSeq + (uint)i;
            var pkt = lookup(seq);
            if (pkt is null)
            {
                if (missingIndex >= 0) return false; // 缺 2 个以上，无法恢复
                missingIndex = i;
            }
            else
            {
                for (int j = 0; j < pkt.Length && j < xorLen; j++)
                    xor[j] ^= pkt[j];
            }
        }

        if (missingIndex < 0) return false; // 一个都不缺，不需要恢复

        int realLen = BinaryPrimitives.ReadUInt16LittleEndian(parityPayload.Slice(lenTableOffset + missingIndex * 2));
        if (realLen > xorLen) return false;

        recoveredSeq = startSeq + (uint)missingIndex;
        recoveredPayload = xor.AsSpan(0, realLen).ToArray();
        return true;
    }
}