using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenLink.Core.Capability;
using ScreenLink.Core.Media;
using ScreenLink.Core.Protocol;
using ScreenLink.Core.Transport;

namespace ScreenLink.App;

/// <summary>
/// 接收别人投屏时弹出来的独立窗口。
/// 平时主界面只放设备列表，不占地方；别人投过来才弹这个。
/// </summary>
public partial class ReceiveWindow : Window
{
    private readonly string _ffmpeg;
    private readonly int _port;
    private readonly string _fromName;

    private UdpMediaReceiver? _receiver;
    private FfmpegDecoder? _decoder;
    private FrameReassembler? _reassembler;

    private WriteableBitmap? _bitmap;
    private volatile bool _renderPending;
    private byte[]? _latestFrame;

    private readonly DispatcherTimer _statsTimer;
    private long _lastDecoded, _lastBytes;
    private double _lastFps;
    private bool _recvStarted;
    private long _lastDecodedCheck;
    private int _frozenSeconds;
    private bool _closing;

    public ReceiveWindow(string ffmpegPath, int port, string fromName)
    {
        InitializeComponent();
        _ffmpeg = ffmpegPath;
        _port = port;
        _fromName = fromName;

        TitleText.Text = string.IsNullOrEmpty(fromName) ? $"正在接收 · 端口 {port}" : $"正在接收 {fromName}";
        WaitHint.Text = $"端口 {port} · 对方点「投屏」之后这里会自动出画面";

        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statsTimer.Tick += UpdateStats;

        MouseMove += (_, _) => ShowTopBar();
        MouseLeave += (_, _) => TopBar.Opacity = 0;
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += (_, _) => Cleanup();
        Loaded += (_, _) => Start();
    }

    private void ShowTopBar()
    {
        TopBar.Opacity = 1;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        t.Tick += (_, _) => { t.Stop(); TopBar.Opacity = 0; };
        t.Start();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.F11)
        {
            WindowStyle = WindowStyle == WindowStyle.None ? WindowStyle.SingleBorderWindow : WindowStyle.None;
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------
    private void Start()
    {
        try
        {
            _reassembler = new FrameReassembler();
            _decoder = new FfmpegDecoder(_ffmpeg, VideoCodec.Hevc, 1920, 1080);
            _receiver = new UdpMediaReceiver(_port);

            _recvStarted = false;
            _lastDecodedCheck = 0;
            _frozenSeconds = 0;
            _decoder.FrameDecoded += OnDecodedFrame;
            _decoder.Error += msg => Debug.WriteLine(msg);

            _receiver.DatagramReceived += (data, ep) =>
            {
                var reassembler = _reassembler;
                var decoder = _decoder;
                if (reassembler is null || decoder is null) return;
                foreach (var f in reassembler.Push(data))
                {
                    if (!_recvStarted)
                    {
                        if (!f.KeyFrame) continue;
                        _recvStarted = true;
                    }
                    decoder.Write(f.Data, f.KeyFrame);
                }
            };

            _decoder.Start();
            _receiver.Start();
            _statsTimer.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show("接收启动失败：" + ex.Message, "英达屏幕互联");
            Close();
        }
    }

    private void StopBtn_Click(object sender, RoutedEventArgs e) => Close();

    private void Cleanup()
    {
        if (_closing) return;
        _closing = true;

        _statsTimer.Stop();
        try { _receiver?.Dispose(); } catch { }
        try { _decoder?.Dispose(); } catch { }
        _receiver = null;
        _decoder = null;
        _reassembler = null;
    }

    // ------------------------------------------------------------------
    private void OnDecodedFrame(byte[] bgra)
    {
        _latestFrame = bgra;
        if (_renderPending) return;
        _renderPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            try
            {
                var frame = _latestFrame;
                if (frame is not null) RenderFrame(frame);
            }
            finally { _renderPending = false; }
        }));
    }

    private void RenderFrame(byte[] bgra)
    {
        const int w = 1920, h = 1080;
        if (bgra.Length != w * h * 4) return;

        if (_bitmap is null)
        {
            _bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            ScreenImage.Source = _bitmap;
            Waiting.Visibility = Visibility.Collapsed;
        }

        _bitmap.Lock();
        Marshal.Copy(bgra, 0, _bitmap.BackBuffer, bgra.Length);
        _bitmap.AddDirtyRect(new Int32Rect(0, 0, w, h));
        _bitmap.Unlock();
    }

    private void UpdateStats(object? sender, EventArgs e)
    {
        if (_decoder is null) return;

        long d = _decoder.FramesDecoded;

        if (d == _lastDecodedCheck)
        {
            _frozenSeconds++;
            if (_frozenSeconds >= 5) RestartPipeline();
        }
        else
        {
            _frozenSeconds = 0;
            _lastDecodedCheck = d;
        }

        _lastFps = d - _lastDecoded;
        _lastDecoded = d;

        if (_reassembler is not null)
        {
            long b = _reassembler.BytesReceived;
            double mbps = (b - _lastBytes) * 8 / 1_000_000.0;
            _lastBytes = b;
            StatsText.Text = $"{_lastFps:F0} fps  {mbps:F1} Mbps  丢包 {_reassembler.PacketsLost}";
            TitleText.Text = $"{(_fromName is null ? "" : _fromName + " · ")}端口 {_port}";
        }

        if (_lastFps > 0) Waiting.Visibility = Visibility.Collapsed;
    }

    private void RestartPipeline()
    {
        _frozenSeconds = 0;
        _lastDecodedCheck = 0;
        _lastDecoded = 0;

        try { _decoder?.Dispose(); } catch { }
        _decoder = new FfmpegDecoder(_ffmpeg, VideoCodec.Hevc, 1920, 1080);
        _decoder.FrameDecoded += OnDecodedFrame;
        _decoder.Error += msg => Debug.WriteLine(msg);
        _decoder.Start();
        _reassembler = new FrameReassembler();
        _recvStarted = false;
    }
}