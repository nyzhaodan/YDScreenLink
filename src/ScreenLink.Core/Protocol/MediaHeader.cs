using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace ScreenLink.Core.Protocol;

/// <summary>
/// 媒体包定长头，24 字节，小端序。对应方案文档 §3.3。
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct MediaHeader
{
    public byte Magic;
    public byte Type;
    public byte Flags;
    public byte Stream;
    public uint Sequence;
    public ulong PtsUs;
    public ushort FrameId;
    public ushort PayloadLength;
    public uint FecGroup;

    public const int Size = 24;

    public PacketType PacketType => (PacketType)Type;
    public PacketFlags PacketFlags => (PacketFlags)Flags;
    public bool IsKeyFrame => (Flags & (byte)PacketFlags.KeyFrame) != 0;
    public bool IsFrameEnd => (Flags & (byte)PacketFlags.FrameEnd) != 0;
    public bool IsParity => (Flags & (byte)PacketFlags.Parity) != 0;

    public void WriteTo(Span<byte> dst)
    {
        if (dst.Length < Size) throw new ArgumentException("目标缓冲区不足 24 字节", nameof(dst));
        dst[0] = Magic;
        dst[1] = Type;
        dst[2] = Flags;
        dst[3] = Stream;
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(4), Sequence);
        BinaryPrimitives.WriteUInt64LittleEndian(dst.Slice(8), PtsUs);
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(16), FrameId);
        BinaryPrimitives.WriteUInt16LittleEndian(dst.Slice(18), PayloadLength);
        BinaryPrimitives.WriteUInt32LittleEndian(dst.Slice(20), FecGroup);
    }

    public static bool TryParse(ReadOnlySpan<byte> src, out MediaHeader header)
    {
        header = default;
        if (src.Length < Size) return false;
        if (src[0] != ProtocolConstants.Magic) return false;

        header = new MediaHeader
        {
            Magic = src[0],
            Type = src[1],
            Flags = src[2],
            Stream = src[3],
            Sequence = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(4)),
            PtsUs = BinaryPrimitives.ReadUInt64LittleEndian(src.Slice(8)),
            FrameId = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(16)),
            PayloadLength = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(18)),
            FecGroup = BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(20))
        };
        return src.Length >= Size + header.PayloadLength;
    }

    public override string ToString() =>
        $"seq={Sequence} type={(PacketType)Type} flags={(PacketFlags)Flags} frame={FrameId} len={PayloadLength} group={FecGroup}";
}