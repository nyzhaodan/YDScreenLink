using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Serialization;
using ScreenLink.Core.Capability;
using ScreenLink.Core.Protocol;

namespace ScreenLink.Core.Signaling;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SignalType
{
    Hello,
    HelloAck,
    Setup,
    SetupAck,
    SetParam,
    StatsReport,
    Input,
    Ping,
    Pong,
    Stop
}

/// <summary>
/// 控制通道消息。所有字段按消息类型可选，未使用的为 null。
/// 对应方案 §3.2 握手协议。
/// </summary>
public sealed class SignalMessage
{
    [JsonPropertyName("type")] public SignalType Type { get; set; }
    [JsonPropertyName("proto_ver")] public int ProtoVer { get; set; } = ProtocolConstants.Version;
    [JsonPropertyName("device_id")] public string? DeviceId { get; set; }
    [JsonPropertyName("device_name")] public string? DeviceName { get; set; }
    [JsonPropertyName("os")] public string? Os { get; set; }
    [JsonPropertyName("cap")] public DeviceCapability? Cap { get; set; }
    [JsonPropertyName("session_id")] public string? SessionId { get; set; }
    [JsonPropertyName("udp_port")] public int? UdpPort { get; set; }
    [JsonPropertyName("config")] public StreamConfig? Config { get; set; }
    [JsonPropertyName("bitrate_mbps")] public double? BitrateMbps { get; set; }
    [JsonPropertyName("loss_rate")] public double? LossRate { get; set; }
    [JsonPropertyName("rtt_ms")] public double? RttMs { get; set; }
    [JsonPropertyName("rtt_trend_ms")] public double? RttTrendMs { get; set; }
    [JsonPropertyName("late_ratio")] public double? LateRatio { get; set; }
    [JsonPropertyName("ok")] public bool? Ok { get; set; }
    [JsonPropertyName("reason")] public string? Reason { get; set; }
    [JsonPropertyName("input")] public InputEvent? Input { get; set; }
}

/// <summary>输入事件。坐标为 0.0~1.0 归一化值。</summary>
public sealed class InputEvent
{
    [JsonPropertyName("kind")] public string Kind { get; set; } = "";
    [JsonPropertyName("x")] public double X { get; set; }
    [JsonPropertyName("y")] public double Y { get; set; }
    [JsonPropertyName("button")] public string? Button { get; set; }
    [JsonPropertyName("down")] public bool Down { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("dx")] public int Dx { get; set; }
    [JsonPropertyName("dy")] public int Dy { get; set; }
}

/// <summary>
/// 控制通道：4 字节长度前缀 + UTF-8 JSON。
/// </summary>
public sealed class SignalChannel : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public SignalChannel(Stream stream) => _stream = stream;

    public static SignalChannel Connect(IPAddress address, int port, int timeoutMs = 5000)
    {
        var client = new TcpClient { NoDelay = true };
        if (!client.ConnectAsync(address, port).Wait(timeoutMs))
            throw new TimeoutException($"连接 {address}:{port} 超时");
        client.ReceiveTimeout = 0;
        return new SignalChannel(client.GetStream());
    }

    public static async Task<SignalChannel> ConnectAsync(IPAddress address, int port, CancellationToken ct = default)
    {
        var client = new TcpClient { NoDelay = true };
        await client.ConnectAsync(address, port, ct).ConfigureAwait(false);
        return new SignalChannel(client.GetStream());
    }

    public async Task SendAsync(SignalMessage message, CancellationToken ct = default)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        var buffer = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, payload.Length);
        Buffer.BlockCopy(payload, 0, buffer, 4, payload.Length);

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(buffer, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<SignalMessage?> ReceiveAsync(CancellationToken ct = default)
    {
        var lenBuf = new byte[4];
        if (!await ReadExactAsync(lenBuf, ct).ConfigureAwait(false)) return null;
        int len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (len <= 0 || len > 4 * 1024 * 1024) throw new InvalidDataException($"非法的消息长度 {len}");

        var payload = new byte[len];
        if (!await ReadExactAsync(payload, ct).ConfigureAwait(false)) return null;
        return JsonSerializer.Deserialize<SignalMessage>(payload, JsonOptions);
    }

    private async Task<bool> ReadExactAsync(byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int n = await _stream.ReadAsync(buffer.AsMemory(offset), ct).ConfigureAwait(false);
            if (n == 0) return false;
            offset += n;
        }
        return true;
    }

    public void Dispose() => _stream.Dispose();
}