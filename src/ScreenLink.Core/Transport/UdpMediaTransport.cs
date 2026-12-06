using System.Net;
using System.Net.Sockets;
using ScreenLink.Core.Protocol;

namespace ScreenLink.Core.Transport;

/// <summary>UDP 媒体通道发送端。含 200ms 重传缓冲，用于响应 NACK。</summary>
public sealed class UdpMediaSender : IDisposable
{
    private const int HistoryWindowMs = 200;

    private readonly Socket _socket;
    private readonly IPEndPoint _remote;
    private readonly Dictionary<uint, HistoryEntry> _history = new();
    private readonly Queue<uint> _order = new();
    private readonly object _lock = new();
    private bool _disposed;

    private readonly struct HistoryEntry
    {
        public readonly byte[] Data;
        public readonly long Ticks;
        public HistoryEntry(byte[] data, long ticks) { Data = data; Ticks = ticks; }
    }

    public long DatagramsSent { get; private set; }
    public long BytesSent { get; private set; }
    public long Retransmits { get; private set; }
    public IPEndPoint Remote => _remote;

    public UdpMediaSender(IPAddress remoteAddress, int remotePort)
    {
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _socket.SendBufferSize = 4 * 1024 * 1024;
        _socket.Bind(new IPEndPoint(IPAddress.Any, 0));
        _remote = new IPEndPoint(remoteAddress, remotePort);
    }

    public void Send(ReadOnlySpan<byte> datagram)
    {
        if (_disposed) return;
        try
        {
            _socket.SendTo(datagram, SocketFlags.None, _remote);
            DatagramsSent++;
            BytesSent += datagram.Length;

            if (MediaHeader.TryParse(datagram, out var header) && header.PacketType == PacketType.Video)
                Remember(header.Sequence, datagram.ToArray());
        }
        catch (SocketException)
        {
            // 网络瞬间不可用，丢掉本包即可，上层靠 FEC / 下一帧恢复
        }
    }

    private void Remember(uint seq, byte[] data)
    {
        long now = Environment.TickCount64;
        lock (_lock)
        {
            if (_history.Count > 2048) Cleanup(now);
            _history[seq] = new HistoryEntry(data, now);
            _order.Enqueue(seq);
        }
    }

    private void Cleanup(long now)
    {
        while (_order.Count > 0)
        {
            uint seq = _order.Peek();
            if (!_history.TryGetValue(seq, out var e)) { _order.Dequeue(); continue; }
            if (now - e.Ticks > HistoryWindowMs) { _history.Remove(seq); _order.Dequeue(); }
            else break;
        }
    }

    /// <summary>收到对端 NACK 后重传窗口内的包。</summary>
    public int HandleNack(IReadOnlyList<uint> sequences)
    {
        if (_disposed || sequences.Count == 0) return 0;
        int resent = 0;
        long now = Environment.TickCount64;
        lock (_lock)
        {
            foreach (var seq in sequences)
            {
                if (_history.TryGetValue(seq, out var e) && now - e.Ticks <= HistoryWindowMs)
                {
                    try
                    {
                        _socket.SendTo(e.Data, SocketFlags.None, _remote);
                        resent++;
                        Retransmits++;
                    }
                    catch (SocketException) { }
                }
            }
        }
        return resent;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _socket.Dispose();
    }
}

/// <summary>UDP 媒体通道接收端。异步收包并回调。</summary>
public sealed class UdpMediaReceiver : IDisposable
{
    private readonly Socket _socket;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private bool _disposed;

    /// <summary>每收到一个数据报触发。参数为数据报内容与来源端点。</summary>
    public event Action<byte[], IPEndPoint>? DatagramReceived;

    public long DatagramsReceived { get; private set; }
    public long BytesReceived { get; private set; }
    public int LocalPort => ((IPEndPoint)_socket.LocalEndPoint!).Port;

    public UdpMediaReceiver(int port = 0)
    {
        _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _socket.ReceiveBufferSize = 8 * 1024 * 1024;
        _socket.Bind(new IPEndPoint(IPAddress.Any, port));
    }

    public void Start()
    {
        if (_loop is not null) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        var buffer = new byte[2048];
        EndPoint anyEp = new IPEndPoint(IPAddress.Any, 0);
        while (!token.IsCancellationRequested)
        {
            try
            {
                var result = await _socket.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None, anyEp, token)
                    .ConfigureAwait(false);
                if (result.ReceivedBytes <= 0) continue;

                DatagramsReceived++;
                BytesReceived += result.ReceivedBytes;

                var copy = new byte[result.ReceivedBytes];
                Buffer.BlockCopy(buffer, 0, copy, 0, result.ReceivedBytes);
                DatagramReceived?.Invoke(copy, (IPEndPoint)result.RemoteEndPoint);
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { await Task.Delay(1, token).ConfigureAwait(false); }
        }
    }

    /// <summary>向对端回送 NACK（缺失包序号列表）。</summary>
    public void SendNack(IPEndPoint remote, IReadOnlyList<uint> sequences)
    {
        if (_disposed || sequences.Count == 0) return;
        int count = Math.Min(sequences.Count, 32);
        var buf = new byte[ProtocolConstants.HeaderSize + count * 4];
        var header = new MediaHeader
        {
            Magic = ProtocolConstants.Magic,
            Type = (byte)PacketType.Nack,
            Flags = 0,
            Stream = 0,
            Sequence = 0,
            PtsUs = 0,
            FrameId = 0,
            PayloadLength = (ushort)(count * 4),
            FecGroup = 0
        };
        header.WriteTo(buf);
        for (int i = 0; i < count; i++)
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(ProtocolConstants.HeaderSize + i * 4), sequences[i]);
        try { _socket.SendTo(buf, SocketFlags.None, remote); }
        catch (SocketException) { }
    }

    /// <summary>解析收到的 NACK 包，返回请求重传的序号列表。</summary>
    public static bool TryParseNack(byte[] datagram, out List<uint> sequences)
    {
        sequences = new List<uint>();
        if (!MediaHeader.TryParse(datagram, out var header)) return false;
        if (header.PacketType != PacketType.Nack) return false;
        int count = header.PayloadLength / 4;
        for (int i = 0; i < count; i++)
            sequences.Add(System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
                datagram.AsSpan(ProtocolConstants.HeaderSize + i * 4)));
        return true;
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _loop?.Wait(500); } catch { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _socket.Dispose();
        _cts?.Dispose();
    }
}