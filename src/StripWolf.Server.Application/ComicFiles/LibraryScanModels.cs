using StripWolf.Server.Domain.Artwork;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Domain.Sorting;

namespace StripWolf.Server.Application.ComicFiles;

/// <summary>A book file found by the walker.</summary>
/// <param name="Path">The path as reached from the library root (inside the root; links are not replaced by their targets).</param>
/// <param name="FileName">The file name.</param>
/// <param name="Size">Size in bytes (of the link target for a symbolic link).</param>
/// <param name="LastWriteUtc">Last modification time, UTC.</param>
public sealed record WalkedBook(string Path, string FileName, long Size, DateTime LastWriteUtc);


/// <summary>A folder that directly contains at least one book: a series (named after the folder, as in Komga).</summary>
/// <param name="Path">The folder path as reached from the library root.</param>
/// <param name="Name">The folder name.</param>
/// <param name="Books">The books directly in the folder, in natural order of their file names.</param>
/// <param name="Artwork">
/// Image files directly in the folder that may be local artwork (<see cref="LocalArtworkFiles.IsCandidate"/>), only when
/// <see cref="LibraryWalkerOptions.CollectArtwork"/> is set; never opened.
/// </param>
public sealed record WalkedSeries(string Path, string Name, IReadOnlyList<WalkedBook> Books, IReadOnlyList<ScannedArtwork>? Artwork = null);


/// <summary>A folder or file the walker could not read or refused (recorded, the walk continued).</summary>
public sealed record ScanError(string Path, string Message);


/// <summary>The result of <see cref="LibraryWalker.Scan(string, CancellationToken)"/>.</summary>
public sealed class LibraryScan
{
    /// <summary>The canonical library root.</summary>
    public required string Root { get; init; }

    /// <summary>The series folders, in natural order of their paths.</summary>
    public required IReadOnlyList<WalkedSeries> Series { get; init; }

    /// <summary>Books directly in the root: one-shots (each becomes its own series).</summary>
    public required IReadOnlyList<WalkedBook> OneShots { get; init; }

    /// <summary>Artwork candidates directly in the root, when there are one-shots and <see cref="LibraryWalkerOptions.CollectArtwork"/> is set.</summary>
    public IReadOnlyList<ScannedArtwork> RootArtwork { get; init; } = [];

    /// <summary>
    /// What could not be read or was refused. When this is not empty the scan is incomplete: the scanner must not treat books
    /// below an unreadable folder as deleted.
    /// </summary>
    public required IReadOnlyList<ScanError> Errors { get; init; }
}


/// <summary>Settings of <see cref="LibraryWalker"/>.</summary>
public sealed class LibraryWalkerOptions
{
    /// <summary>The defaults.</summary>
    public static LibraryWalkerOptions Default { get; } = new();

    /// <summary>
    /// Folder names that are never entered (compared ignoring case), besides hidden (dot) folders. The defaults include the
    /// metadata folders a Synology NAS creates everywhere.
    /// </summary>
    public IReadOnlySet<string> ExcludedDirectoryNames { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "@eaDir", "#recycle", "#snapshot", "@Recycle", "__MACOSX", "$RECYCLE.BIN", "System Volume Information", "lost+found",
    };

    /// <summary>Folders deeper than this below the root are not entered (recorded as an error).</summary>
    public int MaxDepth { get; init; } = 64;

    /// <summary>
    /// Also list image files next to books (<see cref="LocalArtworkFiles.IsCandidate"/>) with size and time, for the library option
    /// <c>importLocalArtwork</c>. Same safety rules as books (no dot files, links only inside the root); nothing is opened.
    /// </summary>
    public bool CollectArtwork { get; init; }

    /// <summary>
    /// Called with the number of book files of each folder that has some, as the walk goes (scan progress); must return at once.
    /// </summary>
    public Action<int>? BooksFound { get; init; }
}
