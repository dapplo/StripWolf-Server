using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Core.Library;

namespace StripWolf.Server.Uploads;

/// <summary>A refused write under a library root (read-only library, a path outside the root, a link, a name conflict)</summary>
public sealed class LibraryWriteException(string message, bool conflict = false) : IOException(message)
{
    /// <summary>The target already exists</summary>
    public bool Conflict { get; } = conflict;
}

/// <summary>
/// The only way the server writes under a library root. Every method refuses read-only libraries (<see cref="LibraryDto.Writable"/>
/// false) and any path whose canonical form (all links resolved) is not strictly inside the canonical root, and never follows a
/// symbolic link at the final component. Series folders must be plain folders directly in the root: a linked folder is refused even
/// when it points inside the root, so the path the scanner sees is the path that was written. Nothing else in the server creates,
/// changes, moves or deletes files under a library root (the scanner and the readers only read).
/// </summary>
public static class LibraryFiles
{
    /// <summary>Suffix of the hidden temp name a file has in the target folder before its final rename</summary>
    public const string TempSuffix = ".stripwolf-upload";

    /// <summary>Mode of stored book files: readable by other NAS users (the library may be shared over SMB), writable by the server only</summary>
    private const UnixFileMode StoredFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    /// <summary>The canonical root of a writable library; refuses read-only libraries</summary>
    public static string WritableRoot(LibraryDto library)
    {
        if (!library.Writable)
        {
            throw new LibraryWriteException("The library is read-only");
        }
        string root;
        try
        {
            root = PathSafety.GetCanonicalPath(library.Root);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException)
        {
            throw new LibraryWriteException("The library root cannot be resolved");
        }
        if (!Directory.Exists(root))
        {
            throw new LibraryWriteException("The library root does not exist");
        }
        return root;
    }

    /// <summary>
    /// The folder for a series (a single sanitized name, or null/empty for the root itself), created when missing. Refuses a folder
    /// that is a link or resolves anywhere but directly inside the root.
    /// </summary>
    public static string EnsureSeriesFolder(LibraryDto library, string? folderName)
    {
        var root = WritableRoot(library);
        if (string.IsNullOrEmpty(folderName))
        {
            return root;
        }
        CheckSingleComponent(folderName);
        var folder = Path.Join(root, folderName);
        if (new FileInfo(folder).LinkTarget is not null)
        {
            throw new LibraryWriteException("The series folder is a link");
        }
        if (File.Exists(folder))
        {
            throw new LibraryWriteException("A file is in the way of the series folder", conflict: true);
        }
        Directory.CreateDirectory(folder);
        CheckCanonical(folder, root, mustBeDirectChild: true);
        return folder;
    }

    /// <summary>
    /// The full path of a file in a folder of the library, checked: a single component name, inside the root, not a link.
    /// </summary>
    public static string ResolveFile(LibraryDto library, string folder, string fileName)
    {
        var root = WritableRoot(library);
        CheckSingleComponent(fileName);
        var path = Path.Join(folder, fileName);
        CheckCanonical(path, root, mustBeDirectChild: false);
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
    public static void MoveInto(LibraryDto library, string source, string target, bool overwrite)
    {
        var root = WritableRoot(library);
        var folder = Path.GetDirectoryName(target) ?? throw new LibraryWriteException("Invalid target");
        CheckCanonical(target, root, mustBeDirectChild: false);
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
            CheckCanonical(target, root, mustBeDirectChild: false);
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

    /// <summary>Deletes a book file of a writable library (not a link, inside the root)</summary>
    public static void Delete(LibraryDto library, string path)
    {
        var root = WritableRoot(library);
        CheckCanonical(path, root, mustBeDirectChild: false);
        if (new FileInfo(path).LinkTarget is not null)
        {
            throw new LibraryWriteException("The file is a link");
        }
        File.Delete(path);
    }

    /// <summary>Removes a folder of a writable library when it is empty (never the root); false when it stays</summary>
    public static bool DeleteFolderIfEmpty(LibraryDto library, string folder)
    {
        var root = WritableRoot(library);
        if (!Directory.Exists(folder) || new FileInfo(folder).LinkTarget is not null)
        {
            return false;
        }
        var canonical = CheckCanonical(folder, root, mustBeDirectChild: false);
        if (canonical == root || Directory.EnumerateFileSystemEntries(folder).Any())
        {
            return false;
        }
        try
        {
            Directory.Delete(folder, recursive: false);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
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
            throw new LibraryWriteException("The path leaves the library root");
        }
        if (mustBeDirectChild && (canonical != path || Path.GetDirectoryName(canonical) != root.TrimEnd(Path.DirectorySeparatorChar)))
        {
            throw new LibraryWriteException("The series folder must be a plain folder in the library root");
        }
        return canonical;
    }
}
