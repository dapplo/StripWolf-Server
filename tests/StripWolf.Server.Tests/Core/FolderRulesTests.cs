using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>What the folders of a library stand for, and the titles they give (docs/folder-structure.md)</summary>
public class FolderRulesTests
{
    private static FolderRules Rules(FolderKind top, params (string Folder, FolderKind Kind)[] marks) =>
        new(top, marks.ToDictionary(mark => mark.Folder, mark => mark.Kind, StringComparer.Ordinal));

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
        Assert.Equal("Garth Ennis", rules.AuthorOf("Garth Ennis/The Punisher"));
        Assert.Equal("Christophe Arleston", rules.AuthorOf("Arleston, Christophe"));
        Assert.Null(rules.AuthorOf("Star Wars/Dark Horse"));
        Assert.Equal("Tom Veitch", rules.AuthorOf("Star Wars/Dark Horse/Veitch, Tom"));
        Assert.Null(rules.AuthorOf(""));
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
        string Title(FolderRules rules, string folder) => FolderTitles.Of(rules, folder, [], NamingRules.FitsMost);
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
    public void Paths_outside_the_library_are_refused(string folder) => Assert.NotNull(FolderRules.Problem([folder]));
}
