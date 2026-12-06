using System.Diagnostics;
using System.Text;

namespace ScreenLink.Core.Deploy;

public sealed class AdbDevice
{
    public string Serial { get; set; } = "";
    public string State { get; set; } = "";     // device / offline / unauthorized
    public string Model { get; set; } = "";
    public int Sdk { get; set; }
    public string Abi { get; set; } = "";
    public bool IsWireless => Serial.Contains(':');
    public bool IsReady => State.Equals("device", StringComparison.OrdinalIgnoreCase);

    /// <summary>设备上是否已经装过本程序的接收端。null = 查询失败，不确定。</summary>
    public bool? Installed { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(Model) ? Serial : $"{Model}  ({Serial})";

    /// <summary>下拉框里显示的文字，带安装状态。</summary>
    public string MenuText
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(Model) ? "安卓设备" : Model;
            var addr = Serial.Contains(':') ? Serial[..Serial.IndexOf(':')] : Serial;
            var tag = !IsReady
                ? $"  [{(string.IsNullOrEmpty(State) ? "未知" : State)}]"
                : Installed switch { false => "  [未装]", true => "  [已装]", _ => "" };
            return $"{name} · {addr}{tag}";
        }
    }

    // 下拉框里直接显示这个，不依赖模板绑定
    public override string ToString() => MenuText;
}

/// <summary>
/// 通过 ADB 把接收端 APK 推到安卓设备并自动拉起，免手工安装。
/// 全程无交互：连上 → 装包 → 授运行时权限 → 带着本机地址启动。
/// </summary>
public sealed class AdbDeployer
{
    public string? AdbPath { get; }

    public AdbDeployer(string? adbPath = null) => AdbPath = adbPath ?? FindAdb();

    public bool IsAvailable => AdbPath is not null;

    // ------------------------------------------------------------------
    public static string? FindAdb()
    {
        var candidates = new List<string>();

        // 1. 程序目录自带的 platform-tools（发布时随包分发）
        var baseDir = AppContext.BaseDirectory;
        candidates.Add(Path.Combine(baseDir, "platform-tools", "adb.exe"));
        candidates.Add(Path.Combine(baseDir, "adb.exe"));

        // 2. 环境变量
        var sdkRoot = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
                      ?? Environment.GetEnvironmentVariable("ANDROID_HOME");
        if (!string.IsNullOrWhiteSpace(sdkRoot))
            candidates.Add(Path.Combine(sdkRoot, "platform-tools", "adb.exe"));

        // 3. 常见安装位置
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        candidates.Add(Path.Combine(local, "Android", "Sdk", "platform-tools", "adb.exe"));
        candidates.Add(Path.Combine(local, @"Android\Sdk\platform-tools\adb.exe"));

        // 4. PATH
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { candidates.Add(Path.Combine(dir.Trim('"'), "adb.exe")); } catch { }
        }

        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        return null;
    }

    // ------------------------------------------------------------------
    public async Task<List<AdbDevice>> ListDevicesAsync(CancellationToken ct = default)
    {
        var result = new List<AdbDevice>();
        if (AdbPath is null) return result;

        var output = await RunAsync(new[] { "devices", "-l" }, ct).ConfigureAwait(false);
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("List of devices")) continue;
            if (line.StartsWith("*")) continue;

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;

            var dev = new AdbDevice { Serial = parts[0], State = parts[1] };
            foreach (var p in parts.Skip(2))
            {
                if (p.StartsWith("model:"))
                    dev.Model = p[6..].Replace('_', ' ');
            }

            if (dev.IsReady)
            {
                try { dev.Sdk = int.Parse((await RunAsync(new[] { "-s", dev.Serial, "shell", "getprop", "ro.build.version.sdk" }, ct)).Trim()); }
                catch { }
                try { dev.Abi = (await RunAsync(new[] { "-s", dev.Serial, "shell", "getprop", "ro.product.cpu.abi" }, ct)).Trim(); }
                catch { }
            }
            result.Add(dev);
        }
        return result;
    }

    /// <summary>无线连接。盒子需要先开好 adb tcpip。</summary>
    public async Task<bool> ConnectWirelessAsync(string ip, int port = 5555, CancellationToken ct = default)
    {
        if (AdbPath is null) return false;
        try
        {
            await RunAsync(new[] { "connect", $"{ip}:{port}" }, ct).ConfigureAwait(false);
            var devices = await ListDevicesAsync(ct).ConfigureAwait(false);
            return devices.Any(d => d.Serial == $"{ip}:{port}" && d.IsReady);
        }
        catch { return false; }
    }

    /// <summary>设备上是否已经装了指定包。null = 查询没成功，不代表没装。</summary>
    public async Task<bool?> IsPackageInstalledAsync(string serial, string packageName, CancellationToken ct = default)
    {
        if (AdbPath is null) return null;
        try
        {
            var output = await RunAsync(new[] { "-s", serial, "shell", "pm", "list", "packages" }, ct, 12000)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(output)) return null;
            if (!output.Contains("package:", StringComparison.Ordinal)) return null;
            return output.Contains(packageName, StringComparison.OrdinalIgnoreCase);
        }
        catch { return null; }
    }

    /// <summary>把已连的 USB 设备切到 TCP 模式，拔线后仍可无线调试。</summary>
    public async Task<bool> EnableTcpipAsync(string serial, int port = 5555, CancellationToken ct = default)
    {
        if (AdbPath is null) return false;
        var output = await RunAsync(new[] { "-s", serial, "tcpip", port.ToString() }, ct).ConfigureAwait(false);
        return output.Contains("restarting", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>完整部署：安装 APK → 授权 → 带着回连地址启动。</summary>
    public async Task<DeployResult> DeployAsync(
        string serial, string apkPath, string packageName, string launchActivity,
        string? serverHost = null, int serverPort = 47800,
        IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var log = new StringBuilder();
        void Step(string msg) { log.AppendLine(msg); progress?.Report(msg); }

        if (AdbPath is null)
            return new DeployResult(false, "没有找到 adb.exe");

        if (!File.Exists(apkPath))
            return new DeployResult(false, $"APK 不存在：{apkPath}");

        Step("检查设备连接…");
        var devices = await ListDevicesAsync(ct).ConfigureAwait(false);
        var dev = devices.FirstOrDefault(d => d.Serial == serial);
        if (dev is null) return new DeployResult(false, $"设备 {serial} 不在线");
        if (!dev.IsReady) return new DeployResult(false, $"设备状态是 {dev.State}，请先在设备上允许 USB 调试");

        Step($"设备：{dev.DisplayName}  SDK {dev.Sdk}  ABI {dev.Abi}");
        Step("安装 APK…");
        var installOut = await RunAsync(new[] { "-s", serial, "install", "-r", "-g", apkPath }, ct, timeoutMs: 180_000).ConfigureAwait(false);
        if (installOut.Contains("Failure", StringComparison.OrdinalIgnoreCase))
            return new DeployResult(false, "安装失败：" + installOut.Trim());

        Step("安装完成");

        // 拉起前台服务需要的两项权限（通知 + 悬浮窗）
        try { await RunAsync(new[] { "-s", serial, "shell", "appops", "set", packageName, "SYSTEM_ALERT_WINDOW", "allow" }, ct).ConfigureAwait(false); } catch { }

        if (!string.IsNullOrWhiteSpace(serverHost))
        {
            Step($"启动接收端，回连 {serverHost}:{serverPort}…");
            await RunAsync(new[]
            {
                "-s", serial, "shell", "am", "start", "-n", $"{packageName}/{launchActivity}",
                "--es", "host", serverHost,
                "--ei", "port", serverPort.ToString(),
                "--ez", "autostart", "true"
            }, ct).ConfigureAwait(false);
        }

        Step("完成，设备端应该已经开始接收画面");
        return new DeployResult(true, log.ToString());
    }

    // ------------------------------------------------------------------
    private async Task<string> RunAsync(string[] args, CancellationToken ct, int timeoutMs = 20_000)
    {
        if (AdbPath is null) return "";

        var psi = new ProcessStartInfo(AdbPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        var sb = new StringBuilder();
        proc.OutputDataReceived += (_, e) => { if (e.Data is not null) sb.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data is not null) sb.AppendLine(e.Data); };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        try { await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
        }
        return sb.ToString();
    }
}

public readonly record struct DeployResult(bool Ok, string Message);