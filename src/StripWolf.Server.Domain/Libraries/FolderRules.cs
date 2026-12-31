namespace StripWolf.Server.Domain;

/// <summary>What a folder of a library stands for (docs/folder-structure.md)</summary>
public enum FolderKind
{
    /// <summary>It only holds other folders together; every folder with books in it is a series of its own (Komga's rule)</summary>
    Group,

    /// <summary>It is named after a person, who wrote the series below it</summary>
    Author,

    /// <summary>It is one series, with the books of all its sub-folders</summary>
    Series,
}

/// <summary>
/// The folder structure of a library as an admin described it: what its top folders stand for, and the folders marked otherwise. Folders
/// are paths relative to the library folder, '/' separated. It only says how the files are read; nothing on the disk changes.
/// </summary>
public sealed class FolderRules(FolderKind top, IReadOnlyDictionary<string, FolderKind> folders)
{
    /// <summary>The most folders a library may mark</summary>
    public const int MaxFolders = 5000;

    private const int MaxPathLength = 1000;

    /// <summary>Komga's rule: every folder with books is a series</summary>
    public static FolderRules Default { get; } = new(FolderKind.Group, new Dictionary<string, FolderKind>(StringComparer.Ordinal));

    /// <summary>What a folder at the top of the library stands for while it is not marked itself</summary>
    public FolderKind Top { get; } = top;

    /// <summary>The marked folders</summary>
    public IReadOnlyDictionary<string, FolderKind> Folders { get; } = folders;

    /// <summary>Some folder may hold a series with its sub-folders</summary>
    public bool Merges { get; } = top == FolderKind.Series || folders.Values.Contains(FolderKind.Series);

    /// <summary>What a folder stands for: its mark, else the library's default for a top folder and a group further down</summary>
    public FolderKind KindOf(string folder) =>
        Folders.TryGetValue(folder, out var kind) ? kind : folder.Contains('/') ? FolderKind.Group : Top;

    /// <summary>The folder of the series that the books in <paramref name="folder"/> belong to: the outermost one marked as a series, else the folder itself</summary>
    public string SeriesFolder(string folder)
    {
        if (Merges)
        {
            foreach (var part in FromTop(folder))
            {
                if (KindOf(part) == FolderKind.Series)
                {
                    return part;
                }
            }
        }
        return folder;
    }

    /// <summary>The person the nearest author folder at or above <paramref name="folder"/> is named after, null without one</summary>
    public string? AuthorOf(string folder)
    {
        for (var part = folder; part.Length > 0; part = Parent(part))
        {
            if (KindOf(part) == FolderKind.Author)
            {
                return PersonName(Name(part));
            }
        }
        return null;
    }

    /// <summary>The folder a folder lies in, "" at the top</summary>
    public static string Parent(string folder) => folder.LastIndexOf('/') is var slash and > 0 ? folder[..slash] : "";

    /// <summary>The last part of a folder path</summary>
    public static string Name(string folder) => folder[(folder.LastIndexOf('/') + 1)..];

    /// <summary>A folder name as a person's name: "Arleston, Christophe" is "Christophe Arleston"</summary>
    public static string PersonName(string folderName)
    {
        var name = StripWolf.Formats.Catalogues.CreatorNames.Clean(folderName.Replace('_', ' '));
        var parts = name.Split(',', StringSplitOptions.TrimEntries);
        return parts is [{ Length: > 0 } last, { Length: > 0 } first] ? first + " " + last : name;
    }

    /// <summary>Why these marks cannot be stored, null when they can</summary>
    public static string? Problem(IReadOnlyCollection<string> folders)
    {
        if (folders.Count > MaxFolders)
        {
            return $"At most {MaxFolders} folders can be marked";
        }
        return folders.Any(folder => string.IsNullOrEmpty(folder) || folder.Length > MaxPathLength || folder.Split('/').Any(part => part is "" or "." or ".."))
            ? "A folder must be a path inside the library, like \"Author/Series\""
            : null;
    }

    private static IEnumerable<string> FromTop(string folder)
    {
        for (var slash = folder.IndexOf('/'); slash > 0; slash = folder.IndexOf('/', slash + 1))
        {
            yield return folder[..slash];
        }
        if (folder.Length > 0)
        {
            yield return folder;
        }
    }
}
