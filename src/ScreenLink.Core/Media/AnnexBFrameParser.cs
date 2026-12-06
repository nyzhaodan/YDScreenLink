using ScreenLink.Core.Capability;

namespace ScreenLink.Core.Media;

/// <summary>
/// 从 Annex-B 裸码流（ffmpeg 的 `-f hevc -` / `-f h264 -` 输出）中切出访问单元（一帧）。
///
/// 原理：
///   H.264 的 slice 头第一个字段 first_mb_in_slice 用 ue(v) 编码，值为 0 时首字节最高位为 1。
///   HEVC 的 slice 头第一个字段 first_slice_segment_in_pic_flag 是 1 bit，为 1 表示新图像开始。
///   参数集（SPS/PPS/VPS）不立即归入当前帧，而是挂起到下一帧开头，避免 IDR 前的 SPS 被塞进上一帧。
/// </summary>
public sealed class AnnexBFrameParser
{
    private readonly VideoCodec _codec;
    private byte[] _buf = new byte[256 * 1024];
    private int _len;

    private readonly MemoryStream _au = new(64 * 1024);
    private readonly Queue<(byte[] data, bool key)> _ready = new();
    private bool _auHasVcl;
    private bool _auKey;

    // 缓存的参数集。每个关键帧都重新前置一次，
    // 否则接收端中途接入或解码器重建时会因缺少 SPS/PPS 而报 POC 错误。
    private byte[]? _vps;
    private byte[]? _sps;
    private byte[]? _pps;

    public long FramesEmitted { get; private set; }
    public long KeyFrames { get; private set; }

    public AnnexBFrameParser(VideoCodec codec) => _codec = codec;

    public void Feed(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return;
        if (_len + data.Length > _buf.Length)
        {
            int newSize = _buf.Length;
            while (newSize < _len + data.Length) newSize *= 2;
            Array.Resize(ref _buf, newSize);
        }
        data.CopyTo(_buf.AsSpan(_len));
        _len += data.Length;
        Parse();
    }

    public bool TryGetFrame(out byte[] frame, out bool keyFrame)
    {
        if (_ready.Count > 0)
        {
            var item = _ready.Dequeue();
            frame = item.data;
            keyFrame = item.key;
            return true;
        }
        frame = Array.Empty<byte>();
        keyFrame = false;
        return false;
    }

    /// <summary>流结束时冲掉缓冲区里剩下的最后一个访问单元。</summary>
    public bool Flush(out byte[] frame, out bool keyFrame)
    {
        // 剩余未解析的 NAL 先吃掉
        Parse(drainAll: true);
        EmitAccessUnit();
        return TryGetFrame(out frame, out keyFrame);
    }

    private void Parse(bool drainAll = false)
    {
        int scan = 0;
        while (true)
        {
            int start = FindStartCode(scan, _len);
            if (start < 0)
            {
                // 没有起始码，保留最后 3 字节以防跨包截断
                int keep = Math.Min(_len, 3);
                if (_len > keep)
                {
                    Buffer.BlockCopy(_buf, _len - keep, _buf, 0, keep);
                    _len = keep;
                }
                return;
            }

            int nalStart = start + 3;
            int next = FindStartCode(nalStart, _len);

            if (next < 0)
            {
                if (!drainAll)
                {
                    // 最后一个 NAL 可能不完整，把起始码之前的数据丢掉，保留 NAL 本体
                    ConsumeTo(start);
                    return;
                }
                next = _len; // 流已结束，剩下的都算完整
            }

            HandleNal(new ReadOnlySpan<byte>(_buf, nalStart, next - nalStart));
            ConsumeTo(next);
            scan = 0;

            if (drainAll && _len == 0) return;
        }
    }

    private void ConsumeTo(int next)
    {
        if (next >= _len) { _len = 0; return; }
        Buffer.BlockCopy(_buf, next, _buf, 0, _len - next);
        _len -= next;
    }

    private int FindStartCode(int from, int to)
    {
        for (int i = from; i + 2 < to; i++)
            if (_buf[i] == 0 && _buf[i + 1] == 0 && _buf[i + 2] == 1) return i;
        return -1;
    }

    private void HandleNal(ReadOnlySpan<byte> nal)
    {
        if (nal.Length == 0) return;

        bool isVcl, isParamSet, isFirstSlice, isKey;
        int paramKind = 0; // 1=VPS 2=SPS 3=PPS

        if (_codec == VideoCodec.Hevc)
        {
            if (nal.Length < 2) return;
            int type = (nal[0] >> 1) & 0x3F;
            isVcl = type <= 31;
            isParamSet = type == 32 || type == 33 || type == 34; // VPS / SPS / PPS
            paramKind = type == 32 ? 1 : type == 33 ? 2 : type == 34 ? 3 : 0;
            isFirstSlice = isVcl && nal.Length > 2 && (nal[2] & 0x80) != 0;
            isKey = type >= 16 && type <= 21; // BLA / IDR / CRA
        }
        else
        {
            int type = nal[0] & 0x1F;
            isVcl = type == 1 || type == 2 || type == 5;
            isParamSet = type == 7 || type == 8; // SPS / PPS
            paramKind = type == 7 ? 2 : type == 8 ? 3 : 0;
            isFirstSlice = isVcl && nal.Length > 1 && (nal[1] & 0x80) != 0;
            isKey = type == 5; // IDR
        }

        if (isVcl)
        {
            if (isFirstSlice && _auHasVcl)
                EmitAccessUnit();

            if (!_auHasVcl && isKey)
            {
                // 关键帧前置缓存的参数集，保证接收端随时能重建解码器
                if (_vps is not null) WriteNal(_vps);
                if (_sps is not null) WriteNal(_sps);
                if (_pps is not null) WriteNal(_pps);
            }

            WriteNal(nal);
            _auHasVcl = true;
            if (isKey) _auKey = true;
        }
        else if (isParamSet)
        {
            var copy = nal.ToArray();
            if (paramKind == 1) _vps = copy;
            else if (paramKind == 2) _sps = copy;
            else if (paramKind == 3) _pps = copy;
        }
        else
        {
            // SEI / AUD 等辅助 NAL：属于当前访问单元，直接累积
            WriteNal(nal);
        }
    }

    private void WriteNal(ReadOnlySpan<byte> nal)
    {
        // 统一写成 4 字节起始码，兼容性最好
        _au.WriteByte(0);
        _au.WriteByte(0);
        _au.WriteByte(0);
        _au.WriteByte(1);
        _au.Write(nal);
    }

    private void EmitAccessUnit()
    {
        if (!_auHasVcl || _au.Length == 0) { _au.SetLength(0); _auHasVcl = false; _auKey = false; return; }

        var data = _au.ToArray();
        _ready.Enqueue((data, _auKey));
        FramesEmitted++;
        if (_auKey) KeyFrames++;

        _au.SetLength(0);
        _auHasVcl = false;
        _auKey = false;
    }
}