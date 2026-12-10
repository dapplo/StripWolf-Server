using StripWolf.Server.Configuration;
using StripWolf.Server.Core.Library;
using StripWolf.Server.Data;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Infrastructure;

namespace StripWolf.Server.Scanning;

/// <summary>
/// Validates library roots (untrusted admin input): canonicalized (links resolved), must be an existing folder, must not overlap
/// another library, must not contain or be inside the data folder, and must be inside one of <c>StripWolf:LibraryRoots</c> when
/// that list is set. Also re-checks that a book file is still under its library root before it is opened.
/// </summary>
public sealed class LibraryRoots(StripWolfOptions options, ServerPaths paths, LibraryRepository libraries)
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
    public async Task<string> ValidateAsync(string? root, string? exceptLibraryId, CancellationToken cancellationToken, bool writable = false)
    {
        if (string.IsNullOrWhiteSpace(root) || root.Length > 4096 || root.Contains('\0') || !Path.IsPathFullyQualified(root))
        {
            throw ApiException.BadRequest("The root must be an absolute folder path");
        }
        string canonical;
        try
        {
            canonical = PathSafety.GetCanonicalPath(root);
        }
        catch (IOException)
        {
            throw ApiException.BadRequest("The root folder could not be resolved");
        }
        var create = false;
        if (!Directory.Exists(canonical))
        {
            var parent = Path.GetDirectoryName(canonical);
            if (!writable || parent is null || !Directory.Exists(parent) || File.Exists(canonical))
            {
                throw ApiException.BadRequest("The root folder does not exist");
            }
            create = true;
        }
        if (PathSafety.IsUnder(canonical, paths.DataPath) || PathSafety.IsUnder(paths.DataPath, canonical))
        {
            throw ApiException.BadRequest("The root folder must not overlap the data folder");
        }
        if (_allowed.Count > 0 && !_allowed.Any(allowed => PathSafety.IsUnder(canonical, allowed)))
        {
            throw ApiException.BadRequest("The root folder is outside the allowed library roots");
        }
        foreach (var library in await libraries.ListAsync(LibraryAccess.All, cancellationToken))
        {
            if (library.Id == exceptLibraryId)
            {
                continue;
            }
            string other;
            try
            {
                other = PathSafety.GetCanonicalPath(library.Root);
            }
            catch (IOException)
            {
                other = library.Root;
            }
            if (PathSafety.IsUnder(canonical, other) || PathSafety.IsUnder(other, canonical))
            {
                throw ApiException.BadRequest("The root folder overlaps the library '" + library.Name + "'");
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
                throw ApiException.BadRequest("The root folder could not be created");
            }
        }
        if (writable)
        {
            CheckWritable(canonical);
        }
        return canonical;
    }

    /// <summary>Creates and deletes a temp file in the folder: the process must really be able to write there (not just per the mode bits)</summary>
    private static void CheckWritable(string folder)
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
            throw ApiException.BadRequest("The server cannot write to the root folder (a writable library needs write permission)");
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

    /// <summary>The canonical path of a book file if it is still inside its library's root, otherwise null</summary>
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
