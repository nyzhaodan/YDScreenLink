using System.Diagnostics;

namespace ScreenLink.Core.Media;

/// <summary>定位 ffmpeg 并探测硬件编码器能力。</summary>
public static class FfmpegLocator
{
    private static string? _cached;
    private static HashSet<string>? _encoders;

    public static string? FindFfmpeg()
    {
        if (_cached is not null) return _cached;

        var candidates = new List<string>();
        string? env = Environment.GetEnvironmentVariable("SCREENLINK_FFMPEG");
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(env);

        // 绿色单文件版：ffmpeg 内嵌在程序里，首次运行释放到本地缓存目录
        string? embedded = TryExtractEmbedded();
        if (embedded is not null) candidates.Add(embedded);

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe"));

        // PATH 中查找
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { candidates.Add(Path.Combine(dir.Trim(), "ffmpeg.exe")); } catch { }
        }

        // winget 默认安装位置
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var wingetPkgs = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wingetPkgs))
            {
                foreach (var ff in Directory.EnumerateFiles(wingetPkgs, "ffmpeg.exe", SearchOption.AllDirectories))
                    candidates.Add(ff);
            }
        }
        catch { }

        foreach (var c in candidates)
        {
            if (string.IsNullOrWhiteSpace(c)) continue;
            try { if (File.Exists(c)) { _cached = c; return c; } } catch { }
        }
        return null;
    }

    /// <summary>
    /// 绿色版把 ffmpeg.exe 打进程序资源。第一次运行时释放到
    /// %LOCALAPPDATA%\YDScreenLink\ffmpeg.exe，之后直接用缓存。
    /// 普通安装版没有内嵌资源，这里直接返回 null。
    /// </summary>
    private static string? TryExtractEmbedded()
    {
        try
        {
            var asm = typeof(FfmpegLocator).Assembly;
            if (asm.GetManifestResourceInfo("ffmpeg.exe") is null) return null;

            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "YDScreenLink");
            string target = Path.Combine(dir, "ffmpeg.exe");

            // 缓存有效（大小对得上）就不再重复释放
            if (File.Exists(target) && new FileInfo(target).Length > 1_000_000)
                return target;

            Directory.CreateDirectory(dir);
            string tmp = target + ".tmp";
            using (var src = asm.GetManifestResourceStream("ffmpeg.exe"))
            {
                if (src is null) return null;
                using var dst = File.Create(tmp);
                src.CopyTo(dst);
            }
            if (File.Exists(target)) File.Delete(target);
            File.Move(tmp, target);
            return target;
        }
        catch { return null; }
    }

    /// <summary>获取 ffmpeg 支持的编码器名称集合（含硬件）。结果缓存。</summary>
    public static HashSet<string> GetEncoders(string ffmpegPath)
    {
        if (_encoders is not null) return _encoders;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var psi = new ProcessStartInfo(ffmpegPath, "-hide_banner -encoders")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            foreach (var line in output.Split('\n'))
            {
                // 形如 " V....D hevc_qsv              HEVC (Intel Quick Sync Video)"
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && parts[0].Length == 6 && (parts[0][0] == 'V' || parts[0][0] == 'A'))
                    set.Add(parts[1]);
            }
        }
        catch { }
        _encoders = set;
        return set;
    }

    /// <summary>
    /// 按优先级挑硬件编码器。返回 (ffmpeg 编码器名, 对应协议编码类型)。
    /// 优先 HEVC 硬编，其次 H.264 硬编，最后软件兜底。
    /// </summary>
    public static (string encoder, Capability.VideoCodec codec, bool hardware) PickBestEncoder(
        string ffmpegPath, string preferCodec = "hevc")
    {
        var encs = GetEncoders(ffmpegPath);

        var hevcCandidates = new[] { "hevc_qsv", "hevc_nvenc", "hevc_amf", "hevc_vaapi", "hevc_videotoolbox" };
        var h264Candidates = new[] { "h264_qsv", "h264_nvenc", "h264_amf", "h264_vaapi", "h264_videotoolbox" };
        var av1Candidates = new[] { "av1_qsv", "av1_nvenc", "av1_amf" };

        bool preferHevc = preferCodec.Equals("hevc", StringComparison.OrdinalIgnoreCase);
        bool preferAv1 = preferCodec.Equals("av1", StringComparison.OrdinalIgnoreCase);

        if (preferAv1)
            foreach (var c in av1Candidates)
                if (encs.Contains(c)) return (c, Capability.VideoCodec.Av1, true);

        if (preferHevc)
            foreach (var c in hevcCandidates)
                if (encs.Contains(c)) return (c, Capability.VideoCodec.Hevc, true);

        foreach (var c in h264Candidates)
            if (encs.Contains(c)) return (c, Capability.VideoCodec.H264, true);

        if (!preferHevc)
            foreach (var c in hevcCandidates)
                if (encs.Contains(c)) return (c, Capability.VideoCodec.Hevc, true);

        return ("libx264", Capability.VideoCodec.H264, false);
    }
}