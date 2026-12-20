using StripWolf.Server.Application.Identification;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>What an identification test measures and what it recommends from its runs</summary>
public class IdentificationTestPlanTests
{
    /// <summary>A run of 60 books that took <paramref name="seconds"/>, so <c>3600 / seconds</c> books a minute</summary>
    private static IdentificationTestRun Run(string speed, int workers, double seconds, bool readAhead = false) =>
        new(speed, workers, workers, readAhead, 60, seconds / 4, seconds * 3 / 4, 0, 0, 0, false);

    [Fact]
    public void Every_speed_that_differs_on_the_machine_is_measured_once()
    {
        Assert.Equal([("QUIET", 1)], IdentificationTestPlan.Levels(1));
        // two processors: balanced is one book at a time like quiet
        Assert.Equal([("QUIET", 1), ("FAST", 2)], IdentificationTestPlan.Levels(2));
        Assert.Equal([("QUIET", 1), ("BALANCED", 2), ("FAST", 3)], IdentificationTestPlan.Levels(4));
        Assert.Equal([("QUIET", 1), ("BALANCED", 4), ("FAST", 7)], IdentificationTestPlan.Levels(8));
    }

    [Fact]
    public void The_slowest_speed_within_five_percent_of_the_fastest_is_chosen()
    {
        // three workers are much faster than two: fast
        Assert.Equal("FAST", IdentificationTestPlan.Choose([Run("QUIET", 1, 300), Run("BALANCED", 2, 160), Run("FAST", 3, 110)])!.Speed);
        // the third worker gains 3 %: balanced is worth it, fast is not
        Assert.Equal("BALANCED", IdentificationTestPlan.Choose([Run("QUIET", 1, 300), Run("BALANCED", 2, 160), Run("FAST", 3, 155)])!.Speed);
        // a disk that serves one reader: more workers gain nothing
        Assert.Equal("QUIET", IdentificationTestPlan.Choose([Run("QUIET", 1, 300), Run("BALANCED", 2, 295), Run("FAST", 3, 310)])!.Speed);
        // runs with read-ahead do not choose the speed
        Assert.Equal("QUIET", IdentificationTestPlan.Choose([Run("QUIET", 1, 300), Run("QUIET", 1, 100, readAhead: true)])!.Speed);
        Assert.Null(IdentificationTestPlan.Choose([]));
    }

    [Fact]
    public void Read_ahead_is_recommended_when_it_gains_five_percent_and_the_gain_compares_with_the_current_settings()
    {
        List<IdentificationTestRun> runs = [Run("QUIET", 1, 300), Run("BALANCED", 2, 160), Run("FAST", 3, 110)];

        // no read-ahead measured (not Linux): the speed alone; from quiet (12 books a minute), fast (32.7) is 172 % faster
        Assert.Equal(("FAST", false, 172), IdentificationTestPlan.Recommend(runs, "QUIET", false, 4));
        // the current setting is the recommendation: nothing gained
        Assert.Equal(("FAST", false, 0), IdentificationTestPlan.Recommend(runs, "FAST", false, 4));

        // read-ahead 3 % faster: not worth reading whole files
        Assert.Equal(("FAST", false, 45), IdentificationTestPlan.Recommend([.. runs, Run("FAST", 3, 107, readAhead: true)], "BALANCED", false, 4));
        // read-ahead 22 % faster: recommended, and the gain counts it
        Assert.Equal(("FAST", true, 78), IdentificationTestPlan.Recommend([.. runs, Run("FAST", 3, 90, readAhead: true)], "BALANCED", false, 4));
        // read-ahead is on and slower than without: off again, nothing gained in speed over what was measured with it
        Assert.Equal(("FAST", false, 9), IdentificationTestPlan.Recommend([.. runs, Run("FAST", 3, 120, readAhead: true)], "FAST", true, 4));
        // a quieter speed that is as fast as the current one: recommended with no gain
        Assert.Equal(("BALANCED", false, 0), IdentificationTestPlan.Recommend([Run("QUIET", 1, 300), Run("BALANCED", 2, 160), Run("FAST", 3, 158)], "FAST", false, 4));
        Assert.Null(IdentificationTestPlan.Recommend([], "FAST", false, 4));
    }
}
