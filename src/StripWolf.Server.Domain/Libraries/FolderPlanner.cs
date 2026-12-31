using StripWolf.Formats.Naming;
using StripWolf.Formats.Sorting;
using StripWolf.Server.Domain.Naming;

namespace StripWolf.Server.Domain;

/// <summary>How the server arranges the series folders of a writable library (docs/folder-structure.md, "Arranging the files")</summary>
public enum FolderTarget
{
    /// <summary>Nobody asked for an order: folders stay where they are, new series get a folder at the top</summary>
    None,

    /// <summary>Every series has its folder at the top of the library</summary>
    Series,

    /// <summary>Every series lies in the folder of its author; one without a known author at the top</summary>
    AuthorSeries,
}

/// <summary>A series as the last scan left it</summary>
/// <param name="Folder">Its folder relative to the library folder, '/' separated</param>
/// <param name="Books">Its books</param>
public sealed record PlannedSeries(string Id, string Folder, string Title, IReadOnlyList<PlannedBook> Books);

/// <summary>A book of a series</summary>
/// <param name="Path">Its file relative to the library folder; null when it lies in the write folder</param>
/// <param name="Loose">Its file lies outside the folder of its series (docs/loose-books.md)</param>
/// <param name="Number">The number its file name gives</param>
public sealed record PlannedBook(string Id, string? Path, bool Loose, float? Number, IReadOnlyList<string> Writers);

/// <summary>A book file to move, both paths relative to the library folder</summary>
public sealed record PlannedFile(string BookId, string Source, string Target, bool Loose);

/// <summary>What happens to the folder of a series; <paramref name="From"/> is <paramref name="To"/> when only loose files come to it</summary>
/// <param name="Joins">The title of the series that lies in <paramref name="To"/> already: the books become part of it</param>
/// <param name="Problem">Why the series has to stay (<see cref="FolderPlanProblems"/>); null when it can move</param>
public sealed record PlannedMove(string SeriesId, string Title, string From, string To, string? Joins, IReadOnlyList<PlannedFile> Files, string? Problem = null);

/// <summary>Why a series cannot be moved where the structure wants it</summary>
public static class FolderPlanProblems
{
    /// <summary>A series of the same name with the same numbers is there: probably another series, or a second copy</summary>
    public const string SameNumbers = "SAME_NUMBERS";

    /// <summary>Several series of that name are there</summary>
    public const string SeveralSeries = "SEVERAL_SERIES";

    /// <summary>The folder has a file of the same name</summary>
    public const string NameTaken = "NAME_TAKEN";

    /// <summary>Another series lies there that has to move first</summary>
    public const string Occupied = "OCCUPIED";

    /// <summary>Some of its books lie in the write folder</summary>
    public const string WriteFolder = "WRITE_FOLDER";

    /// <summary>The folder there is described as one series, or lies in one</summary>
    public const string FolderRule = "FOLDER_RULE";

    /// <summary>While moving: a book is being converted</summary>
    public const string Busy = "BUSY";

    /// <summary>While moving: the files are not there any more</summary>
    public const string Gone = "GONE";

    /// <summary>While moving: the disk refused it</summary>
    public const string Failed = "FAILED";
}

/// <summary>
/// Works out which series folders have to move for a <see cref="FolderTarget"/>, from what the catalogue knows; no file is read. File names
/// stay. A folder keeps its name, but one that says nothing without the folders above it ("Annuals") gets theirs in front.
/// </summary>
public static class FolderPlanner
{
    /// <summary>Why a library whose folders are described like this cannot have this structure, null when it can</summary>
    public static string? Problem(FolderRules rules, FolderTarget target) => target == FolderTarget.AuthorSeries && rules.Levels.TryGetValue(2, out var levels) && levels[0] == FolderKind.Series
        ? "The folders at the top are described as one series each when they hold folders, so an author's folder would become one series"
        : null;

    /// <summary>The moves, by folder; the series that have to stay although the structure wants them elsewhere have a <see cref="PlannedMove.Problem"/></summary>
    public static List<PlannedMove> Plan(FolderTarget target, FolderRules rules, IReadOnlyList<PlannedSeries> series, NamingRules naming)
    {
        if (target == FolderTarget.None)
        {
            return [];
        }
        var authors = new AuthorFolders(rules, series);
        var placed = series.Select(one => (Series: one, Parent: target == FolderTarget.AuthorSeries ? authors.For(one) : "", Name: NameOf(rules, one, naming))).ToList();
        // SMB clients do not tell "saga.cbz" from "Saga.cbz"
        var files = series.SelectMany(one => one.Books).Select(book => book.Path).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = series.Select(one => one.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var homes = new Dictionary<(string Parent, string Key), List<Home>>();
        var moves = new List<PlannedMove>();
        foreach (var (one, parent, _) in placed.Where(Stays))
        {
            HomesOf(parent, FolderRules.Name(one.Folder)).Add(new Home(one.Folder, one.Title, Numbers(one)));
            if (Loose(one, one.Folder) is { Count: > 0 } loose)
            {
                moves.Add(new PlannedMove(one.Id, one.Title, one.Folder, one.Folder, null, loose));
            }
        }
        // the series with the most books gets the plain name, others of that name join it
        foreach (var (one, parent, name) in placed.Where(entry => !Stays(entry)).OrderByDescending(entry => entry.Series.Books.Count)
            .ThenBy(entry => entry.Series.Folder, StringComparer.Ordinal))
        {
            moves.Add(Move(one, parent, name));
        }
        return moves.OrderBy(move => move.From, NaturalComparer.Instance).ThenBy(move => move.SeriesId, StringComparer.Ordinal).ToList();

        static bool Stays((PlannedSeries Series, string Parent, string Name) entry) => FolderRules.Parent(entry.Series.Folder) == entry.Parent;

        List<Home> HomesOf(string parent, string name)
        {
            var key = (parent, ImportPlanner.Key(name, naming) is { Length: > 0 } folded ? folded : name);
            return homes.TryGetValue(key, out var list) ? list : homes[key] = [];
        }

        PlannedMove Move(PlannedSeries one, string parent, string name)
        {
            var there = HomesOf(parent, name);
            var to = parent.Length == 0 ? name : parent + "/" + name;
            var home = there.Count == 1 ? there[0] : there.FirstOrDefault(known => known.Folder == to);
            if (home is null && there.Count > 1)
            {
                return Stay(FolderPlanProblems.SeveralSeries);
            }
            to = home?.Folder ?? to;
            if (one.Books.Any(book => book is { Path: null, Loose: false }))
            {
                return Stay(FolderPlanProblems.WriteFolder);
            }
            var numbers = Numbers(one);
            if (home is not null && home.Numbers.Overlaps(numbers))
            {
                return Stay(FolderPlanProblems.SameNumbers);
            }
            if (home is null && folders.Contains(to))
            {
                return Stay(FolderPlanProblems.Occupied);
            }
            // a series that goes into another one leaves its sub-folders behind
            var own = one.Books.Where(book => !book.Loose)
                .Select(book => new PlannedFile(book.Id, book.Path!, to + "/" + (home is null ? book.Path![(one.Folder.Length + 1)..] : FolderRules.Name(book.Path!)), false)).ToList();
            // there its files would belong to a folder above it, or it would take in the series that lie below it
            var deep = rules.HoldsSubFolders(to) || own.Any(file => FolderRules.Parent(file.Target) != to);
            if (own.Any(file => rules.SeriesFolder(FolderRules.Parent(file.Target)).Length < to.Length)
                || home is null && deep && series.Any(other => other.Folder.StartsWith(to + "/", StringComparison.Ordinal) && other != one))
            {
                return Stay(FolderPlanProblems.FolderRule);
            }
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (own.Any(file => files.Contains(file.Target) || !taken.Add(file.Target)))
            {
                return Stay(FolderPlanProblems.NameTaken);
            }
            files.UnionWith(taken);
            if (home is null)
            {
                there.Add(new Home(to, one.Title, numbers));
                folders.Add(to);
            }
            else
            {
                home.Numbers.UnionWith(numbers);
            }
            return new PlannedMove(one.Id, one.Title, one.Folder, to, home?.Title, [.. own, .. Loose(one, to)]);

            PlannedMove Stay(string problem) => new(one.Id, one.Title, one.Folder, to, home?.Title, [], problem);
        }

        // the files of its books that lie elsewhere; one whose name is taken stays there, it is in the series all the same
        List<PlannedFile> Loose(PlannedSeries one, string to) => one.Books.Where(book => book is { Loose: true, Path: not null } && rules.SeriesFolder(to) == to)
            .Select(book => new PlannedFile(book.Id, book.Path!, to + "/" + FolderRules.Name(book.Path!), true))
            .Where(file => files.Add(file.Target)).ToList();
    }

    /// <summary>The folder name of a new or moved series: its own, with those above it when it says nothing alone ("Green Lantern - Annuals")</summary>
    private static string NameOf(FolderRules rules, PlannedSeries series, NamingRules naming)
    {
        var folder = series.Folder;
        var name = FolderRules.Name(folder);
        return FolderRules.Parent(folder).Length > 0 && FolderTitles.IsUnclear(SeriesNameChooser.Choose(name, [], naming))
            && FolderTitles.Of(rules.AuthorFolder(folder, BookFolders(series)), folder, [], naming) is var title && title.Contains(": ", StringComparison.Ordinal)
            ? FileNameSanitizer.Sanitize(title.Replace(": ", " - ", StringComparison.Ordinal), name)
            : name;
    }

    /// <summary>The folder of an author at the top: the one named after them ("Arleston, Christophe"), else their name; null when it cannot be one</summary>
    public static string? AuthorFolder(FolderRules rules, IEnumerable<string> topFolders, string author) =>
        (topFolders.Where(folder => string.Equals(FolderRules.PersonName(folder), author, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).FirstOrDefault()
            ?? FileNameSanitizer.Sanitize(author, "")) is { Length: > 0 } folder && rules.KindOf(folder, 2) != FolderKind.Series ? folder : null;

    /// <summary>The folders its own books lie in</summary>
    private static IEnumerable<string> BookFolders(PlannedSeries series) => series.Books.Where(book => book is { Loose: false, Path: not null }).Select(book => FolderRules.Parent(book.Path!));

    private static HashSet<float> Numbers(PlannedSeries series) => series.Books.Select(book => book.Number).OfType<float>().ToHashSet();

    private sealed record Home(string Folder, string Title, HashSet<float> Numbers);

    private sealed class AuthorFolders(FolderRules rules, IReadOnlyList<PlannedSeries> series)
    {
        private readonly List<string> _top = series.Select(one => one.Folder.Split('/')[0]).Distinct(StringComparer.Ordinal).ToList();
        private readonly Dictionary<string, string?> _folders = new(StringComparer.OrdinalIgnoreCase);

        public string For(PlannedSeries one)
        {
            var writers = one.Books.SelectMany(book => book.Writers).GroupBy(name => name, StringComparer.OrdinalIgnoreCase).OrderByDescending(name => name.Count())
                .Select(name => name.Key).ToList();
            // sorted under one of its authors already: that one stays, also when another wrote more of it
            if (FolderRules.Parent(one.Folder).Length > 0 && one.Folder.Split('/')[0] is var top
                && (rules.AuthorFolder(one.Folder, BookFolders(one)) == top || writers.Contains(FolderRules.PersonName(top), StringComparer.OrdinalIgnoreCase)))
            {
                return top;
            }
            if (writers.Count == 0)
            {
                return "";
            }
            if (!_folders.TryGetValue(writers[0], out var folder))
            {
                _folders[writers[0]] = folder = AuthorFolder(rules, _top, writers[0]);
            }
            return folder ?? "";
        }
    }
}
