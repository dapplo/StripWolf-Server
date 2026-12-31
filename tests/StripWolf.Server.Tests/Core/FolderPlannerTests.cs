using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>Which series folders move for a structure (docs/folder-structure.md, "Arranging the files")</summary>
public class FolderPlannerTests
{
    private static FolderRules Rules(FolderKind top = FolderKind.Group, params (string Folder, FolderKind Kind)[] marks) =>
        FolderRules.ForTop(top, marks.ToDictionary(mark => mark.Folder, mark => mark.Kind, StringComparer.Ordinal));

    /// <summary>A series with a book per number, all by one writer ("" for none)</summary>
    private static PlannedSeries Series(string folder, string writer, params int[] numbers) => new(folder, folder, folder.Split('/')[^1],
        numbers.Select(number => new PlannedBook($"{folder}#{number}", $"{folder}/{folder.Split('/')[^1]} {number:00}.cbz", false, number, writer.Length == 0 ? [] : [writer])).ToList());

    private static string Plan(FolderTarget target, FolderRules rules, params PlannedSeries[] series) =>
        string.Join(" | ", FolderPlanner.Plan(target, rules, series, NamingRules.For([])).Select(move =>
            $"{move.From} > {move.To}{(move.Joins is null ? "" : " joins")}{(move.Problem is null ? $" {move.Files.Count}" : " " + move.Problem)}"));

    [Fact]
    public void Series_move_to_the_top_and_join_the_series_of_their_name() =>
        Assert.Equal("Arleston, Christophe/Lanfeust Odyssey > Lanfeust Odyssey joins 1 | Arleston, Christophe/Trollen van Troy, De > De Trollen van Troy joins 1 | Marvel/X-Men > X-Men 2",
            Plan(FolderTarget.Series, Rules(), Series("Lanfeust Odyssey", "", 1, 2), Series("Arleston, Christophe/Lanfeust Odyssey", "", 10), Series("De Trollen van Troy", "", 1),
                Series("Arleston, Christophe/Trollen van Troy, De", "", 25), Series("Marvel/X-Men", "", 1, 2), Series("Saga", "", 1)));

    [Fact]
    public void Two_series_of_one_name_with_the_same_numbers_are_not_mixed() =>
        Assert.Equal("Marvel/X-Men > X-Men 3 | Old/X-Men > X-Men joins SAME_NUMBERS",
            Plan(FolderTarget.Series, Rules(), Series("Marvel/X-Men", "", 1, 2, 3), Series("Old/X-Men", "", 1)));

    [Fact]
    public void A_folder_name_that_says_nothing_alone_gets_the_one_above_it() =>
        Assert.Equal("Green Lantern/Annuals > Green Lantern - Annuals 1 | Saga/Annuals > Saga - Annuals 1",
            Plan(FolderTarget.Series, Rules(), Series("Green Lantern/Annuals", "", 1), Series("Saga/Annuals", "", 1), Series("Saga", "", 1)));

    [Fact]
    public void Series_move_into_the_folder_of_their_author() =>
        Assert.Equal("Fantasy/Trolls > Arleston, Christophe/Trolls 1 | Marvel/Unknown > Unknown 1 | Thorgal > Jean Van Hamme/Thorgal 2",
            Plan(FolderTarget.AuthorSeries, Rules(), Series("Thorgal", "Jean Van Hamme", 1, 2), Series("Fantasy/Trolls", "Christophe Arleston", 1),
                Series("Arleston, Christophe/Lanfeust", "Christophe Arleston", 1), Series("Marvel/Unknown", "", 1), Series("Saga", "", 1)));

    [Fact]
    public void A_marked_author_folder_keeps_its_series() =>
        Assert.Equal("", Plan(FolderTarget.AuthorSeries, Rules(FolderKind.Group, ("Garth Ennis", FolderKind.Author)), Series("Garth Ennis/303", "Someone Else", 1)));

    [Fact]
    public void A_series_of_several_folders_keeps_them()
    {
        var series = new PlannedSeries("s", "DC/Green Lantern", "Green Lantern", [
            new PlannedBook("1", "DC/Green Lantern/001-050/GL 1.cbz", false, 1, []), new PlannedBook("2", "DC/Green Lantern/051-100/GL 51.cbz", false, 51, []),
            new PlannedBook("3", "Loose/GL 7.cbz", true, 7, [])]);
        var move = Assert.Single(FolderPlanner.Plan(FolderTarget.Series, Rules(FolderKind.Group, ("DC/Green Lantern", FolderKind.Series)), [series], NamingRules.For([])));
        Assert.Equal(["Green Lantern/001-050/GL 1.cbz", "Green Lantern/051-100/GL 51.cbz", "Green Lantern/GL 7.cbz"], move.Files.Select(file => file.Target));
    }

    [Fact]
    public void What_cannot_move_says_why()
    {
        var write = Series("A/Half", "", 1) with { Books = [new PlannedBook("w", null, false, 1, [])] };
        var taken = Series("B/Taken", "") with { Books = [new PlannedBook("t", "B/Taken/x.cbz", false, null, [])] };
        var there = Series("Taken", "") with { Books = [new PlannedBook("u", "Taken/X.cbz", false, null, [])] };
        Assert.Equal("A/Half > Half WRITE_FOLDER | B/Taken > Taken joins NAME_TAKEN", Plan(FolderTarget.Series, Rules(), write, taken, there));
        // "Thorgal" has to leave its place at the top first
        Assert.Contains("X/Thorgal > Thorgal OCCUPIED", Plan(FolderTarget.AuthorSeries, Rules(), Series("Thorgal", "Jean Van Hamme", 1, 2), Series("X/Thorgal", "", 9)), StringComparison.Ordinal);
        Assert.NotNull(FolderPlanner.Problem(Rules(FolderKind.Series), FolderTarget.AuthorSeries));
        Assert.Equal("", Plan(FolderTarget.None, Rules(), Series("A/B", "", 1)));
    }

    [Fact]
    public void The_depth_of_the_books_decides_what_a_series_is()
    {
        // Publisher/Author/Series, and a series with its parts two levels deep
        var rules = new FolderRules(new Dictionary<int, IReadOnlyList<FolderKind>> { [2] = [FolderKind.Series], [3] = [FolderKind.Group, FolderKind.Author, FolderKind.Series] },
            new Dictionary<string, FolderKind>());
        var parts = new PlannedSeries("s", "Saga", "Saga", [new PlannedBook("1", "Saga/Book One/1.cbz", false, 1, []), new PlannedBook("2", "Saga/Book Two/2.cbz", false, 2, [])]);
        Assert.Equal("Delcourt/Arleston/Lanfeust > Lanfeust 1", Plan(FolderTarget.Series, rules, Series("Delcourt/Arleston/Lanfeust", "", 1), parts));
        // two levels are one series there, so an author's folder cannot hold series
        Assert.NotNull(FolderPlanner.Problem(rules, FolderTarget.AuthorSeries));
    }
}
