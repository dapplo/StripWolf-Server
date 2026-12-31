using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Admin;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Tests.Client;

/// <summary>The "Folder structure" page of a library and browsing by folder</summary>
public class FolderTreeTests
{
    private static FolderTree Tree(params (string Folder, string Kind)[] marks) => new(new FolderOverviewDto(
        new FolderRulesDto(new Dictionary<int, IReadOnlyList<string>>(), marks.ToDictionary(mark => mark.Folder, mark => mark.Kind)),
        [new("Garth Ennis", 2, 3, [2]), new("Green Lantern", 3, 4, [2, 3]), new("Green Lantern/v2", 2, 3, [3])],
        [new(1, 1, 1, "Saga"), new(2, 3, 4, "Garth Ennis/303"), new(3, 2, 3, "Green Lantern/v2/001-050")]));

    private static string Rows(FolderTree tree, string? find = null, bool markedOnly = false) =>
        string.Join(" | ", tree.Rows(find, markedOnly).Select(row => $"{row.Depth} {row.Name}{(row.Open ? " open" : "")}{(row.Within is { } within ? " in " + within : "")}"));

    [Fact]
    public void Folders_open_one_by_one_and_a_search_shows_the_way_to_what_it_finds()
    {
        var tree = Tree(("Garth Ennis", "AUTHOR"));
        Assert.Equal("0 Garth Ennis | 0 Green Lantern", Rows(tree));
        tree.Toggle("Green Lantern");
        Assert.Equal("0 Garth Ennis | 0 Green Lantern open | 1 v2", Rows(tree));
        tree.Toggle("Green Lantern");
        Assert.Equal("0 Green Lantern open | 1 v2", Rows(tree, "V2"));
        Assert.Equal("0 Garth Ennis", Rows(tree, markedOnly: true));
        Assert.Equal("", Rows(tree, "v2", markedOnly: true));
    }

    [Fact]
    public void Everything_in_a_series_belongs_to_it()
    {
        var tree = Tree();
        tree.Toggle("Green Lantern");
        tree.Pick(3, "SERIES");
        // its two-level folders are series of their own still
        Assert.Equal("0 Garth Ennis | 0 Green Lantern open | 1 v2", Rows(tree));
        Assert.Null(tree.DefaultOf("Green Lantern"));
        tree.Pick(2, "SERIES");
        Assert.Equal("SERIES", tree.DefaultOf("Green Lantern"));
        Assert.Equal("0 Garth Ennis | 0 Green Lantern open | 1 v2 in Green Lantern", Rows(tree));
        tree.Mark("Green Lantern", "GROUP");
        Assert.Equal("0 Garth Ennis | 0 Green Lantern open | 1 v2", Rows(tree));
    }

    [Fact]
    public void Each_depth_offers_what_its_levels_can_be()
    {
        var tree = Tree();
        Assert.Equal(["2 3 GROUP/SERIES", "3 2 GROUP/GROUP/SERIES"], tree.Depths.Select(row => $"{row.Depth} {row.Folders} {row.Pattern}"));
        Assert.Equal(["GROUP/SERIES", "AUTHOR/SERIES", "SERIES"], tree.Depths[0].Choices);
        Assert.Equal(["GROUP/GROUP/SERIES", "AUTHOR/GROUP/SERIES", "GROUP/AUTHOR/SERIES", "GROUP/SERIES", "AUTHOR/SERIES", "SERIES"], tree.Depths[1].Choices);
        tree.Pick(3, "GROUP/AUTHOR/SERIES");
        Assert.True(tree.Changed);
        Assert.Equal("AUTHOR", tree.DefaultOf("Green Lantern/v2"));
        Assert.Equal(["GROUP", "AUTHOR", "SERIES"], tree.Rules.Levels[3]);
        tree.Mark("Green Lantern", "GROUP");
        Assert.Equal("GROUP", tree.DefaultOf("Green Lantern/v2"));
        tree.Mark("Green Lantern", null);
        tree.Pick(3, "GROUP/GROUP/SERIES");
        Assert.False(tree.Changed);
        Assert.Empty(tree.Rules.Levels);
    }

    [Fact]
    public void Changes_are_told_from_what_is_stored()
    {
        var tree = Tree(("Garth Ennis", "AUTHOR"), ("Gone", "SERIES"));
        Assert.False(tree.Changed);
        tree.Mark("Garth Ennis", "SERIES");
        Assert.True(tree.Changed);
        tree.Mark("Garth Ennis", "AUTHOR");
        Assert.False(tree.Changed);
        Assert.Equal(["Gone"], tree.Unused);
        tree.RemoveUnused();
        Assert.True(tree.Changed);
        Assert.Equal(["Garth Ennis"], tree.Rules.Marks.Keys);
    }

    [Fact]
    public void Browsing_shows_the_folders_inside_one_with_all_series_below_them()
    {
        List<SeriesFolderDto> folders = [new("", 1, null), new("Arleston, Christophe", 2, "Christophe Arleston"), new("Star Wars", 0, null), new("Star Wars/Droids", 2, null), new("Star Wars/Ewoks", 1, null)];
        Assert.True(SeriesFolders.HasAny(folders));
        Assert.False(SeriesFolders.HasAny([new("", 5, null)]));
        Assert.Equal([new("Arleston, Christophe", "Christophe Arleston", 2, true), new("Star Wars", "Star Wars", 3, false)], SeriesFolders.In(folders, ""));
        Assert.Equal(["Droids", "Ewoks"], SeriesFolders.In(folders, "Star Wars").Select(tile => tile.Name));
        Assert.Equal(["Star Wars", "Star Wars/Droids"], SeriesFolders.Trail("Star Wars/Droids"));

        // the folder is part of the page's address, the library folder too
        Assert.Equal("folder=", new BrowseQuery { Folder = "" }.ToQueryString());
        Assert.Equal("Star Wars", BrowseQuery.From(null, null, null, null, null, null, null, null, null, null, "Star Wars").Folder);
        Assert.False(new BrowseQuery { Folder = "Star Wars" }.HasFilters);
    }
}
