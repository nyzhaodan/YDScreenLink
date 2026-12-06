using System.Diagnostics;
using ScreenLink.Core.Capability;

namespace ScreenLink.Core.Media;

/// <summary>
/// 解码器：把协议重组出的 Annex-B 帧喂给 ffmpeg，取回 BGRA 原始像素供 UI 渲染。
///
/// 流控设计（关键）：
///   写 ffmpeg stdin 可能阻塞（解码跟不上时管道会满）。如果直接在收包线程里写，
///   收包就会停摆，UDP 缓冲区溢出，整个画面冻结且无法自愈。
///   因此 Write() 只入队、永不阻塞；由独立线程消费队列。
///   队列满时整队丢弃并置"等关键帧"标记，保证解码链不被破坏。
/// </summary>
public sealed class FfmpegDecoder : IDisposable
{
    private readonly string _ffmpeg;
    private readonly VideoCodec _codec;
    private readonly int _width;
    private readonly int _height;

    private Process? _proc;
    private CancellationTokenSource? _cts;
    private Task? _readTask;
    private Task? _writeTask;
    private bool _disposed;

    private readonly object _qLock = new();
    private readonly Queue<byte[]> _queue = new();
    private bool _needKey = true;
    private const int MaxQueue = 3;

    /// <summary>每解出一帧触发，参数为 BGRA 像素数据（长度 = width*height*4）。</summary>
    public event Action<byte[]>? FrameDecoded;
    public event Action<string>? Error;

    public int Width => _width;
    public int Height => _height;
    public int FrameStride => _width * 4;
    public long FramesDecoded;
    public long FramesDropped;

    public FfmpegDecoder(string ffmpegPath, VideoCodec codec, int width, int height)
    {
        _ffmpeg = ffmpegPath;
        _codec = codec;
        _width = width;
        _height = height;
    }

    public void Start()
    {
        if (_proc is not null) return;

        var psi = new ProcessStartInfo(_ffmpeg)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        string inputFormat = _codec switch
        {
            VideoCodec.Hevc => "hevc",
            VideoCodec.Av1 => "obu",
            _ => "h264"
        };

        void A(params string[] items) { foreach (var s in items) psi.ArgumentList.Add(s); }
        A("-hide_banner", "-loglevel", "error", "-nostdin");
        A("-flags", "low_delay");
        // 不缓冲输入：收到就解，立刻吐帧
        A("-fflags", "nobuffer");
        // probesize 原来给 1MB，20Mbps 下等于先攒 0.4 秒才出第一帧，
        // 这是"投屏慢半拍"的主要来源。关键帧自带 VPS/SPS/PPS，64KB 足够。
        A("-probesize", "65536", "-analyzeduration", "0");
        A("-f", inputFormat, "-i", "pipe:0");
        A("-f", "rawvideo", "-pix_fmt", "bgra");
        A("pipe:1");

        _proc = new Process { StartInfo = psi };
        _proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data)) Error?.Invoke(e.Data);
        };
        _proc.Start();
        _proc.BeginErrorReadLine();

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _readTask = Task.Run(() => ReadLoopAsync(_proc.StandardOutput.BaseStream, ct));
        _writeTask = Task.Run(() => WriteLoopAsync(_proc.StandardInput.BaseStream, ct));
    }

    // ------------------------------------------------------------------
    // 喂数据：只入队，绝不阻塞调用方
    // ------------------------------------------------------------------
    public void Write(byte[] frame, bool keyFrame)
    {
        lock (_qLock)
        {
            if (_needKey && !keyFrame) { FramesDropped++; return; }

            if (_queue.Count >= MaxQueue)
            {
                // 解码跟不上：整队丢弃，重新等关键帧，避免喂入断裂的参考链
                _queue.Clear();
                _needKey = true;
                if (!keyFrame) { FramesDropped++; return; }
            }

            if (keyFrame) _needKey = false;
            _queue.Enqueue(frame);
            Monitor.Pulse(_qLock);
        }
    }

    private async Task WriteLoopAsync(Stream stdin, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            byte[]? f = null;
            lock (_qLock)
            {
                while (_queue.Count == 0 && !ct.IsCancellationRequested)
                    Monitor.Wait(_qLock, 100);
                if (ct.IsCancellationRequested) break;
                if (_queue.Count > 0) f = _queue.Dequeue();
            }
            if (f is null) continue;
            try
            {
                await stdin.WriteAsync(f.AsMemory(0, f.Length), ct).ConfigureAwait(false);
                await stdin.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch { break; }
        }
    }

    private async Task ReadLoopAsync(Stream stdout, CancellationToken ct)
    {
        int frameSize = _width * _height * 4;
        var buffer = new byte[frameSize];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                int offset = 0;
                while (offset < frameSize)
                {
                    int n = await stdout.ReadAsync(buffer.AsMemory(offset), ct).ConfigureAwait(false);
                    if (n <= 0) return;
                    offset += n;
                }
                FramesDecoded++;
                FrameDecoded?.Invoke((byte[])buffer.Clone());
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error?.Invoke($"解码读取失败：{ex.Message}"); }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        lock (_qLock) { _queue.Clear(); Monitor.PulseAll(_qLock); }
        try { _proc?.StandardInput.BaseStream.Close(); } catch { }
        try { if (_proc is { HasExited: false }) _proc.Kill(entireProcessTree: true); } catch { }
        try { _readTask?.Wait(500); } catch { }
        try { _writeTask?.Wait(500); } catch { }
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