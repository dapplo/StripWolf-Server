namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// Keeps the server at or below a share of the processors (<c>StripWolf:CpuLimitPercent</c>) by letting background work rest
/// (docs/architecture.md, "Processor limit"). A budget of processor time fills up at the allowed rate (80 % of four processors: 3.2
/// seconds per second) and everything the process uses is taken from it. While it is overdrawn, the next piece of background work waits
/// (<see cref="Rest"/>, asked by the <see cref="BackgroundThreads"/> and the PDFium thread before each piece).
/// <para>
/// The whole process is measured, not the background threads alone: ImageSharp and the OCR spread their work over other threads, and
/// background work makes room for what readers use. Only background work ever waits. What was used before a piece starts counts, so a
/// long piece runs through and is paid for after it; a debt is never larger than <see cref="MaxRest"/> of rest.
/// </para>
/// </summary>
public sealed class CpuLimiter
{
    /// <summary>The lowest limit: below it background work would hardly get anywhere</summary>
    public const int MinPercent = 10;

    /// <summary>The longest rest a debt can cost, and the longest a piece of work waits (busy readers must not stop background work for good)</summary>
    public static readonly TimeSpan MaxRest = BackgroundThreads.MaxRest;

    /// <summary>How much unused time is saved up: a short burst after a quiet moment runs at full speed</summary>
    private static readonly TimeSpan Burst = TimeSpan.FromSeconds(1);

    private readonly StripWolfOptions _options;
    private readonly TimeProvider _clock;
    private readonly Func<TimeSpan> _used;
    private readonly int _processors;
    private readonly object _lock = new();
    private bool _measuring;
    private long _lastTime;
    private TimeSpan _lastUsed;

    /// <summary>Processor seconds that may be used now; negative: overdrawn</summary>
    private double _budget;

    /// <param name="options">Read every time, so a changed setting counts at once</param>
    /// <param name="clock">The time (tests)</param>
    /// <param name="used">Processor time used so far (tests); null: this process's</param>
    /// <param name="processors">Processors the share is of (tests); 0: those the process may use</param>
    public CpuLimiter(StripWolfOptions options, TimeProvider? clock = null, Func<TimeSpan>? used = null, int processors = 0)
    {
        _options = options;
        _clock = clock ?? TimeProvider.System;
        _used = used ?? (static () => Environment.CpuUsage.TotalTime);
        _processors = processors > 0 ? processors : Environment.ProcessorCount;
    }

    /// <summary>
    /// Measures what was used since the last call and returns how long background work has to rest until the budget is no longer
    /// overdrawn if nothing else runs meanwhile; zero: it may start. Always zero without a limit.
    /// </summary>
    public TimeSpan Rest()
    {
        var percent = _options.CpuLimitPercent;
        lock (_lock)
        {
            if (percent is <= 0 or >= 100)
            {
                _measuring = false;
                return TimeSpan.Zero;
            }
            var rate = Math.Max(MinPercent, percent) / 100.0 * _processors;
            var now = _clock.GetTimestamp();
            var used = _used();
            if (_measuring)
            {
                _budget += (_clock.GetElapsedTime(_lastTime, now).TotalSeconds * rate) - (used - _lastUsed).TotalSeconds;
                _budget = Math.Clamp(_budget, -MaxRest.TotalSeconds * rate, Burst.TotalSeconds * rate);
            }
            else
            {
                _measuring = true;
                _budget = 0;
            }
            _lastTime = now;
            _lastUsed = used;
            return _budget >= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(-_budget / rate);
        }
    }
}
