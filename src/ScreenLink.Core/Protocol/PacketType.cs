namespace ScreenLink.Core.Protocol;

/// <summary>媒体包类型。对应方案文档 §3.3。</summary>
public enum PacketType : byte
{
    Video = 0,
    Audio = 1,
    Fec = 2,
    Probe = 3,
    Nack = 4
}

[Flags]
public enum PacketFlags : byte
{
    None = 0,
    /// <summary>本包属于关键帧（I 帧），丢失后无法靠后续帧恢复。</summary>
    KeyFrame = 1 << 0,
    /// <summary>本帧的最后一个包。</summary>
    FrameEnd = 1 << 1,
    /// <summary>FEC 冗余包。</summary>
    Parity = 1 << 2,
    /// <summary>负载已加密（AES-GCM）。</summary>
    Encrypted = 1 << 3,
    /// <summary>本帧的第一个包。接收端据此确定帧起始序号，乱序到达时也不会误判。</summary>
    FirstOfFrame = 1 << 4
}

public static class ProtocolConstants
{
    /// <summary>包魔数，'S'。</summary>
    public const byte Magic = 0x53;

    /// <summary>协议版本。</summary>
    public const byte Version = 1;

    /// <summary>包头固定长度（字节）。</summary>
    public const int HeaderSize = 24;

    /// <summary>单个 UDP 负载上限，避免 IP 分片（MTU 1500 - IP 20 - UDP 8 - 头 24 - 余量）。</summary>
    public const int MaxPayloadSize = 1200;

    /// <summary>FEC 分组大小，每 N 个数据包生成 1 个冗余包。</summary>
    public const int FecGroupSize = 8;

    /// <summary>控制通道默认端口。</summary>
    public const int ControlPort = 47800;

    /// <summary>媒体通道默认端口。</summary>
    public const int MediaPort = 47801;

    /// <summary>发现通道默认端口。</summary>
    public const int DiscoveryPort = 47802;
}