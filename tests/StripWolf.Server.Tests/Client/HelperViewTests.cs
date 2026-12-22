using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Tests.Client;

public sealed class HelperViewTests
{
    private static HelperStatusDto Status(string phase, double? pace, params HelperLibraryDto[]? libraries) => new("RUN", "http://nas:25600", "Tower", "1.0", phase, null, null,
        "FAST", 0, 0, 0, 0, 0, 0, pace, null, null, [], [], libraries, []);

    [Fact]
    public void The_time_left_counts_every_book_at_the_present_speed()
    {
        var libraries = new[] { new HelperLibraryDto("Nederlands", 100, 20), new HelperLibraryDto("English", 0, 120) };
        Assert.Equal(120, HelperView.TimeLeft(Status("WORKING", 120, libraries)));
        Assert.Null(HelperView.TimeLeft(Status("PAUSED", 120, libraries)));
        Assert.Null(HelperView.TimeLeft(Status("WORKING", null, libraries)));
        Assert.Null(HelperView.TimeLeft(Status("WORKING", 120, new HelperLibraryDto("English", 0, 0))));
        Assert.Null(HelperView.TimeLeft(Status("WORKING", 120, null)));
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(5, 5)]
    [InlineData(6, 10)]
    [InlineData(21, 50)]
    [InlineData(118, 200)]
    [InlineData(291, 500)]
    public void The_top_of_the_graph_is_round(int most, int top) =>
        Assert.Equal(top, HelperView.Top([new HelperMinuteDto(default, 1, 0, most * 1024L * 1024), new HelperMinuteDto(default, 0, 0, 0)]));

    [Fact]
    public void A_column_is_a_share_of_the_graph()
    {
        Assert.Equal("0.5%", HelperView.Height(new HelperMinuteDto(default, 1, 0, 1024 * 1024), 200));
        Assert.Equal("100%", HelperView.Height(new HelperMinuteDto(default, 1, 0, 200 * 1024 * 1024), 200));
    }
}
