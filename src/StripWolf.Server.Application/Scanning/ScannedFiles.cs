using DataScannedBook = StripWolf.Server.Application.Persistence.ScannedBook;
using DataScannedSeries = StripWolf.Server.Application.Persistence.ScannedSeries;

namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// What a scan makes of the files and folders it finds: which files are books of the library, and the name, number, title and time that
/// are compared with the database. It reads names and times only, never the inside of a file.
/// </summary>
internal static class ScannedFiles
{
    /// <summary>The library's scanCbx/scanPdf/scanEpub switches</summary>
    internal static bool Accepts(Library library, string fileName) => BookFormats.FromExtension(fileName) switch
    {
        BookFormat.Pdf => library.ScanPdf,
        BookFormat.Epub => library.ScanEpub,
        null => false,
        _ => library.ScanCbx,
    };

    internal static DataScannedBook ToData(WalkedBook book, bool oneshot, NamingRules rules) =>
        Book(book.Path, book.Size, book.LastWriteUtc, oneshot, rules);

    /// <summary>A book file with what its name says (title and number, see <see cref="BookNameParser"/>)</summary>
    internal static DataScannedBook Book(string path, long size, DateTime lastWriteUtc, bool oneshot, NamingRules rules)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var parsed = BookNameParser.Parse(name, rules);
        return new DataScannedBook(path, name, size, lastWriteUtc, oneshot, parsed.DisplayTitle, parsed.Number, parsed.NumberSort);
    }

    /// <summary>A series folder with its readable title (see <see cref="FolderTitles"/>) and what the folders above it say</summary>
    internal static DataScannedSeries Series(LibraryFolders folders, string path, DateTime lastModified, IReadOnlyList<DataScannedBook> books, NamingRules rules)
    {
        var name = Path.GetFileName(path);
        var parent = ParentOf(folders, path);
        var folder = parent.Length == 0 ? name : parent + "/" + name;
        var author = folders.Rules.AuthorFolder(folder, books.Select(book => folders.Relative(Path.GetDirectoryName(book.Url) ?? "") ?? ""));
        return new(path, name, lastModified,
            Title: FolderTitles.Of(author, folder, books.Select(book => BookNameParser.Parse(book.Name, rules).Series), rules),
            Folder: parent, FolderAuthor: author is null ? null : FolderRules.PersonName(FolderRules.Name(author)));
    }

    /// <summary>A book that is a series of its own</summary>
    internal static DataScannedSeries Oneshot(LibraryFolders folders, WalkedBook book, string name, NamingRules rules)
    {
        var parent = ParentOf(folders, book.Path);
        return new(book.Path, name, book.LastWriteUtc, Oneshot: true, Title: BookNameParser.Parse(name, rules).CleanName, Folder: parent,
            FolderAuthor: folders.Rules.AuthorOfBookIn(parent));
    }

    /// <summary>The folder a series lies in, relative to the library folder</summary>
    private static string ParentOf(LibraryFolders folders, string seriesUrl) => folders.Relative(Path.GetDirectoryName(seriesUrl) ?? folders.Root) ?? "";

    /// <summary>
    /// Adds the books put in a series from elsewhere (whose files exist and the library scans) to its books; one whose folder cannot
    /// be read right now as the database knows it (<paramref name="kept"/>)
    /// </summary>
    internal static void AddJoinedBooks(Library library, string seriesUrl, BookPlaces places, List<DataScannedBook> books, NamingRules rules, Func<string, BookFileRow?> kept)
    {
        foreach (var bookUrl in places.JoinedBooks(seriesUrl))
        {
            if (!Accepts(library, Path.GetFileName(bookUrl)) || books.Any(book => book.Url == bookUrl))
            {
                continue;
            }
            var file = new FileInfo(bookUrl);
            if (file.Exists && file.LinkTarget is null)
            {
                books.Add(Book(bookUrl, file.Length, file.LastWriteTimeUtc, false, rules));
            }
            else if (kept(bookUrl) is { } stored)
            {
                books.Add(Book(bookUrl, stored.FileSize, stored.FileLastModified, false, rules));
            }
        }
    }

    /// <summary>
    /// The series' modification time: its folder's, or with Komga's <c>scanForceModifiedTime</c> the latest of the folder and its books
    /// (for file systems that do not update a folder's time when a file in it changes). Komga needs it to notice changed books at
    /// all; this scanner compares every file anyway, so the option only changes the series' <c>fileLastModified</c>.
    /// </summary>
    internal static DateTime SeriesTime(Library library, LibraryFolders folders, string folder, IReadOnlyList<DataScannedBook> books)
    {
        // a series only in the write folder: that folder's time
        var time = FolderTime(Directory.Exists(folder) ? folder : folders.Twin(folder) ?? folder);
        if (library.ScanForceModifiedTime)
        {
            foreach (var book in books)
            {
                if (book.FileLastModified > time)
                {
                    time = book.FileLastModified;
                }
            }
        }
        return time;
    }

    private static DateTime FolderTime(string path)
    {
        try
        {
            return Directory.GetLastWriteTimeUtc(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return DateTime.UnixEpoch;
        }
    }

    /// <summary>The series url of a stored book (its folder, a folder of the write folder mapped to the root, see <see cref="LibraryFolders"/>)</summary>
    internal static string? SeriesUrlOf(LibraryFolders folders, string bookUrl) => Path.GetDirectoryName(bookUrl) is { } folder ? folders.SeriesUrl(folder) : null;

    /// <summary>Whether a book is the one asked for, or in the series asked for; without either, every book is</summary>
    internal static bool Matches(BookFileRow book, string? seriesId, string? bookId) =>
        (seriesId is null || book.SeriesId == seriesId) && (bookId is null || book.Id == bookId);

    /// <summary>For move and rename detection: the file of a stored book is gone (also when its folder or the whole path cannot be read)</summary>
    internal static bool FileGone(string path) => !File.Exists(path);

    /// <summary>Whether a path is one of these folders or below one, such as the folders a walk could not read</summary>
    internal static bool IsUnderAny(string path, IReadOnlyList<string> roots)
    {
        foreach (var root in roots)
        {
            if (PathSafety.IsUnder(path, root))
            {
                return true;
            }
        }
        return false;
    }
}
