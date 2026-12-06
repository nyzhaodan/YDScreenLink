using System.Diagnostics;
using ScreenLink.Core.Capability;

namespace ScreenLink.Core.Media;

/// <summary>
/// 屏幕捕获 + 硬件编码。以 ffmpeg 子进程实现，输出 Annex-B 裸码流。
///
/// 设计取舍（见方案 §16.4）：
///   先用子进程，零依赖、立刻可用；代价是多一次进程间拷贝（约 2-4ms）。
///   后续用 ScreenCapture.NET + Vortice 换成原生实现时，只需替换本类，上层接口不变。
/// </summary>
public sealed class FfmpegCaptureEncoder : IDisposable
{
    private readonly string _ffmpeg;
    private readonly string _encoder;
    private readonly int _fps;
    private readonly double _bitrateMbps;
    private readonly int _width;
    private readonly int _height;
    private readonly int _displayIndex;
    private readonly AnnexBFrameParser _parser;

    private Process? _proc;
    private CancellationTokenSource? _cts;
    private Task? _readTask;
    private bool _disposed;
    private bool _usingDda;

    /// <summary>每切出一帧触发：参数为 Annex-B 数据和是否关键帧。</summary>
    public event Action<byte[], bool>? FrameReady;
    /// <summary>捕获进程异常退出时触发。</summary>
    public event Action<string>? Error;

    public VideoCodec Codec { get; }
    public string EncoderName => _encoder;
    public int Width => _width;
    public int Height => _height;
    public int Fps => _fps;

    /// <summary>宽度传 -2 表示让 ffmpeg 按源画面比例自动算，保证不变形。</summary>
    private string ScaleW => _width > 0 ? _width.ToString() : "-2";
    public double BitrateMbps => _bitrateMbps;
    public long FramesCaptured => _parser.FramesEmitted;
    public bool IsRunning => _proc is { HasExited: false };

    public FfmpegCaptureEncoder(
        string ffmpegPath, string encoderName, VideoCodec codec,
        int fps, double bitrateMbps, int width, int height, int displayIndex = 0)
    {
        _ffmpeg = ffmpegPath;
        _encoder = encoderName;
        Codec = codec;
        _fps = fps;
        _bitrateMbps = bitrateMbps;
        _width = width;
        _height = height;
        _displayIndex = displayIndex;
        _parser = new AnnexBFrameParser(codec);
    }

    public void Start()
    {
        if (_proc is not null) return;

        // 优先用 ddagrab（走显卡抓屏，实测 26fps；老的 gdigrab 只有 19fps）
        _usingDda = _encoder.Contains("_qsv", StringComparison.OrdinalIgnoreCase);
        Launch(_usingDda);

        // 万一显卡那条路跑不起来，3 秒内没有帧就自动退回 gdigrab
        _ = Task.Run(WatchdogAsync);
    }

    private async Task WatchdogAsync()
    {
        if (!_usingDda) return;
        await Task.Delay(3000).ConfigureAwait(false);
        if (_disposed || _parser.FramesEmitted > 0 || _usingDda == false) return;

        try { KillOnly(); } catch { }
        _usingDda = false;
        Error?.Invoke("显卡抓屏没出画面，已自动切回兼容模式");
        Launch(false);
    }

    private void Launch(bool dda)
    {
        var psi = new ProcessStartInfo(_ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        BuildArguments(psi.ArgumentList, dda);

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) Error?.Invoke(e.Data);
        };
        proc.Start();
        proc.BeginErrorReadLine();

        _proc = proc;
        _cts ??= new CancellationTokenSource();
        _readTask = Task.Run(() => ReadLoopAsync(proc.StandardOutputStream(), _cts.Token));
    }

    private void KillOnly()
    {
        try
        {
            if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true);
        }
        catch { }
        try { _proc?.Dispose(); } catch { }
        _proc = null;
    }

    private void BuildArguments(System.Collections.ObjectModel.Collection<string> args, bool dda)
    {
        args.Add("-hide_banner");
        args.Add("-loglevel"); args.Add("error");
        args.Add("-nostdin");
        args.Add("-fflags"); args.Add("nobuffer");
        args.Add("-flags"); args.Add("low_delay");

        if (dda)
        {
            // 显卡抓屏：全程在 GPU 上完成缩放和编码，CPU 基本不参与
            args.Add("-init_hw_device"); args.Add("d3d11va=dd");
            args.Add("-filter_complex");
            args.Add($"ddagrab=0:framerate={_fps}:draw_mouse=1," +
                     $"hwmap=derive_device=qsv:reverse=1," +
                     $"scale_qsv={ScaleW}:{_height}:mode=fast,format=qsv[v]");
            args.Add("-map"); args.Add("[v]");
        }
        else
        {
            args.Add("-f"); args.Add("gdigrab");
            args.Add("-framerate"); args.Add(_fps.ToString());
            args.Add("-draw_mouse"); args.Add("1");
            args.Add("-rtbufsize"); args.Add("512M");
            args.Add("-i"); args.Add("desktop");

            args.Add("-vf");
            args.Add($"scale={ScaleW}:{_height}:flags=fast_bilinear,format=nv12");
        }

        args.Add("-c:v"); args.Add(_encoder);
        AddEncoderParams(args);

        args.Add("-fps_mode"); args.Add("passthrough");
        args.Add("-flush_packets"); args.Add("1");

        args.Add("-f"); args.Add(Codec == VideoCodec.Hevc ? "hevc" : Codec == VideoCodec.Av1 ? "obu" : "h264");
        args.Add("pipe:1");
    }

    private void AddEncoderParams(System.Collections.ObjectModel.Collection<string> args)
    {
        string bitrate = $"{_bitrateMbps:F0}M";
        // 关键帧间隔 1 秒：WiFi 丢包后接收端 1 秒内就能从关键帧恢复，不然要花屏好几秒
        string gop = Math.Max(1, _fps).ToString();

        if (_encoder.Contains("_qsv", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-preset"); args.Add("veryfast");
            // async_depth 默认 4，等于编码队列里攒 4 帧才吐一个，延迟直接多 130ms。
            // 设成 1 立刻出包，是"鼠标不跟手"的关键修复。
            args.Add("-async_depth"); args.Add("1");
            args.Add("-b:v"); args.Add(bitrate);
            args.Add("-maxrate"); args.Add(bitrate);
            args.Add("-bufsize"); args.Add($"{_bitrateMbps * 2:F0}M");
            args.Add("-g"); args.Add(gop);
            args.Add("-bf"); args.Add("0");
            args.Add("-look_ahead"); args.Add("0");
            args.Add("-extbrc"); args.Add("0");
        }
        else if (_encoder.Contains("_nvenc", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-preset"); args.Add("p1");
            args.Add("-tune"); args.Add("ull");
            args.Add("-rc"); args.Add("cbr");
            args.Add("-b:v"); args.Add(bitrate);
            args.Add("-maxrate"); args.Add(bitrate);
            args.Add("-bufsize"); args.Add($"{_bitrateMbps * 2:F0}M");
            args.Add("-g"); args.Add(gop);
            args.Add("-bf"); args.Add("0");
        }
        else if (_encoder.Contains("_amf", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-quality"); args.Add("speed");
            args.Add("-b:v"); args.Add(bitrate);
            args.Add("-maxrate"); args.Add(bitrate);
            args.Add("-bufsize"); args.Add($"{_bitrateMbps * 2:F0}M");
            args.Add("-g"); args.Add(gop);
            args.Add("-bf"); args.Add("0");
        }
        else
        {
            // 软件编码兜底
            args.Add("-preset"); args.Add("ultrafast");
            args.Add("-tune"); args.Add("zerolatency");
            args.Add("-b:v"); args.Add(bitrate);
            args.Add("-maxrate"); args.Add(bitrate);
            args.Add("-bufsize"); args.Add($"{_bitrateMbps * 2:F0}M");
            args.Add("-g"); args.Add(gop);
            args.Add("-bf"); args.Add("0");
        }
    }

    private async Task ReadLoopAsync(Stream stdout, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int n = await stdout.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (n <= 0) break;
                _parser.Feed(buffer.AsSpan(0, n));

                while (_parser.TryGetFrame(out var frame, out bool key))
                    FrameReady?.Invoke(frame, key);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error?.Invoke($"读取编码流失败：{ex.Message}"); }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try
        {
            if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true);
        }
        catch { }
        try { _readTask?.Wait(1000); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _proc?.Dispose();
        _cts?.Dispose();
    }
}

internal static class ProcessExtensions
{
    public static Stream StandardOutputStream(this Process p) => p.StandardOutput.BaseStream;
}