using System.Diagnostics;
using System.Net;
using ScreenLink.Core.Protocol;
using ScreenLink.Core.Transport;

// 用法：
//   demo loopback [帧数]      本机回环压测（默认 300 帧，1080p 量级负载）
//   demo send <ip> <port> [帧数]
//   demo recv <port> [帧数]

string mode = args.Length > 0 ? args[0] : "loopback";
return mode switch
{
    "loopback" => await LoopbackAsync(args.Length > 1 ? int.Parse(args[1]) : 300),
    "send" => await SendAsync(args[1], int.Parse(args[2]), args.Length > 3 ? int.Parse(args[3]) : 300),
    "recv" => await RecvAsync(int.Parse(args[1]), args.Length > 2 ? int.Parse(args[2]) : 300),
    "capture-test" => await CaptureTestAsync(args.Length > 1 ? int.Parse(args[1]) : 5),
    "stream-send" => await StreamSendAsync(args[1], int.Parse(args[2]), args.Length > 3 ? int.Parse(args[3]) : 30),
    "stream-recv" => await StreamRecvAsync(int.Parse(args[1]), args.Length > 2 ? int.Parse(args[2]) : 30),
    _ => Fail("未知模式，可用：loopback / send / recv / capture-test / stream-send / stream-recv")
};

// ---------------------------------------------------------------------------
// 完整链路：抓屏 → 硬件编码 → 切帧 → 打包 → UDP 发送
// ---------------------------------------------------------------------------
static async Task<int> StreamSendAsync(string ip, int port, int seconds)
{
    var ffmpeg = ScreenLink.Core.Media.FfmpegLocator.FindFfmpeg();
    if (ffmpeg is null) { Console.WriteLine("未找到 ffmpeg"); return 1; }

    var (enc, codec, hw) = ScreenLink.Core.Media.FfmpegLocator.PickBestEncoder(ffmpeg, "hevc");

    using var cap = new ScreenLink.Core.Media.FfmpegCaptureEncoder(ffmpeg, enc, codec, 60, 20, 1920, 1080);
    using var sender = new UdpMediaSender(IPAddress.Parse(ip), port);
    var packetizer = new MediaPacketizer();

    long frames = 0, bytes = 0;
    cap.FrameReady += (data, key) =>
    {
        ulong pts = (ulong)(Stopwatch.GetTimestamp() * 1_000_000L / Stopwatch.Frequency);
        var packets = packetizer.Packetize(data, key, pts);
        foreach (var p in packets) sender.Send(p);
        Interlocked.Increment(ref frames);
        Interlocked.Add(ref bytes, data.Length);
    };
    cap.Error += m => Console.WriteLine($"[ffmpeg] {m}");

    Console.WriteLine($"编码器 {enc} ({codec})  目标 {ip}:{port}  运行 {seconds} 秒");
    cap.Start();
    await Task.Delay(seconds * 1000);
    cap.Stop();

    Console.WriteLine($"发送帧 {frames} / 包 {packetizer.PacketsSent} / 数据 {bytes / 1024.0 / 1024:F2} MB / 线缆 {packetizer.BytesSent / 1024.0 / 1024:F2} MB");
    Console.WriteLine($"开销比 {(double)packetizer.BytesSent / Math.Max(1, bytes):F3}（含包头与 FEC 冗余）");
    return 0;
}

static async Task<int> StreamRecvAsync(int port, int seconds)
{
    var ffmpeg = ScreenLink.Core.Media.FfmpegLocator.FindFfmpeg();
    if (ffmpeg is null) { Console.WriteLine("未找到 ffmpeg"); return 1; }

    using var decoder = new ScreenLink.Core.Media.FfmpegDecoder(ffmpeg, ScreenLink.Core.Capability.VideoCodec.Hevc, 1920, 1080);
    using var receiver = new UdpMediaReceiver(port);
    var reassembler = new FrameReassembler();

    long decoded = 0, written = 0, skipped = 0;
    bool started = false;
    double firstPts = 0, lastPts = 0;

    decoder.FrameDecoded += _ => Interlocked.Increment(ref decoded);
    decoder.Error += m => Console.WriteLine($"[decode] {m}");

    receiver.DatagramReceived += (data, ep) =>
    {
        foreach (var f in reassembler.Push(data))
        {
            if (!started)
            {
                if (!f.KeyFrame) { skipped++; continue; }  // 必须从关键帧起解
                started = true;
                firstPts = f.PtsUs;
            }
            decoder.Write(f.Data, f.KeyFrame);
            Interlocked.Increment(ref written);
            lastPts = f.PtsUs;
        }
    };

    Console.WriteLine($"监听 {port}，解码为 1920x1080 BGRA，运行 {seconds} 秒");
    decoder.Start();
    receiver.Start();
    await Task.Delay(seconds * 1000);

    Console.WriteLine();
    Console.WriteLine("──────── 结果 ────────");
    Console.WriteLine($"收到完整帧 : {written}（起解前跳过 {skipped} 帧直到关键帧）");
    Console.WriteLine($"解码出帧数 : {decoded}");
    Console.WriteLine($"丢包统计   : {reassembler.PacketsLost} 包");
    Console.WriteLine($"FEC 恢复   : {reassembler.FecRecoveredCount} 包");
    Console.WriteLine($"接收字节   : {reassembler.BytesReceived / 1024.0 / 1024:F2} MB");
    if (lastPts > firstPts)
        Console.WriteLine($"媒体时间跨度: {(lastPts - firstPts) / 1_000_000.0:F2} 秒，有效帧率 {(written - 1) / ((lastPts - firstPts) / 1_000_000.0):F1} fps");
    return 0;
}

static async Task<int> CaptureTestAsync(int seconds)
{
    var ffmpeg = ScreenLink.Core.Media.FfmpegLocator.FindFfmpeg();
    if (ffmpeg is null) { Console.WriteLine("未找到 ffmpeg"); return 1; }

    var (enc, codec, hw) = ScreenLink.Core.Media.FfmpegLocator.PickBestEncoder(ffmpeg, "hevc");
    Console.WriteLine($"ffmpeg  : {ffmpeg}");
    Console.WriteLine($"编码器  : {enc}  协议类型={codec}  硬件={hw}");
    Console.WriteLine($"抓屏 {seconds} 秒 → 1920x1080 @60fps，20Mbps\n");

    using var cap = new ScreenLink.Core.Media.FfmpegCaptureEncoder(ffmpeg, enc, codec, 60, 20, 1920, 1080);
    long frames = 0, keyFrames = 0, bytes = 0;
    long minSize = long.MaxValue, maxSize = 0;

    cap.FrameReady += (data, key) =>
    {
        Interlocked.Increment(ref frames);
        if (key) Interlocked.Increment(ref keyFrames);
        Interlocked.Add(ref bytes, data.Length);
        if (data.Length < minSize) minSize = data.Length;
        if (data.Length > maxSize) maxSize = data.Length;
    };
    cap.Error += msg => Console.WriteLine($"[ffmpeg] {msg}");

    var sw = Stopwatch.StartNew();
    cap.Start();
    await Task.Delay(seconds * 1000);
    cap.Stop();
    sw.Stop();

    Console.WriteLine();
    Console.WriteLine("──────── 结果 ────────");
    Console.WriteLine($"运行时长   : {sw.ElapsedMilliseconds} ms");
    Console.WriteLine($"切出帧数   : {frames}");
    Console.WriteLine($"实测帧率   : {frames / sw.Elapsed.TotalSeconds:F1} fps");
    Console.WriteLine($"关键帧数   : {keyFrames}");
    Console.WriteLine($"总字节     : {bytes / 1024.0 / 1024:F2} MB");
    Console.WriteLine($"平均帧大小 : {(frames > 0 ? bytes / (double)frames / 1024 : 0):F1} KB");
    Console.WriteLine($"帧大小范围 : {(frames > 0 ? minSize / 1024 : 0)} KB ~ {maxSize / 1024} KB");
    Console.WriteLine($"实测码率   : {bytes * 8 / 1_000_000.0 / Math.Max(0.001, sw.Elapsed.TotalSeconds):F1} Mbps");
    return frames > 0 ? 0 : 1;
}

static int Fail(string msg)
{
    Console.WriteLine(msg);
    return 1;
}

static async Task<int> LoopbackAsync(int frameCount)
{
    const int port = 47901;
    var receiver = new UdpMediaReceiver(port);
    var reassembler = new FrameReassembler();
    var received = new List<ReassembledFrame>();
    var recvLock = new object();
    long recvBytes = 0;

    receiver.DatagramReceived += (data, ep) =>
    {
        Interlocked.Add(ref recvBytes, data.Length);
        var frames = reassembler.Push(data);
        if (frames.Count > 0) lock (recvLock) received.AddRange(frames);
    };
    receiver.Start();

    var sender = new UdpMediaSender(IPAddress.Loopback, port);
    var packetizer = new MediaPacketizer();

    // 构造 1080p 量级负载：每帧 120KB（典型 1080p60 HEVC 30Mbps 时单帧约 62KB，这里取 2 倍压测）
    const int frameSize = 120_000;
    var rng = new Random(2026);
    var payload = new byte[frameSize];
    rng.NextBytes(payload);

    Console.WriteLine($"回环压测：{frameCount} 帧 × {frameSize / 1024}KB = {frameCount * (long)frameSize / 1024 / 1024}MB");
    Console.WriteLine($"监听端口 {port}，发送速率约 60fps（模拟真实节奏）");

    var sw = Stopwatch.StartNew();
    long sentDatagrams = 0, sentBytes = 0;

    for (int i = 0; i < frameCount; i++)
    {
        ulong pts = (ulong)(sw.Elapsed.TotalMilliseconds * 1000);
        var packets = packetizer.Packetize(payload, keyFrame: i % 30 == 0, ptsUs: pts);
        foreach (var p in packets)
        {
            sender.Send(p);
            sentDatagrams++;
            sentBytes += p.Length;
        }
        if (i % 2 == 0) await Task.Delay(16); // 模拟 ~60fps 节奏
    }

    // 等待收完
    var deadline = Stopwatch.StartNew();
    while (deadline.ElapsedMilliseconds < 3000)
    {
        int got;
        lock (recvLock) got = received.Count;
        if (got >= frameCount) break;
        await Task.Delay(50);
    }

    sw.Stop();
    int receivedCount;
    lock (recvLock) receivedCount = received.Count;

    bool allIntact = true;
    lock (recvLock)
    {
        foreach (var f in received)
        {
            // 校验每帧都等于原始数据
            if (f.Data.Length != frameSize || !f.Data.AsSpan().SequenceEqual(payload)) { allIntact = false; break; }
        }
    }

    Console.WriteLine();
    Console.WriteLine("──────── 结果 ────────");
    Console.WriteLine($"发送帧数      : {packetizer.FramesSent}");
    Console.WriteLine($"接收帧数      : {receivedCount}");
    Console.WriteLine($"发送包数      : {sentDatagrams}");
    Console.WriteLine($"接收包数      : {reassembler.PacketsReceived}");
    Console.WriteLine($"发送字节      : {sentBytes / 1024.0 / 1024:F2} MB");
    Console.WriteLine($"接收字节      : {recvBytes / 1024.0 / 1024:F2} MB");
    Console.WriteLine($"FEC 恢复包数  : {reassembler.FecRecoveredCount}");
    Console.WriteLine($"丢包统计      : {reassembler.PacketsLost}");
    Console.WriteLine($"帧完整率      : {(double)receivedCount / Math.Max(1, packetizer.FramesSent):P1}");
    Console.WriteLine($"数据校验      : {(allIntact ? "全部逐字节一致 ✓" : "存在损坏 ✗")}");
    Console.WriteLine($"总耗时        : {sw.ElapsedMilliseconds} ms");
    Console.WriteLine($"有效吞吐      : {recvBytes * 8 / 1_000_000.0 / Math.Max(0.001, sw.Elapsed.TotalSeconds):F1} Mbps");

    receiver.Dispose();
    sender.Dispose();

    return receivedCount == frameCount && allIntact ? 0 : 1;
}

static async Task<int> SendAsync(string ip, int port, int frameCount)
{
    var sender = new UdpMediaSender(IPAddress.Parse(ip), port);
    var packetizer = new MediaPacketizer();
    var payload = new byte[120_000];
    new Random(1).NextBytes(payload);

    Console.WriteLine($"向 {ip}:{port} 发送 {frameCount} 帧");
    var sw = Stopwatch.StartNew();
    for (int i = 0; i < frameCount; i++)
    {
        var packets = packetizer.Packetize(payload, i % 30 == 0, (ulong)(sw.Elapsed.TotalMilliseconds * 1000));
        foreach (var p in packets) sender.Send(p);
        if (i % 2 == 0) await Task.Delay(16);
    }
    Console.WriteLine($"完成：{packetizer.FramesSent} 帧 / {packetizer.PacketsSent} 包 / {packetizer.BytesSent / 1024.0 / 1024:F2} MB");
    sender.Dispose();
    return 0;
}

static async Task<int> RecvAsync(int port, int frameCount)
{
    var receiver = new UdpMediaReceiver(port);
    var reassembler = new FrameReassembler();
    var done = new TaskCompletionSource();
    int count = 0;

    receiver.DatagramReceived += (data, ep) =>
    {
        foreach (var f in reassembler.Push(data))
        {
            int n = Interlocked.Increment(ref count);
            if (n % 30 == 0) Console.WriteLine($"已收 {n} 帧，FEC 恢复 {reassembler.FecRecoveredCount} 包");
            if (n >= frameCount) done.TrySetResult();
        }
    };
    receiver.Start();
    Console.WriteLine($"监听 {port}，等待 {frameCount} 帧...");

    await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(60)));
    Console.WriteLine($"最终收到 {count} 帧 / 丢失 {reassembler.PacketsLost} 包 / FEC 恢复 {reassembler.FecRecoveredCount} 包");
    receiver.Dispose();
    return count >= frameCount ? 0 : 1;
}