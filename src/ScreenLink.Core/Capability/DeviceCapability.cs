namespace ScreenLink.Core.Capability;

public enum VideoCodec
{
    H264 = 0,
    Hevc = 1,
    Av1 = 2,
    Vp9 = 3
}

public sealed class EncoderEntry
{
    public VideoCodec Codec { get; set; }
    /// <summary>实现名：qsv / nvenc / amf / mf / vaapi / videotoolbox / mediacodec / x264 / x265</summary>
    public string Impl { get; set; } = "";
    public bool Hardware { get; set; }
    public int MaxWidth { get; set; } = 1920;
    public int MaxHeight { get; set; } = 1080;
    public int MaxFps { get; set; } = 60;
}

public sealed class DecoderEntry
{
    public VideoCodec Codec { get; set; }
    public string Impl { get; set; } = "";
    public bool Hardware { get; set; }
    public int MaxWidth { get; set; } = 1920;
    public int MaxHeight { get; set; } = 1080;
    public int MaxFps { get; set; } = 60;
}

/// <summary>设备能力描述，握手时双方交换。对应方案 §5.1。</summary>
public sealed class DeviceCapability
{
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    /// <summary>windows / linux / android</summary>
    public string Os { get; set; } = "windows";
    public string Cpu { get; set; } = "";
    public string GpuVendor { get; set; } = "";
    public string GpuModel { get; set; } = "";

    public int DisplayWidth { get; set; } = 1920;
    public int DisplayHeight { get; set; } = 1080;
    public int DisplayRefresh { get; set; } = 60;
    /// <summary>系统 DPI 缩放，200% 时为 2.0。</summary>
    public double DpiScale { get; set; } = 1.0;

    public List<EncoderEntry> Encoders { get; set; } = new();
    public List<DecoderEntry> Decoders { get; set; } = new();

    public int RenderMaxWidth { get; set; } = 1920;
    public int RenderMaxHeight { get; set; } = 1080;
    public int RenderRefresh { get; set; } = 60;

    public int MaxBitrateMbps { get; set; } = 100;
    public List<string> InputInject { get; set; } = new();
    public List<string> InputSources { get; set; } = new();
    public bool AudioEncode { get; set; }
    public bool AudioDecode { get; set; }
}

/// <summary>协商结果。双方独立执行同一算法，必须得到完全一致的结果。</summary>
public sealed record StreamConfig
{
    public VideoCodec Codec { get; init; }
    public string EncoderImpl { get; init; } = "";
    public string DecoderImpl { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public int Fps { get; init; }
    public double InitialBitrateMbps { get; init; }

    public override string ToString() =>
        $"{Codec}/{EncoderImpl}->{DecoderImpl} {Width}x{Height}@{Fps} {InitialBitrateMbps:F1}Mbps";
}