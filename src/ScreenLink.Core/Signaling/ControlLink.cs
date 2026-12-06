using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScreenLink.Core.Signaling;

/// <summary>控制口（47800）上跑的一条短命令。</summary>
public sealed class ControlCommand
{
    [JsonPropertyName("Cmd")] public string Cmd { get; set; } = "";
    [JsonPropertyName("From")] public string? From { get; set; }
    [JsonPropertyName("Name")] public string? Name { get; set; }
    [JsonPropertyName("Port")] public int? Port { get; set; }
}

/// <summary>
/// 控制口的发送端。
/// 两台设备之间"只点一边就能连上"就是靠它：
///   play  —— 电脑点投屏，通知对方马上进入接收状态
///   pull  —— 对方点了这台电脑，通知电脑立刻开始推流
///   stop  —— 断开
/// </summary>
public static class ControlLink
{
    public const int Port = 47800;

    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static async Task<bool> SendAsync(IPAddress ip, string cmd,
                                             string? from = null, string? name = null,
                                             int timeoutMs = 1500)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            using var client = new TcpClient { NoDelay = true };
            await client.ConnectAsync(ip, Port, cts.Token).ConfigureAwait(false);

            var payload = JsonSerializer.SerializeToUtf8Bytes(
                new ControlCommand { Cmd = cmd, From = from, Name = name, Port = 47801 }, Json);

            var stream = client.GetStream();
            await stream.WriteAsync(payload, cts.Token).ConfigureAwait(false);
            await stream.FlushAsync(cts.Token).ConfigureAwait(false);
            return true;
        }
        catch { return false; }
    }
}

/// <summary>
/// 控制口的接收端。
/// 同时兼职"被扫描时的应答"：对方只是连上来读一下，就回一条自己的信息，
/// 这样电脑之间即使 UDP 广播被防火墙拦住也能互相发现。
/// </summary>
public sealed class ControlServer : IDisposable
{
    private readonly string _selfId;
    private readonly string _selfName;
    private readonly string _platform;
    private readonly string[] _codecs;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;

    public event Action<ControlCommand, IPAddress>? CommandReceived;

    public ControlServer(string selfId, string selfName, string platform, string[] codecs)
    {
        _selfId = selfId;
        _selfName = selfName;
        _platform = platform;
        _codecs = codecs;
    }

    public bool Start()
    {
        if (_listener is not null) return true;
        try
        {
            var l = new TcpListener(IPAddress.Any, ControlLink.Port);
            l.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            l.Start();
            _listener = l;
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => LoopAsync(l, _cts.Token));
            return true;
        }
        catch { return false; }
    }

    private async Task LoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch { break; }

            _ = Task.Run(() => HandleAsync(client), ct);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        try
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var buf = new byte[2048];

                using var cts = new CancellationTokenSource(500);
                int n = 0;
                try { n = await stream.ReadAsync(buf.AsMemory(), cts.Token).ConfigureAwait(false); }
                catch { }

                if (n > 0)
                {
                    var cmd = TryParse(buf.AsMemory(0, n));
                    if (cmd is not null && !string.IsNullOrEmpty(cmd.Cmd))
                    {
                        try
                        {
                            var ip = (client.Client.RemoteEndPoint as IPEndPoint)?.Address ?? IPAddress.None;
                            CommandReceived?.Invoke(cmd, ip);
                        }
                        catch { }
                        return;
                    }
                }

                // 对方只是连上来问"你是谁"，回一条设备信息
                var again = (client.Client.RemoteEndPoint as IPEndPoint)?.Address;
                var info = BuildInfo();
                await stream.WriteAsync(info, CancellationToken.None).ConfigureAwait(false);
                await stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch { }
    }

    private static ControlCommand? TryParse(ReadOnlyMemory<byte> data)
    {
        try
        {
            var span = data.Span;
            if (span.Length < 5 || span[0] != (byte)'{') return null;
            return JsonSerializer.Deserialize<ControlCommand>(span);
        }
        catch { return null; }
    }

    private byte[] BuildInfo()
    {
        var o = new
        {
            Tag = "SCREENLINK1",
            Id = _selfId,
            Name = _selfName,
            Port = 47801,
            Platform = _platform,
            CanSend = true,
            CanReceive = true,
            Codecs = _codecs
        };
        return Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o));
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
    }
}