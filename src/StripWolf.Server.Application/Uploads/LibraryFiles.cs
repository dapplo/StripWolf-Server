using System.Buffers;
using System.IO.Hashing;

namespace StripWolf.Server.Application.Uploads;

/// <summary>A refused write under a library root (read-only library, a path outside the root, a link, a name conflict)</summary>
public sealed class LibraryWriteException(string message, bool conflict = false) : IOException(message)
{
    /// <summary>The target already exists</summary>
    public bool Conflict { get; } = conflict;
}

/// <summary>
/// The only way the server writes into a library. New books go to its root when it is <see cref="Library.Writable"/>, else to its
/// <see cref="Library.WritePath"/> (<see cref="LibraryRoots.BooksFolder"/>), converted CBZs to its write folder as long as it has one
/// (<see cref="LibraryRoots.WriteFolder"/>). Files are only written and deleted in these two. Every method refuses a library without such a folder and any path whose canonical form (all
/// links resolved) is not strictly inside it, and never follows a symbolic link at the final component. Series folders must be
/// plain folders directly in one of them: a linked folder is refused even when it points inside it, so the path the scanner
/// sees is the path that was written. Book files there are only ever changed as a whole (<see cref="Replace"/>, through
/// <see cref="FileDetails.BookFileWriter"/>: the panel editor's "Save panels into the file" and the book details written into the
/// files). Nothing else in the server creates, changes, moves or deletes files of a library (the scanner and the
/// readers only read).
/// </summary>
public static class LibraryFiles
{
    /// <summary>Suffix of the hidden temp name a file has in the target folder before its final rename</summary>
    public const string TempSuffix = ".stripwolf-upload";

    /// <summary>Mode of stored book files: readable by other NAS users (the library may be shared over SMB), writable by the server only</summary>
    private const UnixFileMode StoredFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    /// <summary>The canonical write folder of a library (<see cref="LibraryRoots.WriteFolder"/>); refuses a library without one</summary>
    public static string WritableRoot(Library library) =>
        Canonical(LibraryRoots.WriteFolder(library) ?? throw new LibraryWriteException("The library is read-only and has no write folder"));

    /// <summary>The canonical folder new books of a library go to (<see cref="LibraryRoots.BooksFolder"/>); refuses a library without one</summary>
    public static string BooksRoot(Library library) =>
        Canonical(LibraryRoots.BooksFolder(library) ?? throw new LibraryWriteException("The library is read-only and has no write folder"));

    /// <summary>The canonical folders files may be written to and deleted from: the write folder, and the root of a writable library</summary>
    private static List<string> WritableRoots(Library library)
    {
        var roots = new List<string> { WritableRoot(library) };
        if (library.Writable && !string.IsNullOrEmpty(library.WritePath))
        {
            roots.Add(Canonical(library.Root));
        }
        return roots;
    }

    private static string Canonical(string folder)
    {
        string root;
        try
        {
            root = PathSafety.GetCanonicalPath(folder);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException)
        {
            throw new LibraryWriteException("The library folder cannot be resolved");
        }
        if (!Directory.Exists(root))
        {
            throw new LibraryWriteException("The library folder does not exist");
        }
        return root;
    }

    /// <summary>
    /// The folder of a converted CBZ: <paramref name="relativeFolder"/> (the original's folder relative to its library folder, "" for
    /// the top, '/' separated) inside <see cref="LibraryRoots.ConvertedFolderName"/> of the write folder, created when missing (and
    /// removed again with the lease when nothing was stored in it)
    /// </summary>
    public static FolderLease OpenConvertedFolder(Library library, string relativeFolder) =>
        OpenPlainFolders(WritableRoot(library), [LibraryRoots.ConvertedFolderName, .. Components(relativeFolder)]);

    /// <summary>
    /// The folder for a series, created when missing (and removed again with the lease when nothing was stored in it): a sanitized folder path relative to the folder new books go to ('/' separated: a series
    /// of the root in a sub-folder keeps its place, so the scanner sees it as part of that series), or null/empty for that
    /// folder itself. Every component must be a plain folder (no link) whose canonical path is its lexical one.
    /// </summary>
    public static FolderLease OpenSeriesFolder(Library library, string? folderPath) =>
        OpenPlainFolders(BooksRoot(library), Components(folderPath ?? ""));

    private static List<string> Components(string relative)
    {
        var components = relative.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (components.Count > 64)
        {
            throw new LibraryWriteException("Invalid folder");
        }
        return components;
    }

    private static FolderLease OpenPlainFolders(string root, IReadOnlyList<string> components)
    {
        root = root.TrimEnd(Path.DirectorySeparatorChar);
        foreach (var component in components)
        {
            CheckSingleComponent(component);
        }
        return FolderLease.Open(root, components, before: folder =>
        {
            if (new FileInfo(folder).LinkTarget is not null)
            {
                throw new LibraryWriteException("The folder is a link");
            }
            if (File.Exists(folder))
            {
                throw new LibraryWriteException("A file is in the way of the folder", conflict: true);
            }
        }, after: folder =>
        {
            if (CheckCanonical(folder, root, mustBeDirectChild: false) != folder)
            {
                throw new LibraryWriteException("The folder must be a plain folder in the library folder");
            }
        });
    }

    /// <summary>
    /// The full path of a file in a folder of the library, checked: a single component name, inside the root, not a link.
    /// </summary>
    public static string ResolveFile(Library library, string folder, string fileName)
    {
        CheckSingleComponent(fileName);
        var path = Path.Join(folder, fileName);
        CheckWritable(library, path);
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new LibraryWriteException("The target is a link");
        }
        return path;
    }

    /// <summary>
    /// Moves a finished file from outside the libraries (the upload temp folder) to <paramref name="target"/> (from
    /// <see cref="ResolveFile"/>): first to a hidden temp name in the target folder (a copy when the temp folder is on another
    /// volume), then one atomic rename. Without <paramref name="overwrite"/> an existing target is never replaced
    /// (<see cref="LibraryWriteException.Conflict"/>); with it, readers of the old file keep their open handle.
    /// </summary>
    public static void MoveInto(Library library, string source, string target, bool overwrite)
    {
        var folder = Path.GetDirectoryName(target) ?? throw new LibraryWriteException("Invalid target");
        CheckWritable(library, target);
        if (!overwrite && Exists(target))
        {
            throw new LibraryWriteException("The file already exists", conflict: true);
        }
        var temp = Path.Join(folder, "." + Guid.NewGuid().ToString("N") + TempSuffix);
        try
        {
            File.Move(source, temp);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, StoredFileMode);
            }
            // Checked again right before the rename (the folder could have been swapped for a link meanwhile)
            CheckWritable(library, target);
            if (new FileInfo(target).LinkTarget is not null)
            {
                throw new LibraryWriteException("The target is a link");
            }
            try
            {
                File.Move(temp, target, overwrite);
            }
            catch (IOException) when (!overwrite && Exists(target))
            {
                throw new LibraryWriteException("The file already exists", conflict: true);
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>
    /// Deletes a book file in the write folder, or under the root of a writable library (not a link, inside the folder), and the
    /// folders this leaves empty (never the write folder or root itself)
    /// </summary>
    public static void Delete(Library library, string path)
    {
        var root = CheckWritable(library, path);
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new LibraryWriteException("The file is a link");
        }
        File.Delete(path);
        FolderLease.DeleteEmpty(root, Path.GetDirectoryName(PathSafety.GetCanonicalPath(path)));
    }

    /// <summary>
    /// Like <see cref="MoveInto"/> without overwriting, but leaves the source: it is written to disk under a hidden name first, so a
    /// complete file always exists under a name the server knows, also when the two folders are on different volumes.
    /// Returns the checksum of the bytes it wrote (as <c>IComicFiles.ComputeHash</c>), so nobody has to read the copy again for it.
    /// With <paramref name="keepTime"/> the copy has the source's modification time from the moment it has its name.
    /// </summary>
    public static async Task<string> CopyIntoAsync(Library library, string source, string target, CancellationToken cancellationToken, bool keepTime = false)
    {
        CheckWritable(library, target);
        var temp = Path.Join(Path.GetDirectoryName(target), "." + Guid.NewGuid().ToString("N") + TempSuffix);
        var hash = new XxHash128();
        var buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
            {
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    hash.Append(buffer.AsSpan(0, read));
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
                output.Flush(flushToDisk: true);
            }
            if (keepTime)
            {
                File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(source));
            }
            MoveInto(library, temp, target, overwrite: false);
            return Convert.ToHexStringLower(hash.GetCurrentHash());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            File.Delete(temp);
        }
    }

    /// <summary>True when <see cref="Delete"/> would accept the path (a file in the write folder, or under a writable root)</summary>
    public static bool CanDelete(Library library, string path)
    {
        try
        {
            CheckWritable(library, path);
            return true;
        }
        catch (LibraryWriteException)
        {
            return false;
        }
    }

    private static string CheckWritable(Library library, string path)
    {
        LibraryWriteException? refused = null;
        foreach (var root in WritableRoots(library))
        {
            try
            {
                CheckCanonical(path, root, mustBeDirectChild: false);
                return root;
            }
            catch (LibraryWriteException exception)
            {
                refused = exception;
            }
        }
        throw refused ?? new LibraryWriteException("The path leaves the library folder");
    }

    /// <summary>
    /// Replaces a book file where <see cref="Delete"/> may delete it (the write folder, or under the root of a writable library) with
    /// what <paramref name="write"/> writes: first into a hidden temp name in the same folder (flushed to disk), then one atomic
    /// rename over the file, so a failure leaves the file as it was and readers of the old file keep their open handle. The file keeps
    /// its permissions. Refuses a link.
    /// </summary>
    public static void Replace(Library library, string path, Action<Stream> write)
    {
        ArgumentNullException.ThrowIfNull(write);
        CheckWritable(library, path);
        if (new FileInfo(path).LinkTarget is not null || !File.Exists(path))
        {
            throw new LibraryWriteException("The file is a link or does not exist");
        }
        var folder = Path.GetDirectoryName(path) ?? throw new LibraryWriteException("Invalid target");
        var temp = Path.Join(folder, "." + Guid.NewGuid().ToString("N") + TempSuffix);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, File.GetUnixFileMode(path));
            }
            // Checked again right before the rename (the folder could have been swapped for a link meanwhile)
            CheckWritable(library, path);
            if (new FileInfo(path).LinkTarget is not null)
            {
                throw new LibraryWriteException("The file is a link");
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    /// <summary>
    /// Gives a file of the write folder (or a writable root) another name in the same folder, with one atomic rename. Never replaces a file
    /// (<see cref="LibraryWriteException.Conflict"/>), refuses a link.
    /// </summary>
    public static void Rename(Library library, string path, string fileName)
    {
        CheckWritable(library, path);
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new LibraryWriteException("The file is a link");
        }
        var target = ResolveFile(library, Path.GetDirectoryName(path) ?? throw new LibraryWriteException("Invalid target"), fileName);
        if (Exists(target))
        {
            throw new LibraryWriteException("The file already exists", conflict: true);
        }
        File.Move(path, target, overwrite: false);
    }

    /// <summary>
    /// Moves a file of a writable library to another folder of it (from <see cref="ResolveFile"/>), with its size and time, and removes the
    /// folders this leaves empty. Never replaces a file (<see cref="LibraryWriteException.Conflict"/>), refuses a link.
    /// </summary>
    public static void Move(Library library, string path, string target)
    {
        var root = CheckWritable(library, path);
        CheckWritable(library, target);
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new LibraryWriteException("The file is a link");
        }
        if (Exists(target))
        {
            throw new LibraryWriteException("The file already exists", conflict: true);
        }
        File.Move(path, target, overwrite: false);
        FolderLease.DeleteEmpty(root, Path.GetDirectoryName(path));
    }

    /// <summary>
    /// Removes the folders without anything in them that lie in the write folder, or, for a writable library without one, only in the
    /// folder of its converted CBZs: the other folders of a root are the admin's own. See <see cref="FolderLease.Sweep"/>. Returns how many.
    /// </summary>
    public static int DeleteEmptyFolders(Library library, DateTime unchangedSince, CancellationToken cancellationToken)
    {
        var root = WritableRoot(library);
        return string.IsNullOrEmpty(library.WritePath)
            ? FolderLease.Sweep(Path.Join(root, LibraryRoots.ConvertedFolderName), unchangedSince, [], cancellationToken)
            : FolderLease.Sweep(root, unchangedSince, [LibraryRoots.ConvertedFolderName], cancellationToken);
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget is not null;

    private static void CheckSingleComponent(string name)
    {
        if (name.Length == 0 || name is "." or ".." || name.Contains('/') || name.Contains('\\') || name.Contains('\0'))
        {
            throw new LibraryWriteException("Invalid name");
        }
    }

    /// <summary>The canonical path; refused unless it is strictly inside the root (and, for series folders, equal to its lexical path directly in the root)</summary>
    private static string CheckCanonical(string path, string root, bool mustBeDirectChild)
    {
        string canonical;
        try
        {
            canonical = PathSafety.GetCanonicalPath(path);
        }
        catch (IOException)
        {
            throw new LibraryWriteException("The path cannot be resolved");
        }
        if (!PathSafety.IsUnder(canonical, root) || canonical == root.TrimEnd(Path.DirectorySeparatorChar) && mustBeDirectChild)
        {
            throw new LibraryWriteException("The path leaves the library folder");
        }
        if (mustBeDirectChild && (canonical != path || Path.GetDirectoryName(canonical) != root.TrimEnd(Path.DirectorySeparatorChar)))
        {
            throw new LibraryWriteException("The series folder must be a plain folder in the library folder");
        }
        return canonical;
    }
}
