using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>The order of the steps of the two setup wizards, and where an address or a remembered step leads</summary>
public class SetupStepsTests
{
    [Fact]
    public void The_server_comes_first_and_a_library_has_its_own_steps()
    {
        Assert.Equal(["welcome", "workload", "address", "safety"], SetupSteps.ForServer);
        Assert.Equal(["library", "files", "details", "finish"], SetupSteps.ForLibrary);
        Assert.Equal("files", SetupSteps.Next(SetupSteps.ForLibrary, SetupSteps.Library));
        Assert.Equal("details", SetupSteps.Previous(SetupSteps.ForLibrary, SetupSteps.Finish));
        Assert.Null(SetupSteps.Next(SetupSteps.ForServer, SetupSteps.Safety));
        Assert.Null(SetupSteps.Previous(SetupSteps.ForServer, SetupSteps.Welcome));
    }

    [Theory]
    [InlineData(null, "welcome")]
    [InlineData("unknown", "welcome")]
    [InlineData("files", "welcome")]
    [InlineData("safety", "safety")]
    public void A_step_of_another_wizard_leads_to_the_first(string? step, string expected) =>
        Assert.Equal(expected, SetupSteps.Parse(SetupSteps.ForServer, step));

    [Theory]
    [InlineData(null, "admin/setup?step=welcome")]
    [InlineData("address", "admin/setup?step=address")]
    [InlineData("files", "admin/setup/library?step=files&first=true")]
    [InlineData("unknown", "admin/setup?step=welcome")]
    public void An_unfinished_setup_goes_on_in_the_wizard_of_its_step(string? step, string expected) => Assert.Equal(expected, SetupSteps.Resume(step));

    [Fact]
    public void The_address_of_a_library_step_names_the_library() =>
        Assert.Equal("admin/setup/library?step=details&library=0A%2F1", SetupSteps.LibraryLink(SetupSteps.Details, "0A/1", first: false));

    [Theory]
    [InlineData("/comics/Nederlands", "Nederlands")]
    [InlineData(" /comics/ ", "comics")]
    [InlineData(@"D:\Comics\Deutsch\", "Deutsch")]
    [InlineData(@"D:\", "")]
    [InlineData("/", "")]
    [InlineData("", "")]
    public void A_library_is_called_like_its_folder(string folder, string name) => Assert.Equal(name, SetupSteps.NameOf(folder));
}
