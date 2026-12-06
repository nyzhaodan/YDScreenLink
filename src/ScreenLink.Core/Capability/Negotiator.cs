namespace ScreenLink.Core.Capability;

/// <summary>
/// 确定性能力协商算法。对应方案 §5.2。
///
/// 约束：不依赖随机数、本地时间、浮点累积误差。
/// 相同输入（发送端能力、接收端能力、初始带宽）必须永远得到相同输出，
/// 因为两端各自独立算出配置，必须一致才能正确初始化解码器。
/// </summary>
public static class Negotiator
{
    private const double MinBitrateMbps = 2.0;

    public static StreamConfig Negotiate(DeviceCapability sender, DeviceCapability receiver, double initialBandwidthMbps)
    {
        var (encoder, decoder) = SelectCodec(sender, receiver);

        int maxW = Math.Min(Math.Min(sender.DisplayWidth, receiver.RenderMaxWidth), encoder.MaxWidth);
        int maxH = Math.Min(Math.Min(sender.DisplayHeight, receiver.RenderMaxHeight), encoder.MaxHeight);
        maxW = Math.Min(maxW, decoder.MaxWidth);
        maxH = Math.Min(maxH, decoder.MaxHeight);

        // 对齐到偶数，硬件编码器要求
        maxW &= ~1;
        maxH &= ~1;
        if (maxW < 320) maxW = 320;
        if (maxH < 180) maxH = 180;

        int fps = Math.Min(Math.Min(sender.DisplayRefresh, receiver.RenderRefresh), 60);
        fps = Math.Min(fps, Math.Min(encoder.MaxFps, decoder.MaxFps));
        if (fps < 1) fps = 30;

        double bitrate = ComputeInitialBitrate(encoder.Codec, maxW, maxH, fps);
        bitrate = Math.Min(bitrate, sender.MaxBitrateMbps);
        bitrate = Math.Min(bitrate, Math.Max(initialBandwidthMbps * 0.7, MinBitrateMbps));
        bitrate = Math.Max(bitrate, MinBitrateMbps);

        return new StreamConfig
        {
            Codec = encoder.Codec,
            EncoderImpl = encoder.Impl,
            DecoderImpl = decoder.Impl,
            Width = maxW,
            Height = maxH,
            Fps = fps,
            InitialBitrateMbps = Math.Round(bitrate, 1)
        };
    }

    private static (EncoderEntry, DecoderEntry) SelectCodec(DeviceCapability sender, DeviceCapability receiver)
    {
        EncoderEntry? bestEnc = null;
        DecoderEntry? bestDec = null;
        int bestScore = int.MinValue;
        ulong bestTie = ulong.MaxValue;

        foreach (var enc in sender.Encoders)
        {
            foreach (var dec in receiver.Decoders)
            {
                if (enc.Codec != dec.Codec) continue;

                int score = CodecScore(enc.Codec);
                score += enc.Hardware ? 30 : -60;
                score += dec.Hardware ? 40 : -60;

                // 低端安卓设备对 HEVC 主流的兼容性有风险，轻微惩罚
                if (dec.Codec == VideoCodec.Hevc && receiver.Os == "android" && !dec.Hardware) score -= 20;

                // 确定性 tie-break：分数高者优先，其次 codec 枚举值小者，再次实现名字典序小者
                ulong tie = ((ulong)(int)enc.Codec << 32) | (uint)ImplKey(enc.Impl, dec.Impl);

                if (score > bestScore || (score == bestScore && tie < bestTie))
                {
                    bestScore = score;
                    bestTie = tie;
                    bestEnc = enc;
                    bestDec = dec;
                }
            }
        }

        if (bestEnc is null || bestDec is null)
        {
            // 没有任何交集，退回 H.264 软件编解码（理论上不会发生）
            return (new EncoderEntry
            {
                Codec = VideoCodec.H264, Impl = "x264", Hardware = false,
                MaxWidth = 1920, MaxHeight = 1080, MaxFps = 30
            }, new DecoderEntry
            {
                Codec = VideoCodec.H264, Impl = "software", Hardware = false,
                MaxWidth = 1920, MaxHeight = 1080, MaxFps = 30
            });
        }

        return (bestEnc, bestDec);
    }

    private static int CodecScore(VideoCodec codec) => codec switch
    {
        VideoCodec.Hevc => 130,   // 默认首选：压缩率与兼容性最平衡
        VideoCodec.Av1 => 120,
        VideoCodec.H264 => 100,
        VideoCodec.Vp9 => 55,
        _ => 50
    };

    private static int ImplKey(string encImpl, string decImpl)
    {
        // 用稳定哈希拼装，保证跨进程一致
        unchecked
        {
            int h = 17;
            foreach (char c in encImpl) h = h * 31 + c;
            h = h * 31 + '|';
            foreach (char c in decImpl) h = h * 31 + c;
            return h & 0x7FFFFFFF;
        }
    }

    private static double ComputeInitialBitrate(VideoCodec codec, int w, int h, int fps)
    {
        double bpp = codec switch
        {
            VideoCodec.Av1 => 0.055,
            VideoCodec.Hevc => 0.070,
            VideoCodec.Vp9 => 0.075,
            _ => 0.100
        };
        return w * (double)h * fps * bpp / 1_000_000.0;
    }
}