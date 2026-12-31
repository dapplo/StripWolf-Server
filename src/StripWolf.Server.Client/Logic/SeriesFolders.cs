using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>A folder to open while browsing a library by folder</summary>
/// <param name="Path">Relative to the library folder, '/' separated</param>
/// <param name="Name">What it is called: the author's name for an author folder, else the folder's own</param>
/// <param name="Series">The series in it and below it</param>
/// <param name="IsAuthor">It stands for an author</param>
public sealed record FolderTile(string Path, string Name, int Series, bool IsAuthor);

/// <summary>Browsing a library by folder (<c>GET libraries/{id}/series-folders</c>, docs/folder-structure.md)</summary>
public static class SeriesFolders
{
    /// <summary>Series are in folders inside the library folder, so browsing by folder shows more than the plain list</summary>
    public static bool HasAny(IReadOnlyList<SeriesFolderDto> folders) => folders.Any(folder => folder.Path.Length > 0);

    /// <summary>The folders directly inside <paramref name="path"/> ("" for the library folder), in the server's order</summary>
    public static IReadOnlyList<FolderTile> In(IReadOnlyList<SeriesFolderDto> folders, string path)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            for (var above = folder.Path; above.Length > 0; above = FolderTree.Parent(above))
            {
                counts[above] = counts.GetValueOrDefault(above) + folder.SeriesCount;
            }
        }
        return folders.Where(folder => folder.Path.Length > 0 && FolderTree.Parent(folder.Path) == path)
            .Select(folder => new FolderTile(folder.Path, folder.Author ?? FolderTree.Name(folder.Path), counts[folder.Path], folder.Author is not null))
            .ToList();
    }

    /// <summary>The way to <paramref name="path"/>, from the top down to it</summary>
    public static IReadOnlyList<string> Trail(string path)
    {
        var trail = new List<string>();
        for (var above = path; above.Length > 0; above = FolderTree.Parent(above))
        {
            trail.Insert(0, above);
        }
        return trail;
    }
}
