
namespace StripWolf.Server.Application.Scanning;

/// <summary>A folder an incremental scan looks at: its own files, or (<see cref="Recursive"/>) everything below it</summary>
public sealed record ChangeScope(string Folder, bool Recursive)
{
    /// <summary>
    /// The stored series at <paramref name="seriesUrl"/> is inside this scope, so the scan decides whether it is still there: any
    /// series at or below a recursive scope; the series of the folder itself and the one-shots in it (<paramref name="oneshot"/>:
    /// the url is a book file) for a folder's own files.
    /// </summary>
    public bool Contains(string seriesUrl, bool oneshot) => Recursive
        ? PathSafety.IsUnder(seriesUrl, Folder)
        : seriesUrl == Folder || (oneshot && Path.GetDirectoryName(seriesUrl) == Folder);
}

/// <summary>Turns the changed paths of a library into the folders an incremental scan walks</summary>
public static class ChangeScopes
{
    /// <summary>More folders than this are scanned with one full scan instead</summary>
    public const int MaxScopes = 1000;

    /// <summary>
    /// The scopes with every series they touch as a whole: a change in a sub-folder of a folder that is one series
    /// (<see cref="FolderKind.Series"/>) walks that folder with everything below it, or its other books would look deleted
    /// </summary>
    public static IReadOnlyList<ChangeScope> WholeSeries(IReadOnlyList<ChangeScope> scopes, LibraryFolders folders)
    {
        if (!folders.Rules.Merges)
        {
            return scopes;
        }
        var whole = scopes.Select(scope => folders.SeriesUrl(scope.Folder) is var url && folders.HoldsSubFolders(url) ? new ChangeScope(url, true) : scope).Distinct().ToList();
        return whole.Where(scope => !whole.Any(outer => outer != scope && outer.Recursive && PathSafety.IsUnder(scope.Folder, outer.Folder))).ToList();
    }

    /// <summary>
    /// For every changed path: its folder's own files (a book added, changed, removed or renamed there; a folder created or removed
    /// there), and when the path is a folder now or is gone, everything below it (a folder moved in, or moved or deleted with its
    /// series). Scopes inside a recursive one are dropped, so no folder is walked twice. Null (a full scan) when a path is the root
    /// or outside it, or there are more than <see cref="MaxScopes"/> scopes.
    /// </summary>
    public static IReadOnlyList<ChangeScope>? From(string root, IEnumerable<string> paths, Func<string, bool> directoryExists, Func<string, bool> fileExists)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        var shallow = new HashSet<string>(StringComparer.Ordinal);
        var deep = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in paths)
        {
            var path = Path.TrimEndingDirectorySeparator(raw);
            if (path == root || !PathSafety.IsUnder(path, root) || Path.GetDirectoryName(path) is not { Length: > 0 } parent)
            {
                return null;
            }
            shallow.Add(parent);
            if (directoryExists(path) || !fileExists(path))
            {
                deep.Add(path);
            }
            if (shallow.Count + deep.Count > MaxScopes * 2)
            {
                return null;
            }
        }
        var deepSorted = deep.OrderBy(path => path.Length).ThenBy(path => path, StringComparer.Ordinal).ToList();
        var kept = new List<string>();
        foreach (var path in deepSorted)
        {
            if (!kept.Any(outer => PathSafety.IsUnder(path, outer)))
            {
                kept.Add(path);
            }
        }
        var scopes = kept.Select(path => new ChangeScope(path, true)).ToList();
        foreach (var folder in shallow.Order(StringComparer.Ordinal))
        {
            if (!kept.Any(outer => PathSafety.IsUnder(folder, outer)))
            {
                scopes.Add(new ChangeScope(folder, false));
            }
        }
        return scopes.Count > MaxScopes ? null : scopes;
    }
}
