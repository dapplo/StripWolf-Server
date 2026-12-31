using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>What the folders of a library stand for, and the titles they give (docs/folder-structure.md)</summary>
public class FolderRulesTests
{
    private static FolderRules Rules(FolderKind top, params (string Folder, FolderKind Kind)[] marks) =>
        FolderRules.ForTop(top, marks.ToDictionary(mark => mark.Folder, mark => mark.Kind, StringComparer.Ordinal));

    [Fact]
    public void The_outermost_series_folder_holds_the_books_below_it()
    {
        var rules = Rules(FolderKind.Group, ("Green Lantern/v2", FolderKind.Series), ("Green Lantern/v2/001-050", FolderKind.Series));
        Assert.Equal("Green Lantern/v2", rules.SeriesFolder("Green Lantern/v2/001-050/extra"));
        Assert.Equal("Green Lantern/v2", rules.SeriesFolder("Green Lantern/v2"));
        Assert.Equal("Green Lantern/v20/001", rules.SeriesFolder("Green Lantern/v20/001"));
        Assert.Equal("Green Lantern", rules.SeriesFolder("Green Lantern"));
    }

    [Fact]
    public void The_default_is_for_top_folders_and_a_mark_wins()
    {
        var rules = Rules(FolderKind.Series, ("Star Wars", FolderKind.Group));
        Assert.Equal("Saga", rules.SeriesFolder("Saga/Book One"));
        Assert.Equal("Star Wars/Droids", rules.SeriesFolder("Star Wars/Droids"));
    }

    [Fact]
    public void The_nearest_author_folder_names_the_author()
    {
        var rules = Rules(FolderKind.Author, ("Star Wars", FolderKind.Group), ("Star Wars/Dark Horse/Veitch, Tom", FolderKind.Author));
        string? Author(string folder) => rules.AuthorOf(folder, [folder]);
        Assert.Equal("Garth Ennis", Author("Garth Ennis/The Punisher"));
        Assert.Equal("Christophe Arleston", Author("Arleston, Christophe/Lanfeust"));
        Assert.Null(Author("Star Wars/Dark Horse"));
        Assert.Equal("Tom Veitch", Author("Star Wars/Dark Horse/Veitch, Tom/Tales"));
        Assert.Null(Author("Saga"));
    }

    private static readonly FolderKind[] _publisherAuthorSeries = [FolderKind.Group, FolderKind.Author, FolderKind.Series];

    [Fact]
    public void Each_depth_has_its_own_levels()
    {
        var rules = new FolderRules(new Dictionary<int, IReadOnlyList<FolderKind>>
        {
            [2] = [FolderKind.Author, FolderKind.Series], [3] = _publisherAuthorSeries, [4] = [FolderKind.Group, FolderKind.Author, FolderKind.Series],
        }, new Dictionary<string, FolderKind>(StringComparer.Ordinal) { ["Star Wars"] = FolderKind.Group, ["DC/Batman"] = FolderKind.Series });
        Assert.Equal("Saga", rules.SeriesFolder("Saga"));
        Assert.Equal("Garth Ennis/303", rules.SeriesFolder("Garth Ennis/303"));
        Assert.Equal("Garth Ennis", rules.AuthorOf("Garth Ennis/303", ["Garth Ennis/303"]));
        Assert.Equal("Vertigo/Garth Ennis", rules.AuthorFolder("Vertigo/Garth Ennis/Preacher", ["Vertigo/Garth Ennis/Preacher"]));
        // four levels: the fourth is a part of the series, which has its author from where its books lie
        Assert.Equal("Vertigo/Garth Ennis/Preacher", rules.SeriesFolder("Vertigo/Garth Ennis/Preacher/Book One"));
        Assert.True(rules.HoldsSubFolders("Vertigo/Garth Ennis/Preacher"));
        Assert.False(rules.HoldsSubFolders("Vertigo/Garth Ennis"));
        Assert.Equal("Garth Ennis", rules.AuthorOf("Vertigo/Garth Ennis/Preacher", ["Vertigo/Garth Ennis/Preacher/Book One"]));
        // a mark wins over its level
        Assert.Null(rules.AuthorOf("Star Wars/Droids", ["Star Wars/Droids"]));
        Assert.Equal("DC/Batman", rules.SeriesFolder("DC/Batman/Year One"));
        // and the levels say nothing about what is inside it
        Assert.Null(rules.AuthorOf("Star Wars/Dark Horse/Tales", ["Star Wars/Dark Horse/Tales"]));
        // deeper than described: groups
        Assert.Equal("a/b/c/d/e", rules.SeriesFolder("a/b/c/d/e"));
    }

    [Fact]
    public void A_series_stays_known_when_folders_of_its_own_depth_mean_something_else()
    {
        // Author/Series/Part three levels deep, but Series/Part with two
        var rules = new FolderRules(new Dictionary<int, IReadOnlyList<FolderKind>> { [2] = [FolderKind.Series], [3] = [FolderKind.Author, FolderKind.Series] }, new Dictionary<string, FolderKind>());
        Assert.Equal("Saga", rules.SeriesFolder("Saga/Book One"));
        Assert.Equal("Garth Ennis/Preacher", rules.SeriesFolder("Garth Ennis/Preacher/Book One"));
        Assert.Equal("Garth Ennis/Preacher", rules.CurrentSeries("Garth Ennis/Preacher"));
        Assert.Equal("Garth Ennis/Preacher", rules.CurrentSeries("Garth Ennis/Preacher/Book One"));
    }

    [Fact]
    public void Levels_that_make_no_sense_are_refused()
    {
        string? Problem(int depth, params FolderKind[] levels) => FolderRules.Problem(new Dictionary<int, IReadOnlyList<FolderKind>> { [depth] = levels }, []);
        Assert.Null(Problem(3, _publisherAuthorSeries));
        Assert.Null(Problem(3, FolderKind.Series));
        Assert.NotNull(Problem(1, FolderKind.Series));
        Assert.NotNull(Problem(9, FolderKind.Series));
        Assert.NotNull(Problem(2, _publisherAuthorSeries));
        Assert.NotNull(Problem(2, FolderKind.Author));
        Assert.NotNull(Problem(3, FolderKind.Series, FolderKind.Series));
        Assert.NotNull(Problem(3));
    }

    [Theory]
    [InlineData("Annuals")]
    [InlineData("Special")]
    [InlineData("001-050")]
    [InlineData("v2 (1960-1989)")]
    [InlineData("#1 V1")]
    [InlineData("1977")]
    [InlineData("Volume 3")]
    [InlineData("Band 1-10")]
    [InlineData("Hors-série")]
    public void Names_any_series_could_have_are_unclear(string title) => Assert.True(FolderTitles.IsUnclear(title));

    [Theory]
    [InlineData("100 Bullets")]
    [InlineData("Special Forces")]
    [InlineData("X-Men")]
    [InlineData("2020 Visions")]
    [InlineData("Bookhunter")]
    [InlineData("Volt")]
    public void Names_of_a_series_are_clear(string title) => Assert.False(FolderTitles.IsUnclear(title));

    [Fact]
    public void An_unclear_title_gets_the_folders_above_it_but_no_author()
    {
        string Title(FolderRules rules, string folder) => FolderTitles.Of(rules.AuthorFolder(folder, [folder]), folder, [], NamingRules.FitsMost);
        Assert.Equal("Green Lantern v2 (1960-1989): Annuals", Title(FolderRules.Default, "Green Lantern/v2 (1960-1989)/Annuals"));
        Assert.Equal("Annuals", Title(FolderRules.Default, "Annuals"));
        Assert.Equal("Bast", Title(FolderRules.Default, "Sandman/Bast"));
        Assert.Equal("303", Title(Rules(FolderKind.Group, ("Garth Ennis", FolderKind.Author)), "Garth Ennis/303"));
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("/x")]
    [InlineData("x//y")]
    [InlineData("")]
    [InlineData("x/.")]
    public void Paths_outside_the_library_are_refused(string folder) => Assert.NotNull(FolderRules.Problem(FolderRules.Default.Levels, [folder]));
}
