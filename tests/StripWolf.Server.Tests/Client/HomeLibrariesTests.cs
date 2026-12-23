using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

/// <summary>Which libraries the home page shows, as stored in the browser</summary>
public class HomeLibrariesTests
{
    private static readonly string[] Three = ["de", "fr", "nl"];

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ")]
    [InlineData("gone")]
    public void Without_a_usable_choice_every_library_is_shown_and_no_request_narrowed(string? stored)
    {
        var libraries = HomeLibraries.Parse(stored);
        Assert.Equal(Three, libraries.Shown(Three));
        Assert.Empty(libraries.Filter(Three));
    }

    [Fact]
    public void Only_one_library_survives_storing()
    {
        var libraries = HomeLibraries.Parse(HomeLibraries.All.Only("nl", Three).ToString());
        Assert.Equal(["nl"], libraries.Shown(Three));
        Assert.Equal(["nl"], libraries.Filter(Three));
        Assert.Equal(["fr", "nl"], libraries.With("fr", true, Three).Filter(Three));
    }

    [Fact]
    public void A_library_added_later_is_shown() =>
        Assert.Equal(["nl", "en"], HomeLibraries.All.Only("nl", Three).Filter([.. Three, "en"]));

    [Fact]
    public void The_last_library_shown_cannot_be_hidden()
    {
        var libraries = HomeLibraries.All.Only("nl", Three);
        Assert.Equal(["nl"], libraries.With("nl", false, Three).Shown(Three));
    }

    [Fact]
    public void When_the_shown_libraries_are_gone_all_others_are_shown_and_can_be_chosen_from()
    {
        var libraries = HomeLibraries.All.Only("nl", Three);
        string[] left = ["de", "fr"];
        Assert.Equal(left, libraries.Shown(left));
        Assert.Empty(libraries.Filter(left));
        Assert.Equal(["fr"], libraries.With("de", false, left).Shown(left));
    }

    [Fact]
    public void A_hidden_library_that_is_away_for_a_while_stays_hidden()
    {
        var libraries = HomeLibraries.All.With("de", false, Three).With("fr", false, ["fr", "nl"]);
        Assert.Equal(["nl"], libraries.Shown(Three));
    }
}
