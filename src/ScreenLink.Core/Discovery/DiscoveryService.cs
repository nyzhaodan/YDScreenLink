using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ScreenLink.Core.Common;

namespace ScreenLink.Core.Discovery;

/// <summary>局域网内发现到的一台设备。</summary>
public sealed class PeerDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public IPAddress Address { get; set; } = IPAddress.None;
    public int Port { get; set; }
    public string Platform { get; set; } = "unknown";
    public string[] Codecs { get; set; } = Array.Empty<string>();
    public int MaxWidth { get; set; } = 1920;
    public int MaxHeight { get; set; } = 1080;
    public bool CanSend { get; set; }
    public bool CanReceive { get; set; }
    public DateTime LastSeen { get; set; }
    public bool IsSelf { get; set; }
    public int RttMs { get; set; } = -1;

    public string DisplayName => IsSelf ? $"{Name}（本机）" : Name;
    public string Summary => $"{Address} · {Platform} · {string.Join("/", Codecs)}";
}

/// <summary>
/// 局域网设备发现：UDP 广播心跳 + 被动监听。
/// 每台在线设备每 2 秒广播一次自己的信息，收不到 10 秒视为离线。
/// </summary>
public sealed class DiscoveryService : IDisposable
{
    public const int DiscoveryPort = 47802;
    private const string ProtocolTag = "SCREENLINK1";
    private const int HeartbeatMs = 2000;
    private const int ExpireMs = 30000;

    private UdpClient? _listener;
    private CancellationTokenSource? _cts;
    private Task? _rxTask;
    private Task? _txTask;

    private readonly Dictionary<string, PeerDevice> _peers = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    private string _myName = Environment.MachineName;
    private string _myPlatform = "windows";
    private int _myPort = 47800;
    private string[] _myCodecs = { "hevc", "h264" };
    private bool _myCanSend = true;
    private bool _myCanReceive = true;

    /// <summary>
    /// 稳定 ID：由机器名 + 主网卡 MAC 算出来，重启程序也不会变。
    /// 以前用 Guid 每次启动都换，对方列表里就会堆出一堆重复设备。
    /// </summary>
    public string SelfId { get; } = BuildSelfId();

    private static string BuildSelfId()
    {
        var seed = Environment.MachineName;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet))
                    continue;
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                var mac = ni.GetPhysicalAddress()?.ToString();
                if (string.IsNullOrWhiteSpace(mac)) continue;
                seed += "|" + mac;
                break;
            }
        }
        catch { }

        // FNV-1a，够用且不依赖加密库
        uint h = 2166136261;
        foreach (char c in seed) { h ^= c; h *= 16777619; }
        return h.ToString("x8");
    }

    /// <summary>发现新设备，或已存在设备的信息/地址发生变化。</summary>
    public event Action<PeerDevice>? PeerSeen;
    /// <summary>设备超过 10 秒没有心跳。</summary>
    public event Action<PeerDevice>? PeerLost;

    public bool IsRunning => _listener is not null;

    public IReadOnlyList<PeerDevice> Peers
    {
        get { lock (_gate) return _peers.Values.OrderBy(p => p.Name).ToList(); }
    }

    // ------------------------------------------------------------------
    public void Start(string name, int servicePort, string platform, string[] codecs,
                      bool canSend = true, bool canReceive = true)
    {
        if (_listener is not null) return;

        _myName = string.IsNullOrWhiteSpace(name) ? Environment.MachineName : name.Trim();
        _myPort = servicePort;
        _myPlatform = platform;
        _myCodecs = codecs.Length > 0 ? codecs : new[] { "hevc", "h264" };
        _myCanSend = canSend;
        _myCanReceive = canReceive;

        var client = new UdpClient(AddressFamily.InterNetwork);
        client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        client.EnableBroadcast = true;
        try { client.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort)); }
        catch (SocketException ex)
        {
            client.Dispose();
            throw new InvalidOperationException(
                $"发现端口 {DiscoveryPort} 被占用，可能已经开着一个 ScreenLink。", ex);
        }
        _listener = client;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _rxTask = Task.Run(() => ReceiveLoopAsync(client, ct));
        _txTask = Task.Run(() => BroadcastLoopAsync(ct));
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Dispose(); } catch { }
        _listener = null;
        try { _rxTask?.Wait(300); } catch { }
        try { _txTask?.Wait(300); } catch { }
        _rxTask = null; _txTask = null;
        _cts?.Dispose(); _cts = null;
    }

    // ------------------------------------------------------------------
    /// <summary>
    /// 主动扫描本网段 47800 端口。
    /// 这条路径是电脑主动往外连（出站），不受 Windows 入站防火墙限制，
    /// 因此在广播被拦、或对方处于不同子网时仍然能发现设备。
    /// 返回本次新发现的设备数。
    /// </summary>
    public async Task<int> ScanSubnetAsync(int timeoutMs = 400, int concurrency = 96,
                                           CancellationToken ct = default)
    {
        List<IPAddress> targets;
        try
        {
            targets = new List<IPAddress>();
            var scanIfaces = NetUtil.GetScanInterfaces();
            if (scanIfaces.Count == 0) scanIfaces = NetUtil.GetIPv4Interfaces();
            foreach (var iface in scanIfaces)
                targets.AddRange(NetUtil.EnumerateSubnet(iface.Address, iface.Mask, 512));
        }
        catch { return 0; }

        var locals = NetUtil.GetLocalIPv4();
        var scanList = targets.Where(t => !locals.Contains(t)).Distinct().ToList();
        if (scanList.Count == 0) return 0;

        int found = 0;
        using var sem = new SemaphoreSlim(concurrency);

        var tasks = scanList.Select(async ip =>
        {
            await sem.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                using var client = new TcpClient();
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connectCts.CancelAfter(timeoutMs);
                    try { await client.ConnectAsync(ip, 47800, connectCts.Token).ConfigureAwait(false); }
                    catch { return; }
                }

                try
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    readCts.CancelAfter(1200);
                    using var stream = client.GetStream();
                    var buf = new byte[2048];
                    int n = await stream.ReadAsync(buf.AsMemory(), readCts.Token).ConfigureAwait(false);
                    if (n <= 0) return;
                    HandlePacket(buf[..n], ip);
                    Interlocked.Increment(ref found);
                }
                catch { }
            }
            finally { sem.Release(); }
        }).ToList();

        try { await Task.WhenAll(tasks).ConfigureAwait(false); }
        catch { }
        return found;
    }

    // ------------------------------------------------------------------
    private async Task BroadcastLoopAsync(CancellationToken ct)
    {
        byte[] payload = BuildPacket();
        var targets = NetUtil.GetBroadcastAddresses();

        while (!ct.IsCancellationRequested)
        {
            using var tx = new UdpClient(AddressFamily.InterNetwork);
            tx.EnableBroadcast = true;
            foreach (var addr in targets)
            {
                try
                {
                    await tx.SendAsync(payload.AsMemory(),
                        new IPEndPoint(addr, DiscoveryPort), ct).ConfigureAwait(false);
                }
                catch { /* 某个网卡不可用属正常 */ }
            }
            try { await Task.Delay(HeartbeatMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    private byte[] BuildPacket()
    {
        var pkt = new DiscoveryPacket
        {
            Tag = ProtocolTag,
            Id = SelfId,
            Name = _myName,
            Port = _myPort,
            Platform = _myPlatform,
            Codecs = _myCodecs,
            CanSend = _myCanSend,
            CanReceive = _myCanReceive
        };
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(pkt));
    }

    private async Task ReceiveLoopAsync(UdpClient client, CancellationToken ct)
    {
        var lastPrune = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try
            {
                r = await client.ReceiveAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }

            HandlePacket(r.Buffer, r.RemoteEndPoint.Address);

            if ((DateTime.UtcNow - lastPrune).TotalMilliseconds > 1000)
            {
                lastPrune = DateTime.UtcNow;
                Prune();
            }
        }
    }

    private void HandlePacket(byte[] buffer, IPAddress from)
    {
        DiscoveryPacket? pkt;
        try { pkt = JsonSerializer.Deserialize<DiscoveryPacket>(buffer); }
        catch { return; }
        if (pkt is null || pkt.Tag != ProtocolTag) return;

        bool isSelf = pkt.Id == SelfId;
        var peer = new PeerDevice
        {
            Id = pkt.Id,
            Name = pkt.Name ?? "未命名",
            Address = from,
            Port = pkt.Port,
            Platform = pkt.Platform ?? "unknown",
            Codecs = pkt.Codecs ?? Array.Empty<string>(),
            CanSend = pkt.CanSend,
            CanReceive = pkt.CanReceive,
            LastSeen = DateTime.UtcNow,
            IsSelf = isSelf
        };

        bool changed;
        lock (_gate)
        {
            if (_peers.TryGetValue(peer.Id, out var old))
            {
                changed = old.Name != peer.Name
                          || !Equals(old.Address, peer.Address)
                          || old.Port != peer.Port
                          || old.Platform != peer.Platform;
                old.Name = peer.Name;
                old.Address = peer.Address;
                old.Port = peer.Port;
                old.Platform = peer.Platform;
                old.Codecs = peer.Codecs;
                old.CanSend = peer.CanSend;
                old.CanReceive = peer.CanReceive;
                old.LastSeen = peer.LastSeen;
                peer = old;
            }
            else
            {
                _peers[peer.Id] = peer;
                changed = true;
            }
        }

        if (changed) SafeRaise(PeerSeen, peer);
    }

    private void Prune()
    {
        List<PeerDevice>? dead = null;
        lock (_gate)
        {
            foreach (var kv in _peers.ToList())
            {
                if ((DateTime.UtcNow - kv.Value.LastSeen).TotalMilliseconds > ExpireMs)
                {
                    (dead ??= new()).Add(kv.Value);
                    _peers.Remove(kv.Key);
                }
            }
        }
        if (dead is not null)
            foreach (var d in dead) SafeRaise(PeerLost, d);
    }

    private static void SafeRaise(Action<PeerDevice>? handler, PeerDevice peer)
    {
        try { handler?.Invoke(peer); } catch { }
    }

    public void Dispose() => Stop();

    private sealed class DiscoveryPacket
    {
        public string Tag { get; set; } = "";
        public string Id { get; set; } = "";
        public string? Name { get; set; }
        public int Port { get; set; }
        public string? Platform { get; set; }
        public string[]? Codecs { get; set; }
        public bool CanSend { get; set; }
        public bool CanReceive { get; set; }
    }
}