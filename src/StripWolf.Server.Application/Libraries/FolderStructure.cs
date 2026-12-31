using StripWolf.Formats.Sorting;

namespace StripWolf.Server.Application.Libraries;

/// <summary>A folder that holds other folders with books</summary>
/// <param name="Path">Relative to the library folder, '/' separated</param>
/// <param name="Folders">How many folders with books are below it</param>
/// <param name="Books">The books in it and below it</param>
public sealed record OuterFolder(string Path, int Folders, int Books);

/// <summary>The folder structure of a library as described, and the folders that can be described</summary>
public sealed record FolderOverview(FolderRules Rules, IReadOnlyList<OuterFolder> Folders);

/// <summary>A series that takes in the books of other folders</summary>
/// <param name="Folders">How many folders hold its books</param>
public sealed record MergedSeries(string Path, string Title, int Folders, int Books);

/// <summary>A series whose folder gives another title than before</summary>
public sealed record RetitledSeries(string Path, string Before, string After);

/// <summary>An author folder with series below it</summary>
public sealed record AuthorFolder(string Path, string Name, int Series);

/// <summary>
/// What a description of the folders would change, against the stored one. The lists hold at most
/// <see cref="FolderStructure.PreviewSize"/> entries, the counts everything.
/// </summary>
public sealed record FolderPreview(int SeriesBefore, int SeriesAfter, int MergedCount, IReadOnlyList<MergedSeries> Merged,
    int RetitledCount, IReadOnlyList<RetitledSeries> Retitled, int AuthorCount, IReadOnlyList<AuthorFolder> Authors);

/// <summary>
/// The folder structure of a library, described by an admin (docs/folder-structure.md): which folders can be described, what a
/// description would change, and storing it. It works on the books of the last scan; nothing on the disk is read or changed.
/// </summary>
public sealed class FolderStructure(ILibraryRepository libraries, IScanRepository scans, ILooseBookRepository looseBooks, LibraryAdministration administration,
    BackgroundThreads background)
{
    /// <summary>The most entries of each list of a preview</summary>
    public const int PreviewSize = 200;

    /// <exception cref="ServiceException">The library is unknown.</exception>
    public async Task<FolderOverview> GetAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await LibraryAsync(libraryId, cancellationToken);
        var books = await BooksAsync(libraryId, cancellationToken);
        return new FolderOverview(library.FolderRules, await background.Run(() => OuterFolders(LibraryFolders.Of(library), books), cancellationToken));
    }

    /// <exception cref="ServiceException">The library is unknown, or a folder is no path inside it.</exception>
    public async Task<FolderPreview> PreviewAsync(string libraryId, FolderRules rules, CancellationToken cancellationToken)
    {
        Check(rules);
        var library = await LibraryAsync(libraryId, cancellationToken);
        var books = await BooksAsync(libraryId, cancellationToken);
        var joins = await looseBooks.JoinsAsync(libraryId, cancellationToken);
        return await background.Run(() => Compare(library, library with { FolderRules = rules }, books, joins), cancellationToken);
    }

    /// <summary>Stores the description; the scan it queues sorts the books by it</summary>
    /// <exception cref="ServiceException">The library is unknown, or a folder is no path inside it.</exception>
    public async Task SaveAsync(string libraryId, FolderRules rules, CancellationToken cancellationToken)
    {
        Check(rules);
        if (FolderPlanner.Problem(rules, (await LibraryAsync(libraryId, cancellationToken)).FolderTarget) is { } problem)
        {
            throw new ServiceException(ServiceError.Conflict, problem);
        }
        await administration.UpdateAsync(libraryId, new LibraryUpdate { FolderRules = rules }, cancellationToken);
    }

    private static void Check(FolderRules rules)
    {
        if (FolderRules.Problem(rules.Folders.Keys.ToList()) is { } problem)
        {
            throw ServiceException.BadRequest(problem);
        }
    }

    private async Task<Library> LibraryAsync(string id, CancellationToken cancellationToken) =>
        await libraries.GetAsync(id, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();

    private async Task<List<string>> BooksAsync(string libraryId, CancellationToken cancellationToken) =>
        (await scans.ListBookFilesAsync(libraryId, cancellationToken)).Where(book => !book.Deleted).Select(book => book.Url).ToList();

    private static List<OuterFolder> OuterFolders(LibraryFolders folders, List<string> books)
    {
        var outer = new Dictionary<string, (int Folders, int Books)>(StringComparer.Ordinal);
        foreach (var folder in books.GroupBy(book => folders.Relative(Path.GetDirectoryName(book) ?? "") ?? "", StringComparer.Ordinal))
        {
            var count = folder.Count();
            for (var part = folder.Key; part.Length > 0; part = FolderRules.Parent(part))
            {
                var (known, all) = outer.GetValueOrDefault(part);
                outer[part] = (known + (part == folder.Key ? 0 : 1), all + count);
            }
        }
        return outer.Where(folder => folder.Value.Folders > 0)
            .Select(folder => new OuterFolder(folder.Key, folder.Value.Folders, folder.Value.Books))
            .OrderBy(folder => folder.Path, NaturalComparer.Instance)
            .ToList();
    }

    private static FolderPreview Compare(Library before, Library after, List<string> books, Dictionary<string, string> joins)
    {
        var naming = NamingRules.For(before.NamingLanguages);
        var old = new Sorted(before, books, joins);
        var now = new Sorted(after, books, joins);
        var merged = new List<MergedSeries>();
        var retitled = new List<RetitledSeries>();
        foreach (var (folder, series) in now.Series.OrderBy(entry => entry.Key, NaturalComparer.Instance))
        {
            var known = old.Series.GetValueOrDefault(folder);
            // the names of the books matter only when they changed: reading them all takes seconds in a large library
            if (known is not null && known.Count == series.Count && FolderTitles.Of(old.Rules, folder, [], naming) == FolderTitles.Of(now.Rules, folder, [], naming))
            {
                continue;
            }
            var title = Title(now.Rules, folder, series);
            var inFolders = series.Select(Path.GetDirectoryName).Distinct(StringComparer.Ordinal).Count();
            if (now.Rules.KindOf(folder) == FolderKind.Series && inFolders > 1 && known?.Count != series.Count)
            {
                merged.Add(new MergedSeries(folder, title, inFolders, series.Count));
            }
            else if (known is not null && Title(old.Rules, folder, known) is var was && was != title)
            {
                retitled.Add(new RetitledSeries(folder, was, title));
            }
        }
        var authors = now.Series.Keys.Select(folder => (Author: AuthorFolderOf(now.Rules, FolderRules.Parent(folder)), Folder: folder)).Where(series => series.Author is not null)
            .GroupBy(series => series.Author!, StringComparer.Ordinal)
            .Select(group => new AuthorFolder(group.Key, FolderRules.PersonName(FolderRules.Name(group.Key)), group.Count()))
            .OrderBy(author => author.Path, NaturalComparer.Instance)
            .ToList();
        return new FolderPreview(old.Series.Count, now.Series.Count, merged.Count, merged.Take(PreviewSize).ToList(), retitled.Count, retitled.Take(PreviewSize).ToList(),
            authors.Count, authors.Take(PreviewSize).ToList());

        string Title(FolderRules rules, string folder, List<string> of) =>
            FolderTitles.Of(rules, folder, of.Select(book => BookNameParser.Parse(Path.GetFileNameWithoutExtension(book), naming).Series), naming);
    }

    private static string? AuthorFolderOf(FolderRules rules, string folder)
    {
        while (folder.Length > 0 && rules.KindOf(folder) != FolderKind.Author)
        {
            folder = FolderRules.Parent(folder);
        }
        return folder.Length > 0 ? folder : null;
    }

    /// <summary>The books by the folder of their series; one-shots are left out, no description changes them</summary>
    private sealed class Sorted
    {
        public Sorted(Library library, List<string> books, Dictionary<string, string> joins)
        {
            var folders = LibraryFolders.Of(library);
            var places = new BookPlaces(library, folders, joins);
            Rules = library.FolderRules;
            foreach (var book in books)
            {
                if (places.SeriesOf(book) is { } url && folders.Relative(url) is { Length: > 0 } folder)
                {
                    if (!Series.TryGetValue(folder, out var list))
                    {
                        Series[folder] = list = [];
                    }
                    list.Add(book);
                }
            }
        }

        public FolderRules Rules { get; }

        public Dictionary<string, List<string>> Series { get; } = new(StringComparer.Ordinal);
    }
}
