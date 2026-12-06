using System.Net;
using System.Net.Sockets;
using ScreenLink.Core.Common;

namespace ScreenLink.Core.Deploy;

/// <summary>
/// 扫描局域网里开着 ADB 无线调试（默认 5555 端口）的设备。
/// 只做 TCP 探活，不做 adb 连接——连 adb 由 AdbDeployer 负责。
/// </summary>
public static class AdbScanner
{
    public const int AdbPort = 5555;

    /// <summary>
    /// 遍历本机所在网段，找出 5555 端口通的地址。
    /// 返回形如 "192.168.88.120" 的字符串列表。
    /// </summary>
    public static async Task<List<string>> ScanAsync(
        int port = AdbPort,
        int timeoutMs = 320,
        int concurrency = 96,
        CancellationToken ct = default)
    {
        List<IPAddress> targets;
        try
        {
            targets = new List<IPAddress>();
            var ifaces = NetUtil.GetScanInterfaces();
            if (ifaces.Count == 0) ifaces = NetUtil.GetIPv4Interfaces();
            foreach (var iface in ifaces)
                targets.AddRange(NetUtil.EnumerateSubnet(iface.Address, iface.Mask, 512));
        }
        catch { return new List<string>(); }

        var locals = NetUtil.GetLocalIPv4();
        var scanList = targets.Where(t => !locals.Contains(t)).Distinct().ToList();
        if (scanList.Count == 0) return new List<string>();

        var hits = new List<string>();
        using var sem = new SemaphoreSlim(concurrency);

        var tasks = scanList.Select(async ip =>
        {
            try
            {
                await sem.WaitAsync(ct).ConfigureAwait(false);
            }
            catch { return; }

            try
            {
                using var client = new TcpClient();
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(timeoutMs);
                await client.ConnectAsync(ip, port, cts.Token).ConfigureAwait(false);
                if (client.Connected)
                {
                    lock (hits) hits.Add(ip.ToString());
                }
            }
            catch { }
            finally { sem.Release(); }
        }).ToList();

        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch { }

        return hits.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }
}