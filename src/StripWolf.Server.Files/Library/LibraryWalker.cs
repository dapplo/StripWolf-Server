using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Formats;
using StripWolf.Server.Domain.Sorting;

namespace StripWolf.Server.Files.Library;

/// <summary>
/// Walks a library folder like Komga's file-system scanner: every folder that directly contains book files
/// (<see cref="BookFormats.BookExtensions"/>) is a series; files in the root are one-shots.
/// <para>
/// Safety: hidden files and folders (dot names) are skipped. Symbolic links are followed only when their canonical target
/// stays inside the canonical root; links that point outside are refused (recorded in <see cref="LibraryScan.Errors"/>), and
/// every folder is visited once (by canonical path), so link loops end. Unreadable folders are recorded and skipped; the
/// walk never throws for them.
/// </para>
/// Stateless and thread-safe; synchronous (run it on a background worker).
/// </summary>
public static class LibraryWalker
{
    /// <summary>Walks a library root with the default options.</summary>
    /// <exception cref="DirectoryNotFoundException">The root does not exist or is not a folder (e.g. an unmounted share).</exception>
    public static LibraryScan Scan(string root, CancellationToken cancellationToken = default) =>
        Scan(root, LibraryWalkerOptions.Default, cancellationToken);

    /// <summary>Walks a library root.</summary>
    /// <exception cref="DirectoryNotFoundException">
    /// The root does not exist or is not a folder (e.g. an unmounted share). This is an exception, not an empty result, so a
    /// missing share is never mistaken for a library whose books were all deleted.
    /// </exception>
    public static LibraryScan Scan(string root, LibraryWalkerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentNullException.ThrowIfNull(options);

        var canonicalRoot = PathSafety.GetCanonicalPath(root);
        if (!Directory.Exists(canonicalRoot))
        {
            throw new DirectoryNotFoundException($"The library folder does not exist or is not accessible: {root}");
        }
        return Walk(canonicalRoot, canonicalRoot, canonicalRoot, 0, recursive: true, options, cancellationToken);
    }

    /// <summary>
    /// Walks one folder of a library (the file watcher's incremental scan) with the rules of <see cref="Scan(string, LibraryWalkerOptions, CancellationToken)"/>:
    /// books directly in the root are one-shots, books in any other folder a series; links must stay inside the root. With
    /// <paramref name="recursive"/> false only the folder's own files are listed.
    /// </summary>
    /// <param name="root">The library root.</param>
    /// <param name="folder">A folder under (or equal to) <paramref name="root"/>, as the full scan names it (the root's canonical path, then the names below).</param>
    /// <param name="recursive">Walk the sub-folders too.</param>
    /// <param name="options">The walker options.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="DirectoryNotFoundException">The root or the folder does not exist, or the folder is not inside the root.</exception>
    public static LibraryScan ScanFolder(string root, string folder, bool recursive, LibraryWalkerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentNullException.ThrowIfNull(options);

        var canonicalRoot = PathSafety.GetCanonicalPath(root);
        if (!Directory.Exists(canonicalRoot) || !Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException($"The folder does not exist or is not accessible: {folder}");
        }
        var canonicalFolder = PathSafety.GetCanonicalPath(folder);
        var start = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!PathSafety.IsUnder(canonicalFolder, canonicalRoot) || !PathSafety.IsUnder(start, canonicalRoot))
        {
            throw new DirectoryNotFoundException($"The folder is not inside the library: {folder}");
        }
        var relative = Path.GetRelativePath(canonicalRoot, start);
        var depth = relative == "." ? 0 : relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Length;
        if (depth > options.MaxDepth)
        {
            throw new DirectoryNotFoundException($"The folder is deeper than {options.MaxDepth} folders below the library root: {folder}");
        }
        return Walk(canonicalRoot, depth == 0 ? canonicalRoot : start, canonicalFolder, depth, recursive, options, cancellationToken);
    }

    private static LibraryScan Walk(string canonicalRoot, string start, string canonicalStart, int startDepth, bool recursive, LibraryWalkerOptions options,
        CancellationToken cancellationToken)
    {
        var series = new List<WalkedSeries>();
        var oneShots = new List<WalkedBook>();
        IReadOnlyList<ScannedArtwork> rootArtwork = [];
        var errors = new List<ScanError>();
        var visited = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal) { canonicalStart };
        var pending = new Stack<(string Path, string Canonical, int Depth)>();
        pending.Push((start, canonicalStart, startDepth));

        var enumerationOptions = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            ReturnSpecialDirectories = false,
            AttributesToSkip = 0,
            MatchType = MatchType.Simple,
        };

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (directory, canonicalDirectory, depth) = pending.Pop();
            var books = new List<WalkedBook>();
            List<ScannedArtwork>? artwork = null;

            foreach (var item in Enumerate(directory, enumerationOptions, errors))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = item.Name;
                if (name.StartsWith('.') || (OperatingSystem.IsWindows() && item.Attributes.HasFlag(FileAttributes.Hidden)))
                {
                    continue;
                }

                if (item is DirectoryInfo)
                {
                    if (!recursive || options.ExcludedDirectoryNames.Contains(name))
                    {
                        continue;
                    }

                    if (!TryGetCanonical(item, canonicalDirectory, canonicalRoot, errors, out var canonical) || !visited.Add(canonical))
                    {
                        continue;
                    }

                    if (depth + 1 > options.MaxDepth)
                    {
                        errors.Add(new ScanError(item.FullName, $"Deeper than {options.MaxDepth} folders below the library root."));
                        continue;
                    }

                    pending.Push((item.FullName, canonical, depth + 1));
                }
                else if (BookFormats.IsBookFile(name))
                {
                    if (!TryGetCanonical(item, canonicalDirectory, canonicalRoot, errors, out _))
                    {
                        continue;
                    }

                    try
                    {
                        var file = (FileInfo)item;
                        if (file.LinkTarget is not null)
                        {
                            // Size and time of the target, not of the link
                            file = new FileInfo(file.FullName);
                            if (!file.Exists)
                            {
                                errors.Add(new ScanError(item.FullName, "Broken symbolic link."));
                                continue;
                            }
                        }

                        books.Add(new WalkedBook(file.FullName, name, file.Length, file.LastWriteTimeUtc));
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        errors.Add(new ScanError(item.FullName, exception.Message));
                    }
                }
                else if (options.CollectArtwork && LocalArtworkFiles.IsCandidate(name) && TryGetArtwork((FileInfo)item, canonicalDirectory, canonicalRoot) is { } image)
                {
                    (artwork ??= []).Add(image);
                }
            }

            if (books.Count == 0)
            {
                continue;
            }

            options.BooksFound?.Invoke(books.Count);
            books.Sort((x, y) => NaturalComparer.Instance.Compare(x.FileName, y.FileName));
            if (depth == 0)
            {
                oneShots.AddRange(books);
                rootArtwork = artwork ?? (IReadOnlyList<ScannedArtwork>)[];
            }
            else
            {
                series.Add(new WalkedSeries(directory, Path.GetFileName(directory), books, artwork ?? (IReadOnlyList<ScannedArtwork>)[]));
            }
        }

        series.Sort((x, y) => NaturalComparer.Instance.Compare(x.Path, y.Path));
        return new LibraryScan { Root = canonicalRoot, Series = series, OneShots = oneShots, RootArtwork = rootArtwork, Errors = errors };
    }

    /// <summary>
    /// The artwork candidates directly in one folder under <paramref name="root"/> (for a metadata refresh of single series or books,
    /// without a walk), with the walker's rules. Null when the folder cannot be read or is not under the root.
    /// </summary>
    public static IReadOnlyList<ScannedArtwork>? ListArtwork(string directory, string root)
    {
        var list = new List<ScannedArtwork>();
        try
        {
            var canonicalRoot = PathSafety.GetCanonicalPath(root);
            var canonicalDirectory = PathSafety.GetCanonicalPath(directory);
            if (!PathSafety.IsUnder(canonicalDirectory, canonicalRoot))
            {
                return null;
            }
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", new EnumerationOptions { AttributesToSkip = 0, MatchType = MatchType.Simple }))
            {
                if (!file.Name.StartsWith('.') && LocalArtworkFiles.IsCandidate(file.Name) && TryGetArtwork(file, canonicalDirectory, canonicalRoot) is { } image)
                {
                    list.Add(image);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
        return list;
    }

    /// <summary>
    /// An artwork candidate with the size and time of the file (of the target for a link that stays inside the root). A link that
    /// leaves the root, a broken link or an unreadable entry is skipped silently: artwork is optional, so it is not a scan error.
    /// </summary>
    private static ScannedArtwork? TryGetArtwork(FileInfo file, string canonicalDirectory, string canonicalRoot)
    {
        try
        {
            if (file.LinkTarget is not null)
            {
                var canonical = PathSafety.GetCanonicalPath(Path.Join(canonicalDirectory, file.Name));
                if (!PathSafety.IsUnder(canonical, canonicalRoot))
                {
                    return null;
                }
                file = new FileInfo(file.FullName);
                if (!file.Exists)
                {
                    return null;
                }
            }
            return new ScannedArtwork(file.FullName, file.Name, file.Length, file.LastWriteTimeUtc);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The canonical path of an item; for a symbolic link it is resolved and must stay under the root.
    /// Returns false (with an error recorded) for links that escape the root or cannot be resolved.
    /// </summary>
    private static bool TryGetCanonical(FileSystemInfo item, string canonicalParent, string canonicalRoot, List<ScanError> errors, out string canonical)
    {
        canonical = Path.Join(canonicalParent, item.Name);
        try
        {
            if (item.LinkTarget is null)
            {
                return true;
            }

            canonical = PathSafety.GetCanonicalPath(canonical);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            errors.Add(new ScanError(item.FullName, exception.Message));
            return false;
        }

        if (!PathSafety.IsUnder(canonical, canonicalRoot))
        {
            errors.Add(new ScanError(item.FullName, "Symbolic link points outside the library root."));
            return false;
        }

        return true;
    }

    /// <summary>Enumerates a folder; errors (also in the middle of the enumeration) are recorded and end the folder.</summary>
    private static List<FileSystemInfo> Enumerate(string directory, EnumerationOptions options, List<ScanError> errors)
    {
        var items = new List<FileSystemInfo>();
        try
        {
            foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options))
            {
                items.Add(item);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            errors.Add(new ScanError(directory, exception.Message));
        }

        return items;
    }
}
