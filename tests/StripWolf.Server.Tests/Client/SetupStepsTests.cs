using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>The order of the setup wizard's steps, and where an address or a remembered step leads</summary>
public class SetupStepsTests
{
    [Fact]
    public void Without_a_library_its_files_and_details_are_no_steps()
    {
        Assert.Equal(["welcome", "library", "files", "details", "workload", "address", "safety", "people", "finish"], SetupSteps.For(hasLibraries: true));
        Assert.Equal(["welcome", "library", "workload", "address", "safety", "people", "finish"], SetupSteps.For(hasLibraries: false));
        Assert.Equal("files", SetupSteps.Next(SetupSteps.Library, hasLibraries: true));
        Assert.Equal("workload", SetupSteps.Next(SetupSteps.Library, hasLibraries: false));
        Assert.Equal("library", SetupSteps.Previous(SetupSteps.Workload, hasLibraries: false));
        Assert.Equal("finish", SetupSteps.Next(SetupSteps.Finish, hasLibraries: true));
        Assert.Equal("welcome", SetupSteps.Previous(SetupSteps.Welcome, hasLibraries: true));
    }

    [Fact]
    public void The_number_of_steps_only_drops_when_the_library_was_skipped()
    {
        Assert.Equal(9, SetupSteps.Counted(SetupSteps.Welcome, hasLibraries: false).Count);
        Assert.Equal(9, SetupSteps.Counted(SetupSteps.Library, hasLibraries: false).Count);
        Assert.Equal(9, SetupSteps.Counted(SetupSteps.Workload, hasLibraries: true).Count);
        Assert.Equal(7, SetupSteps.Counted(SetupSteps.Workload, hasLibraries: false).Count);
    }

    [Theory]
    [InlineData(null, true, "welcome")]
    [InlineData("unknown", true, "welcome")]
    [InlineData("details", true, "details")]
    [InlineData("details", false, "library")]
    [InlineData("people", false, "people")]
    public void A_step_that_is_not_there_leads_to_one_that_is(string? step, bool hasLibraries, string expected) =>
        Assert.Equal(expected, SetupSteps.Parse(step, hasLibraries));

    [Theory]
    [InlineData("/comics/Nederlands", "Nederlands")]
    [InlineData(" /comics/ ", "comics")]
    [InlineData(@"D:\Comics\Deutsch\", "Deutsch")]
    [InlineData(@"D:\", "")]
    [InlineData("/", "")]
    [InlineData("", "")]
    public void A_library_is_called_like_its_folder(string folder, string name) => Assert.Equal(name, SetupSteps.NameOf(folder));
}
