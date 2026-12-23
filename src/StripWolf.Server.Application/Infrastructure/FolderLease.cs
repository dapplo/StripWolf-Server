namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// A folder the server is about to put a file into (a series folder, the folder of a converted CBZ, a folder of an import folder).
/// <see cref="Open"/> creates what is missing; <see cref="Dispose"/> removes the folders it created again when they are still empty,
/// because the conversion, upload, move or download they were made for failed. As long as it is open, no clean-up
/// (<see cref="DeleteEmpty"/>, <see cref="Sweep"/>) takes the folder away. Only empty folders are ever removed.
/// </summary>
public sealed class FolderLease : IDisposable
{
    /// <summary>Creating and removing folders never overlap: an empty folder is not removed between its creation and its lease</summary>
    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, int> InUse = new(StringComparer.Ordinal);

    private readonly List<string> _created;
    private bool _disposed;

    private FolderLease(string path, List<string> created)
    {
        Path = path;
        _created = created;
    }

    /// <summary>The full path of the folder</summary>
    public string Path { get; }

    /// <summary>
    /// Opens the folder <paramref name="components"/> below <paramref name="root"/> (which is created too when it is missing)
    /// </summary>
    /// <param name="before">Checks a folder before it is created (or found); what it throws ends the opening</param>
    /// <param name="after">Checks a folder once it exists; what it throws ends the opening</param>
    public static FolderLease Open(string root, IEnumerable<string> components, Action<string>? before = null, Action<string>? after = null)
    {
        var folder = System.IO.Path.TrimEndingDirectorySeparator(root);
        var created = new List<string>();
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(folder);
                foreach (var component in components)
                {
                    folder = System.IO.Path.Join(folder, component);
                    before?.Invoke(folder);
                    if (!Directory.Exists(folder))
                    {
                        Directory.CreateDirectory(folder);
                        created.Add(folder);
                    }
                    after?.Invoke(folder);
                }
            }
            catch
            {
                DeleteCreated(created);
                throw;
            }
            InUse[folder] = InUse.GetValueOrDefault(folder) + 1;
        }
        return new FolderLease(folder, created);
    }

    /// <summary>Opens the folder a file below <paramref name="root"/> lies in</summary>
    public static FolderLease OpenFor(string root, string file)
    {
        var relative = System.IO.Path.GetRelativePath(root, System.IO.Path.GetDirectoryName(file) ?? root);
        return Open(root, relative == "." ? [] : relative.Split(System.IO.Path.DirectorySeparatorChar));
    }

    public void Dispose()
    {
        lock (Gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (InUse[Path] == 1)
            {
                InUse.Remove(Path);
            }
            else
            {
                InUse[Path]--;
            }
            DeleteCreated(_created);
        }
    }

    /// <summary>
    /// Removes <paramref name="folder"/> when it is empty, then the folders above it that this left empty, up to (not including)
    /// <paramref name="root"/>
    /// </summary>
    public static void DeleteEmpty(string root, string? folder)
    {
        root = System.IO.Path.TrimEndingDirectorySeparator(root);
        lock (Gate)
        {
            while (folder is not null && PathSafety.IsUnder(folder, root) && System.IO.Path.TrimEndingDirectorySeparator(folder) != root && TryDelete(folder))
            {
                folder = System.IO.Path.GetDirectoryName(folder);
            }
        }
    }

    /// <summary>
    /// Removes every empty folder below <paramref name="root"/>, also those that hold nothing but empty folders; never the root, a link,
    /// a folder that changed after <paramref name="unchangedSince"/>, nor anything in a folder that is not the server's to clean up: NAS
    /// system folders and hidden folders, except the <paramref name="ownHidden"/> ones directly below the root. Returns how many.
    /// </summary>
    public static int Sweep(string root, DateTime unchangedSince, IReadOnlyCollection<string> ownHidden, CancellationToken cancellationToken = default)
    {
        var removed = 0;
        foreach (var folder in SubFolders(root).Where(folder => !folder.Name.StartsWith('.') || ownHidden.Contains(folder.Name)))
        {
            SweepFolder(folder, unchangedSince, ref removed, cancellationToken);
        }
        return removed;
    }

    private static void SweepFolder(DirectoryInfo folder, DateTime unchangedSince, ref int removed, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // read before the folders in it are removed, which changes it
        var settled = folder.LastWriteTimeUtc <= unchangedSince;
        foreach (var sub in SubFolders(folder.FullName).Where(sub => !sub.Name.StartsWith('.')))
        {
            SweepFolder(sub, unchangedSince, ref removed, cancellationToken);
        }
        if (!settled)
        {
            return;
        }
        lock (Gate)
        {
            if (TryDelete(folder.FullName))
            {
                removed++;
            }
        }
    }

    /// <summary>The folders in a folder that a clean-up may enter; none when it cannot be read</summary>
    private static List<DirectoryInfo> SubFolders(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
                .Where(sub => sub.Name is not ("@eaDir" or "#recycle" or "#snapshot") && sub.LinkTarget is null)
                .ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void DeleteCreated(List<string> created)
    {
        for (var index = created.Count - 1; index >= 0 && TryDelete(created[index]); index--)
        {
        }
    }

    /// <summary>Removes one empty folder nobody uses (under the gate); false when it stays</summary>
    private static bool TryDelete(string folder)
    {
        try
        {
            if (InUse.ContainsKey(System.IO.Path.TrimEndingDirectorySeparator(folder)) || new DirectoryInfo(folder) is not { Exists: true, LinkTarget: null }
                || Directory.EnumerateFileSystemEntries(folder).Any())
            {
                return false;
            }
            // not recursive: a file that came in the meantime makes it fail, never disappear
            Directory.Delete(folder);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
