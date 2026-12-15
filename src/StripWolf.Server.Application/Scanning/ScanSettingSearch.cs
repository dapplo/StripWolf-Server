namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Chooses which scan settings a scan test measures next, from what it measured so far (docs/scan-speed.md, "How a test chooses").
/// Nothing is guessed from the hardware: every step changes one setting and goes on only while the change makes the sample at least
/// <see cref="MinGain"/> faster than the best of the step so far, so a disk that does not get faster with more parallel reads stops
/// the step at once.
/// <list type="number">
/// <item>The current settings (the baseline).</item>
/// <item>Disk reads: 1, 2, 4, 8 and 16 books read at once, each by its own worker (no other workers), while each is faster.</item>
/// <item>Workers: with the best number of disk reads, 2, 4 and 8 times as many workers (the others analyze books already read and
/// make covers while the disk reads), while each is faster.</item>
/// <item>Read size: 4 and 16 times larger reads while faster; when the first larger one is not faster, 4 and 16 times smaller.</item>
/// </list>
/// Settings measured once are not run again: their result is reused (the current settings are often one of the steps). The
/// recommendation is the outcome of the last step, unless it is not <see cref="MinGain"/> faster than the current settings: then the
/// current settings stay.
/// </summary>
public sealed class ScanSettingSearch
{
    /// <summary>A change counts when it is this much faster (smaller differences are within what runs differ anyway)</summary>
    public const double MinGain = ScanTest.MinGainPercent / 100.0;

    private static readonly int[] DiskReadSteps = [1, 2, 4, 8, ScanSettings.MaxWorkers];
    private static readonly int[] Factors = [4, 16];

    private readonly List<Measured> _measured = [];
    private Stage _stage = Stage.Current;
    private int _index;
    private Measured? _best;
    private bool _smaller;

    /// <summary>A search starting from the settings the library uses now</summary>
    public ScanSettingSearch(ScanSettings current)
    {
        Current = current;
    }

    /// <summary>The settings the library uses now</summary>
    public ScanSettings Current { get; }

    /// <summary>The measurements so far, in order</summary>
    public IReadOnlyList<Measured> Measurements => _measured;

    /// <summary>
    /// The next settings to measure and the step that tries them (<see cref="ScanTestSteps"/>), or null when the search is over.
    /// Call <see cref="Record"/> with the result before asking again. Settings measured before come back through
    /// <see cref="TryReuse"/> first.
    /// </summary>
    public (string Step, ScanSettings Settings)? Next()
    {
        while (true)
        {
            switch (_stage)
            {
                case Stage.Current:
                    return (ScanTestSteps.Current, Current);
                case Stage.DiskReads:
                    if (_index < DiskReadSteps.Length)
                    {
                        var reads = DiskReadSteps[_index];
                        return (ScanTestSteps.DiskReads, new ScanSettings(reads, 0, Current.ReadKilobytes));
                    }
                    Advance(Stage.Workers);
                    continue;
                case Stage.Workers:
                {
                    var best = _best!.Settings;
                    var reads = best.EffectiveDiskReads;
                    var workers = reads * (1 << (_index + 1));
                    if (workers <= ScanSettings.MaxWorkers)
                    {
                        return (ScanTestSteps.Workers, new ScanSettings(workers, reads, best.ReadKilobytes));
                    }
                    Advance(Stage.ReadSize);
                    continue;
                }
                case Stage.ReadSize:
                {
                    var best = _best!.Settings;
                    if (_index < Factors.Length)
                    {
                        var size = _smaller ? StartReadKilobytes / Factors[_index] : StartReadKilobytes * Factors[_index];
                        if (size is >= ScanSettings.MinReadKilobytes and <= ScanSettings.MaxReadKilobytes)
                        {
                            return (ScanTestSteps.ReadSize, best with { ReadKilobytes = size });
                        }
                    }
                    if (!_smaller && _index == 0)
                    {
                        // the first larger size was out of range: try smaller ones
                        _smaller = true;
                        continue;
                    }
                    _stage = Stage.Done;
                    continue;
                }
                default:
                    return null;
            }
        }
    }

    /// <summary>The measurement of settings that work the same as <paramref name="settings"/>, when there is one</summary>
    public Measured? TryReuse(ScanSettings settings) => _measured.FirstOrDefault(measured => SameEffect(measured.Settings, settings));

    /// <summary>Records the result of the settings <see cref="Next"/> returned (bytes per second of the sample)</summary>
    public void Record(ScanSettings settings, double bytesPerSecond)
    {
        var measured = new Measured(settings, bytesPerSecond);
        if (TryReuse(settings) is null)
        {
            _measured.Add(measured);
        }
        switch (_stage)
        {
            case Stage.Current:
                Advance(Stage.DiskReads);
                break;
            case Stage.DiskReads:
                if (_index == 0)
                {
                    _best = measured;
                    _index++;
                }
                else if (Improves(measured))
                {
                    _best = measured;
                    _index++;
                }
                else
                {
                    Advance(Stage.Workers);
                }
                break;
            case Stage.Workers:
                if (Improves(measured))
                {
                    _best = measured;
                    _index++;
                }
                else
                {
                    Advance(Stage.ReadSize);
                }
                break;
            case Stage.ReadSize:
                if (Improves(measured))
                {
                    _best = measured;
                    _index++;
                }
                else if (!_smaller && _index == 0)
                {
                    // larger reads were not faster: smaller ones may be
                    _smaller = true;
                }
                else
                {
                    _stage = Stage.Done;
                }
                break;
        }
    }

    /// <summary>The search is over</summary>
    public bool Done => _stage == Stage.Done;

    /// <summary>
    /// What the search recommends once <see cref="Done"/>: the outcome of the last step when it is at least <see cref="MinGain"/>
    /// faster than the current settings, else the current settings; and how much faster it was in percent
    /// </summary>
    public (ScanSettings Settings, double GainPercent) Recommendation()
    {
        var current = TryReuse(Current);
        if (_best is null || current is null || current.BytesPerSecond <= 0 || SameEffect(_best.Settings, Current)
            || _best.BytesPerSecond < current.BytesPerSecond * (1 + MinGain))
        {
            return (Current, 0);
        }
        return (_best.Settings, Math.Round((_best.BytesPerSecond / current.BytesPerSecond - 1) * 100, 1));
    }

    private int StartReadKilobytes => Current.ReadKilobytes;

    private bool Improves(Measured measured) => measured.BytesPerSecond >= _best!.BytesPerSecond * (1 + MinGain);

    private void Advance(Stage stage)
    {
        _stage = stage;
        _index = 0;
    }

    /// <summary>Two settings do the same: the same workers, reads in flight and read size</summary>
    public static bool SameEffect(ScanSettings a, ScanSettings b) =>
        a.Workers == b.Workers && a.EffectiveDiskReads == b.EffectiveDiskReads && a.ReadKilobytes == b.ReadKilobytes;

    /// <summary>A measured setting</summary>
    public sealed record Measured(ScanSettings Settings, double BytesPerSecond);

    private enum Stage
    {
        Current,
        DiskReads,
        Workers,
        ReadSize,
        Done,
    }
}
