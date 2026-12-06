namespace ScreenLink.Core.Transport;

/// <summary>接收端周期性回传的网络质量报告，对应方案 §3.6。</summary>
public readonly struct NetworkReport
{
    /// <summary>周期内丢包率 0.0 ~ 1.0。</summary>
    public double LossRate { get; init; }
    /// <summary>往返延迟均值（毫秒）。</summary>
    public double RttMs { get; init; }
    /// <summary>RTT 变化趋势，正值表示排队时延在上升（毫秒/周期）。</summary>
    public double RttTrendMs { get; init; }
    /// <summary>晚于解码截止时间到达的帧比例。</summary>
    public double LateFrameRatio { get; init; }

    public override string ToString() =>
        $"loss={LossRate:P1} rtt={RttMs:F1}ms trend={RttTrendMs:F2} late={LateFrameRatio:P1}";
}

/// <summary>
/// 码率控制器。双阈值模型：丢包率 + RTT 趋势。
/// 下降快（×0.85）、上升慢（连续多个好周期 ×1.05），避免震荡。
/// </summary>
public sealed class RateController
{
    private readonly double _minMbps;
    private readonly double _maxMbps;
    private double _targetMbps;
    private int _goodStreak;

    /// <summary>上升需要连续的好周期数量。</summary>
    public int ClimbStreakRequired { get; init; } = 10;

    public double TargetMbps => _targetMbps;
    public double MinMbps => _minMbps;
    public double MaxMbps => _maxMbps;

    public RateController(double initialMbps, double minMbps = 2.0, double maxMbps = 200.0)
    {
        _minMbps = minMbps;
        _maxMbps = maxMbps;
        _targetMbps = Math.Clamp(initialMbps, minMbps, maxMbps);
    }

    /// <summary>喂入一份报告，返回目标码率是否发生变化。</summary>
    public bool Update(in NetworkReport report)
    {
        double before = _targetMbps;

        if (report.LossRate > 0.02 || report.LateFrameRatio > 0.05)
        {
            _targetMbps *= 0.85;
            _goodStreak = 0;
        }
        else if (report.RttTrendMs > 0.5)
        {
            _targetMbps *= 0.92;
            _goodStreak = 0;
        }
        else if (report.LossRate < 0.005 && report.RttTrendMs <= 0.0)
        {
            _goodStreak++;
            if (_goodStreak >= ClimbStreakRequired)
            {
                _targetMbps *= 1.05;
                _goodStreak = 0;
            }
        }
        else
        {
            _goodStreak = 0;
        }

        _targetMbps = Math.Clamp(_targetMbps, _minMbps, _maxMbps);
        return Math.Abs(_targetMbps - before) > 1e-6;
    }

    /// <summary>外部强制设定（用户手动选画质档位时调用）。</summary>
    public void Force(double mbps) => _targetMbps = Math.Clamp(mbps, _minMbps, _maxMbps);

    public void Reset(double mbps) => _targetMbps = Math.Clamp(mbps, _minMbps, _maxMbps);
}