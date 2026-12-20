namespace StripWolf.Server.Application.Identification;

/// <summary>What an identification test measures and what it recommends from the runs (<see cref="IdentificationTestService"/>)</summary>
public static class IdentificationTestPlan
{
    /// <summary>
    /// The speeds to measure on a machine with <paramref name="processors"/> processors, slowest first: every speed that searches
    /// another number of books at the same time (on two processors quiet and balanced are the same; the quieter name stands for both)
    /// </summary>
    public static IReadOnlyList<(string Speed, int Workers)> Levels(int processors)
    {
        var levels = new List<(string Speed, int Workers)>();
        foreach (var speed in IdentificationSpeeds.All)
        {
            var workers = IdentificationWorkers.For(speed, processors);
            if (levels.TrueForAll(level => level.Workers != workers))
            {
                levels.Add((speed, workers));
            }
        }
        return levels;
    }

    /// <summary>
    /// The slowest of the runs without read-ahead that is within <see cref="IdentificationTest.MinGainPercent"/> % of the fastest:
    /// the speed worth its processors and memory. Null when nothing was measured.
    /// </summary>
    public static IdentificationTestRun? Choose(IEnumerable<IdentificationTestRun> runs)
    {
        var plain = runs.Where(run => !run.ReadAhead && run.BooksPerMinute is > 0).OrderBy(run => run.Workers).ToList();
        if (plain.Count == 0)
        {
            return null;
        }
        var best = plain.Max(run => run.BooksPerMinute!.Value);
        return plain.First(run => run.BooksPerMinute!.Value * (1 + IdentificationTest.MinGainPercent / 100.0) >= best);
    }

    /// <summary>
    /// The recommendation: the speed of <see cref="Choose"/>, read-ahead when the run with it was at least
    /// <see cref="IdentificationTest.MinGainPercent"/> % faster than the same speed without, and how much faster that is than the
    /// current settings in percent (0 when it is not faster, or the current settings were not measured). Null when nothing was measured.
    /// </summary>
    public static (string Speed, bool ReadAhead, double GainPercent)? Recommend(IReadOnlyList<IdentificationTestRun> runs, string currentSpeed, bool currentReadAhead,
        int processors)
    {
        if (Choose(runs) is not { } chosen)
        {
            return null;
        }
        var ahead = runs.LastOrDefault(run => run.ReadAhead && run.Workers == chosen.Workers && run.BooksPerMinute is > 0);
        var readAhead = ahead is not null && ahead.BooksPerMinute!.Value >= chosen.BooksPerMinute!.Value * (1 + IdentificationTest.MinGainPercent / 100.0);
        var recommended = readAhead ? ahead! : chosen;
        var currentWorkers = IdentificationWorkers.For(currentSpeed, processors);
        var current = runs.LastOrDefault(run => run.Workers == currentWorkers && run.ReadAhead == currentReadAhead && run.BooksPerMinute is > 0)
            ?? runs.LastOrDefault(run => run.Workers == currentWorkers && !run.ReadAhead && run.BooksPerMinute is > 0);
        var gain = current is null ? 0 : Math.Max(0, Math.Round((recommended.BooksPerMinute!.Value / current.BooksPerMinute!.Value - 1) * 100));
        return (chosen.Speed, readAhead, gain);
    }
}
