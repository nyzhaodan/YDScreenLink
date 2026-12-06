using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ScreenLink.Core.Common;
using ScreenLink.Core.Deploy;
using ScreenLink.Core.Discovery;
using ScreenLink.Core.Licensing;
using ScreenLink.Core.Media;
using ScreenLink.Core.Protocol;
using ScreenLink.Core.Signaling;
using ScreenLink.Core.Transport;

namespace ScreenLink.App;

public partial class MainWindow : Window
{
    /// <summary>接收端固定监听这个端口，对方直接往这里推。</summary>
    private const int ReceivePort = 47801;

    private string? _ffmpeg;
    private DiscoveryService? _discovery;
    private ControlServer? _control;
    private readonly ObservableCollection<PeerDevice> _peers = new();
    private string? _selectedPeerId;

    private FfmpegCaptureEncoder? _capture;
    private UdpMediaSender? _sender;
    private MediaPacketizer? _packetizer;

    private ReceiveWindow? _recvWindow;
    private AboutWindow? _aboutWindow;

    private readonly DispatcherTimer _statsTimer;
    private DispatcherTimer? _scanTimer;
    private long _lastSentFrames;
    private long _lastDecoded;
    private double _lastFps;

    private bool _sending;
    private bool _deploying;
    private bool _advOpen;
    private bool _adbScanning;

    /// <summary>下拉框里当前列出来的 ADB 设备。</summary>
    private readonly List<AdbDevice> _adbDevices = new();

    private string? _lastTargetIp;
    private int _lastPort = ReceivePort;

    public MainWindow()
    {
        InitializeComponent();

        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        if (v != null) VerLabel.Text = $"v{v.Major}.{v.Minor}.{v.Build}";

        Loaded += OnLoaded;
        Closing += (_, _) => Shutdown();

        DeviceList.ItemsSource = _peers;
        SendBtn.Click += SendBtn_Click;
        RecvBtn.Click += RecvBtn_Click;
        RefreshBtn.Click += RefreshBtn_Click;
        FirewallBtn.Click += FirewallBtn_Click;
        DeployBtn.Click += DeployBtn_Click;
        AdbScanBtn.Click += (_, _) => _ = ScanAdbDevicesAsync(true);
        AdbDeviceBox.SelectionChanged += AdbDeviceBox_SelectionChanged;
        AboutBtn.Click += AboutBtn_Click;
        AdvToggleBtn.Click += (_, _) => ToggleAdvanced();
        ApplyBtn.Click += ApplyBtn_Click;
        ResBox.SelectionChanged += ResBox_SelectionChanged;

        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statsTimer.Tick += UpdateStats;
        _statsTimer.Start();

        FitHeight(640);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        License.Load();

        _ffmpeg = FfmpegLocator.FindFfmpeg();
        if (_ffmpeg is null)
        {
            StatusText.Text = "没找到 ffmpeg.exe";
            StatusText.Foreground = Brushes.OrangeRed;
            SendBtn.IsEnabled = false;
            return;
        }

        var (enc, _, hw) = FfmpegLocator.PickBestEncoder(_ffmpeg, "hevc");
        StatusText.Text = $"就绪 · {enc}{(hw ? " 硬件" : " 软件")}";
        SelfInfo.Text = $"{Environment.MachineName} · {NetInfo()}";

        StartDiscovery();
        StartControlServer();
        ApplyLicenseToUi();

        // 打开软件就自动找局域网里开了 ADB 无线调试的设备
        _ = ScanAdbDevicesAsync(false);

        var args = Environment.GetCommandLineArgs();
        if (args.Length >= 3 && args[1] == "--recv")
        {
            PortBox.Text = args[2];
            RecvBtn_Click(this, new RoutedEventArgs());
        }
        else if (args.Length >= 4 && args[1] == "--send")
        {
            IpBox.Text = args[2];
            _ = StartSendingAsync(args[2], int.TryParse(args[3], out var p) ? p : ReceivePort);
        }
    }

    private static string NetInfo() => NetUtil.GetPrimaryIPv4()?.ToString() ?? "无网络";

    // ------------------------------------------------------------------
    // 许可证
    // ------------------------------------------------------------------
    private void ApplyLicenseToUi()
    {
        if (License.IsPro) return;
        if (ResBox.SelectedIndex > 0) ResBox.SelectedIndex = 0;
    }

    private void ResBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResBox.SelectedIndex <= 0 || License.IsPro) return;

        ResBox.SelectedIndex = 0;
        StatusText.Foreground = Brushes.Orange;
        StatusText.Text = "1080P 以上要高级版 · 点下方「关于 / 赞赏」看看";
    }

    // ------------------------------------------------------------------
    // 设备发现
    // ------------------------------------------------------------------
    private void StartDiscovery()
    {
        try
        {
            _discovery?.Dispose();
            _discovery = new DiscoveryService();
            _discovery.PeerSeen += _ => Dispatcher.BeginInvoke(new Action(RefreshPeers));
            _discovery.PeerLost += _ => Dispatcher.BeginInvoke(new Action(RefreshPeers));
            _discovery.Start(
                Environment.MachineName,
                ReceivePort,
                "windows",
                new[] { "hevc", "h264", "av1" });
            SelfDot.Fill = new SolidColorBrush(Color.FromRgb(0x00, 0xC2, 0xA8));
            _ = ScanOnceAsync();

            // 防火墙没放行时 UDP 广播收不到，靠这层定时扫描兜住，避免设备一闪一闪
            _scanTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _scanTimer.Tick -= ScanTick;
            _scanTimer.Tick += ScanTick;
            _scanTimer.Start();
        }
        catch (Exception ex)
        {
            SelfDot.Fill = Brushes.OrangeRed;
            StatusText.Text = "发现服务启动失败：" + ex.Message;
        }
    }

    private void StartControlServer()
    {
        try
        {
            _control?.Dispose();
            _control = new ControlServer(
                _discovery?.SelfId ?? "pc",
                Environment.MachineName,
                "windows",
                new[] { "hevc", "h264", "av1" });

            _control.CommandReceived += (cmd, from) =>
                Dispatcher.BeginInvoke(new Action(() => OnControlCommand(cmd, from)));
            _control.Start();
        }
        catch { }
    }

    /// <summary>
    /// 对面点了我这台电脑（pull）→ 我立刻开始推流，用户不用在这边再点一次。
    /// </summary>
    private void OnControlCommand(ControlCommand cmd, IPAddress from)
    {
        switch (cmd.Cmd)
        {
            case "pull":
                _ = StartSendingAsync(from.ToString(), ReceivePort);
                break;
            case "play":
                OpenReceiveWindow(from.ToString());
                break;
            case "stop":
                StopSending();
                break;
        }
    }

    private void ScanTick(object? sender, EventArgs e) => _ = ScanOnceAsync();

    private async Task ScanOnceAsync()
    {
        var d = _discovery;
        if (d is null) return;
        try
        {
            int n = await d.ScanSubnetAsync();
            if (n > 0) Dispatcher.BeginInvoke(new Action(RefreshPeers));
        }
        catch { }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        _selectedPeerId = null;
        _peers.Clear();
        EmptyHint.Visibility = Visibility.Visible;
        StartDiscovery();
        StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0x8C, 0xFF));
        StatusText.Text = "正在重新搜索…";
        _ = ScanOnceAsync();
    }

    private void RefreshPeers()
    {
        if (_discovery is null) return;

        var current = _discovery.Peers.Where(p => !p.IsSelf).ToList();

        // 增量更新：只加新来的、删走掉的。
        // 之前是整表清空重建，每 8 秒扫一次就会把用户的点选冲掉，看着就是"一闪一闪、点不上"。
        for (int i = _peers.Count - 1; i >= 0; i--)
        {
            var id = _peers[i].Id;
            if (id.StartsWith("sending-", StringComparison.Ordinal)) continue;   // 占位项自己管
            if (!current.Any(c => c.Id == id)) _peers.RemoveAt(i);
        }

        foreach (var c in current)
        {
            var exist = _peers.FirstOrDefault(x => x.Id == c.Id);
            if (exist is null)
            {
                _peers.Add(c);
                continue;
            }

            // 同一个设备，只有地址真的变了才替换，避免打断选中
            if (!exist.Address.Equals(c.Address) || exist.Name != c.Name)
            {
                int idx = _peers.IndexOf(exist);
                _peers[idx] = c;
            }
        }

        EmptyHint.Visibility = _peers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // 投屏中盒子会退出发现状态不再广播，列表里会把它刷掉，看着像掉线。
        // 这里补一条占位，让用户始终看得见正在投给谁。
        if (_sending && _lastTargetIp is not null &&
            IPAddress.TryParse(_lastTargetIp, out var targetAddr) &&
            !_peers.Any(p => p.Address.Equals(targetAddr)))
        {
            _peers.Insert(0, new PeerDevice
            {
                Id = "sending-" + _lastTargetIp,
                Name = "正在投屏的设备",
                Address = targetAddr,
                Port = _lastPort,
                Platform = "投屏中",
                Codecs = Array.Empty<string>(),
                LastSeen = DateTime.UtcNow,
                IsSelf = false
            });
            EmptyHint.Visibility = Visibility.Collapsed;
        }

        if (_selectedPeerId is not null && DeviceList.SelectedItem is null)
        {
            var again = _peers.FirstOrDefault(x => x.Id == _selectedPeerId);
            if (again is not null) DeviceList.SelectedItem = again;
        }
    }

    private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DeviceList.SelectedItem is PeerDevice p)
        {
            _selectedPeerId = p.Id;
            if (!p.IsSelf && !_sending)
                StatusText.Text = $"已选中 {p.Name}";
        }
    }

    private void ToggleAdvanced()
    {
        _advOpen = !_advOpen;
        AdvancedPanel.Visibility = _advOpen ? Visibility.Visible : Visibility.Collapsed;
        AdvToggleBtn.Content = _advOpen ? "高级设置 ▴" : "高级设置 ▾";
        FitHeight(_advOpen ? 830 : 640);

        // 打开高级设置时，如果还没扫到设备就再补扫一次
        if (_advOpen && _adbDevices.Count == 0) _ = ScanAdbDevicesAsync(false);
    }

    /// <summary>窗口高度别超出可见区域（这台机器 200% 缩放，可用高度只有 500 多）。</summary>
    private void FitHeight(double want)
    {
        double avail = SystemParameters.WorkArea.Height - 16;
        double h = Math.Min(want, avail);
        MinHeight = Math.Min(MinHeight, h);
        Height = h;
    }

    /// <summary>改完参数点这个，正在投的话立刻按新参数重开一路。</summary>
    private void ApplyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_sending && _lastTargetIp is not null)
        {
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x4A, 0x8C, 0xFF));
            StatusText.Text = "正在按新设置重新开始…";
            _ = StartSendingAsync(_lastTargetIp, _lastPort);
        }
        else
        {
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xC2, 0xA8));
            StatusText.Text = "设置已保存，下次投屏生效";
        }
    }

    /// <summary>双击设备卡片 = 直接连。</summary>
    private void DeviceList_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DeviceList.SelectedItem is not PeerDevice peer) return;
        if (peer.IsSelf) return;
        if (_sending) return;
        _ = StartSendingAsync(peer.Address.ToString(), peer.Port > 0 ? peer.Port : ReceivePort);
    }

    private void AboutBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_aboutWindow is { IsVisible: true })
        {
            _aboutWindow.Activate();
            return;
        }

        _aboutWindow = new AboutWindow { Owner = this };
        _aboutWindow.LicenseChanged += ApplyLicenseToUi;
        _aboutWindow.Closed += (_, _) => _aboutWindow = null;
        _aboutWindow.ShowDialog();
    }

    /// <summary>提权添加放行规则。只有"别人投给我"才需要。</summary>
    private void FirewallBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            const string script =
                "netsh advfirewall firewall delete rule name=\"YDScreenLink\" >nul 2>&1 & " +
                "netsh advfirewall firewall add rule name=\"YDScreenLink\" dir=in action=allow " +
                "protocol=UDP localport=47800-47803 profile=any & " +
                "netsh advfirewall firewall add rule name=\"YDScreenLink TCP\" dir=in action=allow " +
                "protocol=TCP localport=47800-47803 profile=any & exit";

            Process.Start(new ProcessStartInfo("cmd.exe", "/c " + script)
            {
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true
            });
            StatusText.Text = "弹出授权窗口了，点「是」就行";
        }
        catch (Exception ex)
        {
            StatusText.Text = "没加成：" + ex.Message;
        }
    }

    // ------------------------------------------------------------------
    // 发送
    // ------------------------------------------------------------------
    private void SendBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_sending) { StopSending(); return; }

        if (_ffmpeg is null) return;

        if (DeviceList.SelectedItem is not PeerDevice peer)
        {
            if (!IPAddress.TryParse(IpBox.Text.Trim(), out var manual))
            {
                StatusText.Text = "先在上面选一台设备";
                return;
            }
            _ = StartSendingAsync(manual.ToString(), ParsePort(PortBox.Text, ReceivePort));
            return;
        }

        if (peer.IsSelf)
        {
            StatusText.Text = "这是本机，换一台";
            return;
        }

        _ = StartSendingAsync(peer.Address.ToString(), peer.Port > 0 ? peer.Port : ReceivePort);
    }

    private static int ParsePort(string text, int fallback) =>
        int.TryParse(text.Trim(), out var v) && v > 0 && v < 65536 ? v : fallback;

    private async Task StartSendingAsync(string ip, int port)
    {
        if (_ffmpeg is null) return;

        try
        {
            StopSending();

            // 先打个招呼：对方收到 play 会自己进接收状态，不用再按一次
            try
            {
                if (IPAddress.TryParse(ip, out var addr))
                    await ControlLink.SendAsync(addr, "play", _discovery?.SelfId, Environment.MachineName);
            }
            catch { }
            await Task.Delay(200);

            var (w, h) = GetTargetSize();
            int fps = GetFps();
            double mbps = GetBitrate();
            string codecKey = GetCodecKey();
            var (enc, codec, _) = FfmpegLocator.PickBestEncoder(_ffmpeg, codecKey);

            _capture = new FfmpegCaptureEncoder(_ffmpeg, enc, codec, fps, mbps, w, h);
            _sender = new UdpMediaSender(IPAddress.Parse(ip), port);
            _packetizer = new MediaPacketizer();

            _capture.FrameReady += (data, key) =>
            {
                ulong pts = (ulong)(Stopwatch.GetTimestamp() * 1_000_000L / Stopwatch.Frequency);
                var sender = _sender;
                var packetizer = _packetizer;
                if (sender is null || packetizer is null) return;
                foreach (var p in packetizer.Packetize(data, key, pts)) sender.Send(p);
            };
            _capture.Error += msg => Debug.WriteLine(msg);

            _capture.Start();
            _sending = true;
            _lastTargetIp = ip;
            _lastPort = port;
            SetSendButtons(true);

            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xC2, 0xA8));
            StatusText.Text = $"正在投屏到 {ip} · {h}P";
        }
        catch (Exception ex)
        {
            StatusText.Foreground = Brushes.OrangeRed;
            StatusText.Text = "启动失败：" + ex.Message;
        }
    }

    private (int w, int h) GetTargetSize()
    {
        int h = ResBox.SelectedIndex switch
        {
            1 => 1080,
            2 => 1440,
            3 => 2160,
            _ => 720
        };
        if (!License.IsPro && h > 720) h = 720;

        // 宽度交给 ffmpeg 按源画面比例自己算（-2），
        // 这样 16:10 的笔记本投到 16:9 的电视上不会被拉变形。
        return (-2, h);
    }

    private int GetFps() => FpsBox.SelectedIndex switch { 1 => 60, 2 => 45, _ => 30 };

    private double GetBitrate() => BitrateBox.SelectedIndex switch
    {
        0 => 10, 2 => 40, 3 => 80, _ => 20
    };

    private string GetCodecKey() => CodecBox.SelectedIndex switch
    {
        1 => "h264",
        2 => "av1",
        _ => "hevc"
    };

    private void StopSending()
    {
        try { _capture?.Dispose(); } catch { }
        try { _sender?.Dispose(); } catch { }
        _capture = null;
        _sender = null;
        _packetizer = null;

        if (_sending)
        {
            _sending = false;
            for (int i = _peers.Count - 1; i >= 0; i--)
                if (_peers[i].Id.StartsWith("sending-", StringComparison.Ordinal)) _peers.RemoveAt(i);
            SetSendButtons(false);
            StatusText.Text = "已停止投屏";
            _ = ScanOnceAsync();
        }
    }

    /// <summary>投屏中的主按钮变成「停止投屏」，随时能停。</summary>
    private void SetSendButtons(bool sending)
    {
        SendBtn.Content = sending ? "■ 停止投屏" : "投屏到选中的设备";
        SendBtn.Style = (Style)FindResource(sending ? "GhostBtn" : "PrimaryBtn");
        SendBtn.Foreground = sending ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)) : Brushes.White;
        RecvBtn.IsEnabled = !sending;
    }

    // ------------------------------------------------------------------
    // 接收
    // ------------------------------------------------------------------
    private void RecvBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_ffmpeg is null) return;
        OpenReceiveWindow(null);
    }

    private void OpenReceiveWindow(string? fromName)
    {
        if (_ffmpeg is null) return;

        if (_recvWindow is { IsVisible: true })
        {
            _recvWindow.Activate();
            return;
        }

        int port = ParsePort(PortBox.Text, ReceivePort);
        _recvWindow = new ReceiveWindow(_ffmpeg, port, fromName ?? "");
        _recvWindow.Closed += (_, _) =>
        {
            _recvWindow = null;
            RecvBtn.IsEnabled = true;
            StatusText.Text = "接收已关闭";
        };
        RecvBtn.IsEnabled = false;
        _recvWindow.Show();
        StatusText.Text = "接收窗口已打开，等对方推过来";
    }

    // ------------------------------------------------------------------
    // ADB 部署
    // ------------------------------------------------------------------
    /// <summary>
    /// 扫局域网里开了 ADB 的设备，连上后塞进下拉框。
    /// manual=true 表示用户点的「刷新」，会显示扫描进度。
    /// </summary>
    private async Task ScanAdbDevicesAsync(bool manual)
    {
        if (_adbScanning) return;
        _adbScanning = true;
        if (manual) AdbScanBtn.IsEnabled = false;
        AdbHint.Text = "正在扫描局域网里开了 ADB 的设备…";

        try
        {
            var adb = new AdbDeployer();
            if (!adb.IsAvailable)
            {
                AdbHint.Text = "没找到 adb.exe · 安装包里自带，绿色版请放在 platform-tools 里";
                FillAdbList(new List<AdbDevice>());
                return;
            }

            // 1) 先探 5555 端口，找出所有开着无线调试的机器
            var ips = await AdbScanner.ScanAsync();

            // 2) 逐个 adb connect（已连的会直接返回 already connected）
            foreach (var ip in ips)
            {
                try { await adb.ConnectWirelessAsync(ip); } catch { }
            }

            // 3) 拉一次完整设备表，连 USB 插着的、刚连上的都在里面
            var devices = await adb.ListDevicesAsync();

            // 4) 顺便看看哪些已经装了接收端
            foreach (var d in devices.Where(x => x.IsReady))
            {
                try { d.Installed = await adb.IsPackageInstalledAsync(d.Serial, "com.screenlink.receiver"); } catch { }
            }

            FillAdbList(devices);

            if (devices.Count == 0)
            {
                AdbHint.Text = ips.Count > 0
                    ? $"探到 {ips.Count} 台开着 5555 的机器，但 adb 连不上 · 检查是否允许了调试"
                    : "没找到开了 ADB 的安卓设备 · 在设备上打开「无线调试」或 adb tcpip 5555";
            }
        }
        catch (Exception ex)
        {
            AdbHint.Text = "扫描出错：" + ex.Message;
        }
        finally
        {
            _adbScanning = false;
            if (manual) AdbScanBtn.IsEnabled = true;
        }
    }

    /// <summary>重建下拉列表，尽量保住用户已经选中的那台。</summary>
    private void FillAdbList(List<AdbDevice> devices)
    {
        var keep = (AdbDeviceBox.SelectedItem as AdbDevice)?.Serial;
        _adbDevices.Clear();
        _adbDevices.AddRange(devices);

        AdbDeviceBox.Items.Clear();
        foreach (var d in devices) AdbDeviceBox.Items.Add(d);

        if (devices.Count == 0)
        {
            AdbDeviceBox.SelectedIndex = -1;
            return;
        }

        int idx = keep is null ? -1 : devices.FindIndex(d => d.Serial == keep);
        if (idx < 0) idx = devices.FindIndex(d => d.IsReady);
        if (idx < 0) idx = 0;
        AdbDeviceBox.SelectedIndex = idx;
    }

    private void AdbDeviceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var d = AdbDeviceBox.SelectedItem as AdbDevice;
        if (d is null || _adbDevices.Count == 0) return;

        int ready = _adbDevices.Count(x => x.IsReady);
        int installed = _adbDevices.Count(x => x.Installed == true);
        AdbHint.Text = !d.IsReady
            ? $"{d.Model} 状态 {d.State} · 需要先在设备屏幕上点「允许」"
            : d.Installed == true
                ? $"{d.Model} 已装过 · 再装一次就是覆盖升级"
                : d.Installed == false
                    ? $"{d.Model} 还没装 · 点下面「ADB 一键装到设备」直接装"
                    : $"{d.Model} · 点下面「ADB 一键装到设备」装机";
        if (_adbDevices.Count > 1)
            AdbHint.Text += $"   （共 {ready} 台可用，{installed} 台已装）";
    }

    private async void DeployBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_deploying) return;
        _deploying = true;
        DeployBtn.IsEnabled = false;
        try
        {
            var adb = new AdbDeployer();
            if (!adb.IsAvailable)
            {
                StatusText.Text = "没找到 adb.exe";
                return;
            }

            var target = AdbDeviceBox.SelectedItem as AdbDevice;
            if (target is null)
            {
                StatusText.Text = "先在上面选一台设备 · 没看到就点「刷新」";
                return;
            }
            if (!target.IsReady)
            {
                StatusText.Text = $"设备状态是 {target.State} · 在设备屏幕上点「允许」再刷新";
                return;
            }

            var apk = FindApkPath();
            if (apk is null)
            {
                StatusText.Text = "没找到安装包";
                return;
            }

            var ip = NetUtil.GetPrimaryIPv4()?.ToString() ?? string.Empty;
            var progress = new Progress<string>(m => StatusText.Text = m);
            var result = await adb.DeployAsync(
                target.Serial, apk,
                "com.screenlink.receiver", ".MainActivity",
                ip, ReceivePort, progress);

            if (result.Ok)
            {
                target.Installed = true;
                StatusText.Text = $"已装到 {target.DisplayName}";
                var idx = AdbDeviceBox.SelectedIndex;
                AdbDeviceBox.Items.Refresh();
                AdbDeviceBox.SelectedIndex = idx;
            }
            else
            {
                StatusText.Text = result.Message;
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "部署失败：" + ex.Message;
        }
        finally
        {
            _deploying = false;
            DeployBtn.IsEnabled = true;
        }
    }

    private static string? FindApkPath()
    {
        var baseDir = AppContext.BaseDirectory;
        var local = Path.Combine(baseDir, "ScreenLink.apk");
        if (File.Exists(local)) return local;

        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            var outDir = Path.Combine(dir.FullName, "android", "app", "build", "outputs", "apk", "release");
            if (!Directory.Exists(outDir)) continue;
            var apk = Directory.GetFiles(outDir, "*.apk").FirstOrDefault();
            if (apk is not null) return apk;
        }
        return null;
    }

    // ------------------------------------------------------------------
    private void UpdateStats(object? sender, EventArgs e)
    {
        if (_capture is null) return;

        long s = _capture.FramesCaptured;
        _lastFps = s - _lastSentFrames;
        _lastSentFrames = s;
        _lastDecoded = s;

        if (_sending)
        {
            int h = _capture.Height;
            StatusText.Text = $"正在投屏 · {h}P · {_lastFps:F0}fps";
        }
    }

    private void Shutdown()
    {
        StopSending();
        try { _recvWindow?.Close(); } catch { }
        try { _control?.Dispose(); } catch { }
        try { _discovery?.Dispose(); } catch { }
        _scanTimer?.Stop();
        _statsTimer.Stop();
    }
}