
namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// Validates library roots (untrusted admin input): canonicalized (links resolved), must be an existing folder the server may read (a permission problem is reported as such, not as a missing folder), must not overlap
/// another library, must not contain or be inside the data folder, and must be inside one of <c>StripWolf:LibraryRoots</c> when
/// that list is set. Also re-checks that a book file is still under its library root before it is opened.
/// </summary>
public sealed class LibraryRoots(StripWolfOptions options, ServerPaths paths, ILibraryRepository libraries)
{
    private readonly IReadOnlyList<string> _allowed = options.LibraryRoots
        .Where(root => !string.IsNullOrWhiteSpace(root))
        .Select(PathSafety.GetCanonicalPath)
        .ToList();

    /// <summary>The canonical root, or a 400 with the reason</summary>
    /// <param name="root">The requested root (untrusted admin input)</param>
    /// <param name="exceptLibraryId">The library being changed (its own root does not overlap itself)</param>
    /// <param name="writable">
    /// A writable library: a missing folder is created when its parent exists (and is inside an allowed root), and the process must be
    /// able to create and delete a file in it
    /// </param>
    public Task<string> ValidateAsync(string? root, string? exceptLibraryId, CancellationToken cancellationToken, bool writable = false) =>
        ValidateFolderAsync(root, "root", exceptLibraryId, null, cancellationToken, writable);

    /// <summary>
    /// The canonical write folder of a library (<see cref="Domain.Library.WritePath"/>), or a 400 with the reason: the rules
    /// of a writable root (created when its parent exists, the server must be able to write there), and it must not overlap the
    /// library's own root, nor any other library's root or write folder
    /// </summary>
    public Task<string> ValidateWritePathAsync(string? path, string libraryRoot, string? exceptLibraryId, CancellationToken cancellationToken) =>
        ValidateFolderAsync(path, "write folder", exceptLibraryId, libraryRoot, cancellationToken, writable: true);

    /// <summary>
    /// The canonical import folder of a library (docs/imports.md), or a 400 with the reason: the rules of a write folder (created when
    /// its parent exists, the server must be able to write there, because it moves the originals aside), and it must not overlap any
    /// library's root or write folder, its own included
    /// </summary>
    public Task<string> ValidateImportPathAsync(string? path, CancellationToken cancellationToken) =>
        ValidateFolderAsync(path, "import folder", null, null, cancellationToken, writable: true);

    private async Task<string> ValidateFolderAsync(string? root, string what, string? exceptLibraryId, string? ownRoot, CancellationToken cancellationToken, bool writable)
    {
        if (string.IsNullOrWhiteSpace(root) || root.Length > 4096 || root.Contains('\0') || !Path.IsPathFullyQualified(root))
        {
            throw ServiceException.BadRequest($"The {what} must be an absolute folder path");
        }
        string canonical;
        try
        {
            canonical = PathSafety.GetCanonicalPath(root);
        }
        catch (UnauthorizedAccessException)
        {
            throw ServiceException.BadRequest(Unreachable(what));
        }
        catch (IOException)
        {
            throw ServiceException.BadRequest($"The {what} could not be resolved");
        }
        var create = false;
        switch (FolderBrowser.Probe(canonical))
        {
            case FolderState.NoPermission:
                throw ServiceException.BadRequest($"The {what} exists, but the server is not allowed to read it (check its permissions for the user the server runs as)");
            case FolderState.Unreachable:
                throw ServiceException.BadRequest(Unreachable(what));
            case FolderState.NotAFolder:
                throw ServiceException.BadRequest($"The {what} is a file, not a folder");
            case FolderState.Missing:
                var parent = Path.GetDirectoryName(canonical);
                if (!writable || parent is null || !Directory.Exists(parent))
                {
                    throw ServiceException.BadRequest($"The {what} does not exist");
                }
                create = true;
                break;
        }
        if (PathSafety.IsUnder(canonical, paths.DataPath) || PathSafety.IsUnder(paths.DataPath, canonical))
        {
            throw ServiceException.BadRequest($"The {what} must not overlap the data folder");
        }
        if (_allowed.Count > 0 && !_allowed.Any(allowed => PathSafety.IsUnder(canonical, allowed)))
        {
            throw ServiceException.BadRequest($"The {what} is outside the allowed library roots");
        }
        if (ownRoot is not null && Overlaps(canonical, ownRoot))
        {
            throw ServiceException.BadRequest($"The {what} must be outside the library's root (and the root outside it)");
        }
        foreach (var library in await libraries.ListAsync(LibraryAccess.All, cancellationToken))
        {
            if (library.Id == exceptLibraryId)
            {
                continue;
            }
            if (Overlaps(canonical, library.Root) || (!string.IsNullOrEmpty(library.WritePath) && Overlaps(canonical, library.WritePath)))
            {
                throw ServiceException.BadRequest($"The {what} overlaps the library '" + library.Name + "'");
            }
        }
        if (create)
        {
            try
            {
                Directory.CreateDirectory(canonical);
                canonical = PathSafety.GetCanonicalPath(canonical);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw ServiceException.BadRequest($"The {what} could not be created");
            }
        }
        if (writable)
        {
            CheckWritable(canonical, what);
        }
        return canonical;
    }

    private static string Unreachable(string what) =>
        $"The server cannot tell whether the {what} exists: it is not allowed to open a folder on the way (check the permissions for the user the server runs as)";

    private static bool Overlaps(string canonical, string folder)
    {
        string other;
        try
        {
            other = PathSafety.GetCanonicalPath(folder);
        }
        catch (IOException)
        {
            other = folder;
        }
        return PathSafety.IsUnder(canonical, other) || PathSafety.IsUnder(other, canonical);
    }

    /// <summary>Creates and deletes a temp file in the folder: the process must really be able to write there (not just per the mode bits)</summary>
    private static void CheckWritable(string folder, string what)
    {
        var probe = Path.Join(folder, ".stripwolf-write-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw ServiceException.BadRequest($"The server cannot write to the {what} (it needs write permission there)");
        }
        finally
        {
            try
            {
                File.Delete(probe);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // nothing was created
            }
        }
    }

    /// <summary>
    /// The hidden folder in a library's write folder that holds the CBZs of library conversions (<c>convertToCbz</c>), laid out like
    /// the library: the scanner never enters dot folders, so they never become books of their own
    /// </summary>
    public const string ConvertedFolderName = ".stripwolf-converted";

    /// <summary>
    /// The folder new books of a library go to, uploads and imports alike (as configured, not canonical): its root when the library is
    /// writable, else its write folder (<see cref="Domain.Library.WritePath"/>); null when it has neither
    /// </summary>
    public static string? BooksFolder(Domain.Library library) =>
        library.Writable ? library.Root : string.IsNullOrEmpty(library.WritePath) ? null : library.WritePath;

    /// <summary>
    /// The folder that holds the converted CBZs of a library as long as their originals are there (as configured, not canonical): its write folder
    /// (<see cref="Domain.Library.WritePath"/>), else its root when the library is writable; null when it has neither
    /// </summary>
    public static string? WriteFolder(Domain.Library library) =>
        !string.IsNullOrEmpty(library.WritePath) ? library.WritePath : library.Writable ? library.Root : null;

    /// <summary>The canonical path of a book file if it is still inside its library's root or write folder, otherwise null</summary>
    public static string? ResolveBookPath(string bookUrl, Domain.Library library) =>
        ResolveBookPath(bookUrl, library.Root) ?? (string.IsNullOrEmpty(library.WritePath) ? null : ResolveBookPath(bookUrl, library.WritePath));

    /// <summary>The canonical path of a book file if it is still inside the folder <paramref name="libraryRoot"/>, otherwise null</summary>
    public static string? ResolveBookPath(string bookUrl, string libraryRoot)
    {
        try
        {
            var path = PathSafety.GetCanonicalPath(bookUrl);
            var root = PathSafety.GetCanonicalPath(libraryRoot);
            return PathSafety.IsUnder(path, root) && path != root ? path : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
