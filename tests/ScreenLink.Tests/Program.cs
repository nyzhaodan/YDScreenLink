using ScreenLink.Core.Capability;
using ScreenLink.Core.Protocol;
using ScreenLink.Core.Signaling;
using ScreenLink.Core.Transport;

int passed = 0, failed = 0;

void Check(bool condition, string name)
{
    if (condition) { passed++; Console.WriteLine($"  [PASS] {name}"); }
    else { failed++; Console.WriteLine($"  [FAIL] {name}"); }
}

// ---------------------------------------------------------------------------
Console.WriteLine("== 1. 包头编解码 ==");
{
    var header = new MediaHeader
    {
        Magic = ProtocolConstants.Magic,
        Type = (byte)PacketType.Video,
        Flags = (byte)(PacketFlags.KeyFrame | PacketFlags.FrameEnd),
        Stream = 0,
        Sequence = 123456,
        PtsUs = 9_876_543_210,
        FrameId = 4321,
        PayloadLength = 1000,
        FecGroup = 7
    };
    var buf = new byte[ProtocolConstants.HeaderSize + 1000];
    header.WriteTo(buf);

    Check(ProtocolConstants.HeaderSize == 24, "包头固定 24 字节");
    Check(MediaHeader.TryParse(buf, out var parsed), "解析成功");
    Check(parsed.Sequence == 123456, "序号一致");
    Check(parsed.PtsUs == 9_876_543_210, "时间戳一致");
    Check(parsed.FrameId == 4321, "帧号一致");
    Check(parsed.IsKeyFrame, "关键帧标志");
    Check(parsed.IsFrameEnd, "帧结束标志");
    Check(parsed.FecGroup == 7, "FEC 组号一致");
}

// ---------------------------------------------------------------------------
Console.WriteLine("== 2. FEC 单包恢复 ==");
{
    var payloads = new List<byte[]>();
    var rnd = new Random(42);
    for (int i = 0; i < 5; i++)
    {
        var p = new byte[100 + i * 37];
        rnd.NextBytes(p);
        payloads.Add(p);
    }

    var parity = FecCodec.Encode(1000, payloads);

    var received = new Dictionary<uint, byte[]>();
    for (int i = 0; i < payloads.Count; i++)
        if (i != 2) received[1000u + (uint)i] = payloads[i];

    bool ok = FecCodec.TryRecover(parity, seq => received.TryGetValue(seq, out var v) ? v : null,
        out uint recoveredSeq, out byte[] recovered);

    Check(ok, "成功恢复缺失包");
    Check(recoveredSeq == 1002, "恢复的序号正确");
    Check(recovered.Length == payloads[2].Length, "恢复的负载长度精确一致");
    Check(recovered.AsSpan().SequenceEqual(payloads[2]), "恢复的负载内容逐字节一致");

    received.Remove(1000);
    bool ok2 = FecCodec.TryRecover(parity, seq => received.TryGetValue(seq, out var v) ? v : null,
        out _, out _);
    Check(!ok2, "缺两个包时正确拒绝恢复");
}

// ---------------------------------------------------------------------------
Console.WriteLine("== 3. 打包 -> 重组（无丢包） ==");
{
    var packetizer = new MediaPacketizer();
    var frame = new byte[5000];
    new Random(7).NextBytes(frame);

    var packets = packetizer.Packetize(frame, keyFrame: true, ptsUs: 100);

    int videoCount = 0, fecCount = 0;
    foreach (var p in packets)
    {
        MediaHeader.TryParse(p, out var h);
        if (h.PacketType == PacketType.Video) videoCount++;
        else if (h.PacketType == PacketType.Fec) fecCount++;
    }

    Check(videoCount == 5, $"5000 字节切成 5 个数据包（实际 {videoCount}）");
    Check(fecCount == 1, "生成 1 个 FEC 冗余包");

    var reassembler = new FrameReassembler();
    ReassembledFrame? delivered = null;
    foreach (var p in packets)
    {
        var frames = reassembler.Push(p);
        if (frames.Count > 0) delivered = frames[0];
    }

    Check(delivered is not null, "帧被成功重组");
    Check(delivered!.Data.AsSpan().SequenceEqual(frame), "重组数据与原帧逐字节一致");
    Check(delivered.KeyFrame, "关键帧标志正确传递");
}

// ---------------------------------------------------------------------------
Console.WriteLine("== 4. 打包 -> 重组（丢 1 包，靠 FEC 恢复） ==");
{
    var packetizer = new MediaPacketizer();
    var frame = new byte[3800];
    new Random(9).NextBytes(frame);
    var packets = packetizer.Packetize(frame, keyFrame: false, ptsUs: 200);

    var filtered = new List<byte[]>();
    int videoIndex = 0;
    foreach (var p in packets)
    {
        MediaHeader.TryParse(p, out var h);
        if (h.PacketType == PacketType.Video)
        {
            if (videoIndex == 2) { videoIndex++; continue; }
            videoIndex++;
        }
        filtered.Add(p);
    }

    var reassembler = new FrameReassembler();
    ReassembledFrame? delivered = null;
    foreach (var p in filtered)
    {
        var frames = reassembler.Push(p);
        if (frames.Count > 0) delivered = frames[0];
    }

    Check(delivered is not null, "丢包后仍能重组出完整帧");
    Check(delivered!.Data.AsSpan().SequenceEqual(frame), "恢复后的帧数据完全正确");
    Check(reassembler.FecRecoveredCount == 1, "统计到 1 次 FEC 恢复");
}

// ---------------------------------------------------------------------------
Console.WriteLine("== 5. 乱序重组 ==");
{
    var packetizer = new MediaPacketizer();
    var frame = new byte[3000];
    new Random(11).NextBytes(frame);
    var packets = packetizer.Packetize(frame, keyFrame: true, ptsUs: 300);

    var reversed = Enumerable.Reverse(packets).ToList();

    var reassembler = new FrameReassembler();
    ReassembledFrame? delivered = null;
    foreach (var p in reversed)
    {
        var frames = reassembler.Push(p);
        if (frames.Count > 0) delivered = frames[0];
    }

    Check(delivered is not null, "完全逆序到达仍能重组");
    Check(delivered!.Data.AsSpan().SequenceEqual(frame), "逆序重组数据正确");
}

// ---------------------------------------------------------------------------
Console.WriteLine("== 6. 协商算法确定性（1000 次随机组合） ==");
{
    var codecs = new[] { VideoCodec.H264, VideoCodec.Hevc, VideoCodec.Av1, VideoCodec.Vp9 };
    var impls = new[] { "qsv", "nvenc", "amf", "mf", "vaapi", "mediacodec" };
    var oses = new[] { "windows", "linux", "android" };
    var rand = new Random(2026);
    int mismatches = 0, invalid = 0, noCommon = 0;
    var codecHits = new Dictionary<VideoCodec, int>();

    for (int iter = 0; iter < 1000; iter++)
    {
        DeviceCapability MakeCap(string os)
        {
            var cap = new DeviceCapability
            {
                Os = os,
                DisplayWidth = rand.Next(2) == 0 ? 1920 : 2880,
                DisplayHeight = rand.Next(2) == 0 ? 1080 : 1800,
                DisplayRefresh = rand.Next(2) == 0 ? 60 : 120,
                RenderMaxWidth = rand.Next(2) == 0 ? 1920 : 3840,
                RenderMaxHeight = rand.Next(2) == 0 ? 1080 : 2160,
                RenderRefresh = rand.Next(2) == 0 ? 60 : 120,
                MaxBitrateMbps = 50 + rand.Next(150)
            };
            int encCount = 1 + rand.Next(3);
            for (int i = 0; i < encCount; i++)
                cap.Encoders.Add(new EncoderEntry
                {
                    Codec = codecs[rand.Next(codecs.Length)],
                    Impl = impls[rand.Next(impls.Length)],
                    Hardware = rand.Next(4) != 0,
                    MaxWidth = 4096, MaxHeight = 2304, MaxFps = 120
                });
            int decCount = 1 + rand.Next(3);
            for (int i = 0; i < decCount; i++)
                cap.Decoders.Add(new DecoderEntry
                {
                    Codec = codecs[rand.Next(codecs.Length)],
                    Impl = impls[rand.Next(impls.Length)],
                    Hardware = rand.Next(3) != 0,
                    MaxWidth = 4096, MaxHeight = 2304, MaxFps = 120
                });
            return cap;
        }

        var sender = MakeCap(oses[rand.Next(oses.Length)]);
        var receiver = MakeCap(oses[rand.Next(oses.Length)]);

        var c1 = Negotiator.Negotiate(sender, receiver, 100);
        var c2 = Negotiator.Negotiate(sender, receiver, 100);

        if (c1 != c2) mismatches++;

        bool hasCommon = sender.Encoders.Any(e => receiver.Decoders.Any(d => d.Codec == e.Codec));
        if (!hasCommon) noCommon++;
        else codecHits[c1.Codec] = codecHits.GetValueOrDefault(c1.Codec) + 1;

        if (c1.Width <= 0 || c1.Height <= 0 || c1.Fps <= 0 || c1.InitialBitrateMbps <= 0) invalid++;
        if (c1.Width % 2 != 0 || c1.Height % 2 != 0) invalid++;
    }

    Check(mismatches == 0, $"1000 次协商结果完全一致（不一致 {mismatches} 次）");
    Check(invalid == 0, $"输出配置全部合法（非法 {invalid} 次）");
    Console.WriteLine($"  无公共格式 {noCommon} 次（走 H.264 兜底）；编码分布 "
        + string.Join(", ", codecHits.Select(kv => $"{kv.Key}={kv.Value}")));
}

// ---------------------------------------------------------------------------
Console.WriteLine("== 7. 码率控制器 ==");
{
    var rc = new RateController(50, 2, 200);
    Check(Math.Abs(rc.TargetMbps - 50) < 0.01, "初始码率正确");

    double before = rc.TargetMbps;
    rc.Update(new NetworkReport { LossRate = 0.05, RttMs = 10 });
    Check(rc.TargetMbps < before, "丢包 5% 时码率下降");
    Check(Math.Abs(rc.TargetMbps - 42.5) < 0.01, "下降系数 0.85 正确");

    var rc2 = new RateController(20, 2, 200) { ClimbStreakRequired = 3 };
    for (int i = 0; i < 3; i++) rc2.Update(new NetworkReport { LossRate = 0.001, RttTrendMs = 0 });
    Check(rc2.TargetMbps > 20, "连续好周期后码率上升");
    Check(Math.Abs(rc2.TargetMbps - 21) < 0.01, "上升系数 1.05 正确");

    var rc3 = new RateController(190, 2, 200);
    for (int i = 0; i < 100; i++) rc3.Update(new NetworkReport { LossRate = 0, RttTrendMs = 0 });
    Check(rc3.TargetMbps <= 200.0 + 1e-9, "码率不超过上限");

    var rc4 = new RateController(10, 2, 200);
    for (int i = 0; i < 100; i++) rc4.Update(new NetworkReport { LossRate = 0.5 });
    Check(rc4.TargetMbps >= 2.0 - 1e-9, "码率不低于下限");
}

// ---------------------------------------------------------------------------
Console.WriteLine("== 8. 控制通道消息编解码 ==");
{
    var msg = new SignalMessage
    {
        Type = SignalType.Hello,
        DeviceId = "abc123",
        DeviceName = "ThinkBook-Plus",
        Os = "windows",
        Cap = new DeviceCapability
        {
            DeviceName = "ThinkBook",
            DisplayWidth = 2880,
            DisplayHeight = 1800,
            Encoders = { new EncoderEntry { Codec = VideoCodec.Hevc, Impl = "qsv", Hardware = true } },
            Decoders = { new DecoderEntry { Codec = VideoCodec.Hevc, Impl = "d3d11va", Hardware = true } }
        }
    };

    var ms = new MemoryStream();
    var ch = new SignalChannel(ms);
    await ch.SendAsync(msg);
    ms.Position = 0;
    var read = await ch.ReceiveAsync();

    Check(read is not null, "消息往返成功");
    Check(read!.Type == SignalType.Hello, "类型一致");
    Check(read.DeviceName == "ThinkBook-Plus", "设备名一致");
    Check(read.Cap!.Encoders.Count == 1 && read.Cap.Encoders[0].Codec == VideoCodec.Hevc, "嵌套能力数据一致");
    Check(read.Cap.DisplayWidth == 2880, "分辨率字段一致");
}

// ---------------------------------------------------------------------------
Console.WriteLine("== 9. 协商：HEVC 优先、软编回避 ==");
{
    var sender = new DeviceCapability
    {
        Os = "windows", DisplayWidth = 1920, DisplayHeight = 1080, DisplayRefresh = 60,
        MaxBitrateMbps = 100,
        Encoders =
        {
            new EncoderEntry { Codec = VideoCodec.H264, Impl = "qsv", Hardware = true, MaxWidth = 4096, MaxHeight = 2304, MaxFps = 60 },
            new EncoderEntry { Codec = VideoCodec.Hevc, Impl = "qsv", Hardware = true, MaxWidth = 4096, MaxHeight = 2304, MaxFps = 60 }
        }
    };
    var receiver = new DeviceCapability
    {
        Os = "android", RenderMaxWidth = 1920, RenderMaxHeight = 1080, RenderRefresh = 60,
        Decoders =
        {
            new DecoderEntry { Codec = VideoCodec.H264, Impl = "mediacodec", Hardware = true, MaxWidth = 3840, MaxHeight = 2160, MaxFps = 60 },
            new DecoderEntry { Codec = VideoCodec.Hevc, Impl = "mediacodec", Hardware = true, MaxWidth = 3840, MaxHeight = 2160, MaxFps = 60 }
        }
    };

    var cfg = Negotiator.Negotiate(sender, receiver, 100);
    Check(cfg.Codec == VideoCodec.Hevc, "两端都支持时优先选 HEVC");
    Check(cfg.Width == 1920 && cfg.Height == 1080, "分辨率取双方上限的较小值");
    Check(cfg.Fps == 60, "帧率取较小值");
    Check(cfg.InitialBitrateMbps < 20, $"1080p60 HEVC 初始码率合理（{cfg.InitialBitrateMbps}Mbps）");
}

// ---------------------------------------------------------------------------
Console.WriteLine();
Console.WriteLine($"===== 结果：{passed} 通过 / {failed} 失败 =====");
return failed == 0 ? 0 : 1;