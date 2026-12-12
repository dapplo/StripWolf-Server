using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Formats;
using StripWolf.Server.Domain.Naming;
using StripWolf.Server.Domain.Artwork;
using StripWolf.Server.Application.IO;
using StripWolf.Server.Files.Library;

namespace StripWolf.Server.Scanning;

/// <summary>
/// Which file system events the <see cref="LibraryWatcher"/> keeps: the scanner's own rules (no hidden names, no excluded folders)
/// plus the temporary files copy tools, browsers and office programs write before the real name exists.
/// </summary>
public static class WatchFilter
{
    /// <summary>Endings of temporary files (compared ignoring case)</summary>
    private static readonly string[] TemporarySuffixes =
    [
        ".part", ".partial", ".crdownload", ".download", ".tmp", ".temp", ".!qb", ".!ut", ".filepart", ".swp", ".bak", "~",
    ];

    /// <summary>Names that are never books or artwork (compared ignoring case)</summary>
    private static readonly HashSet<string> IgnoredNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Thumbs.db", "desktop.ini", "Icon\r", "SYNOINDEX_MEDIA_INFO",
    };

    /// <summary>
    /// True when a change at <paramref name="path"/> can be ignored: outside <paramref name="root"/> or the root itself (that is
    /// decided elsewhere), any hidden (dot) name or excluded folder name on the way, or a temporary file name.
    /// </summary>
    /// <param name="root">The watched root (canonical)</param>
    /// <param name="path">The changed path as the watcher reports it</param>
    /// <param name="excludedDirectoryNames">The walker's excluded folder names (built-in and the library's), a set ignoring case</param>
    public static bool IsIgnored(string root, string path, HashSet<string> excludedDirectoryNames)
    {
        if (!PathSafety.IsUnder(path, root) || path.Length <= Path.TrimEndingDirectorySeparator(root).Length + 1)
        {
            return true;
        }
        var relative = path.AsSpan(Path.TrimEndingDirectorySeparator(root).Length + 1);
        var name = relative;
        while (relative.Length > 0)
        {
            var separator = relative.IndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var part = separator < 0 ? relative : relative[..separator];
            if (part.Length > 0)
            {
                if (part[0] == '.' || excludedDirectoryNames.GetAlternateLookup<ReadOnlySpan<char>>().Contains(part))
                {
                    return true;
                }
                name = part;
            }
            relative = separator < 0 ? [] : relative[(separator + 1)..];
        }
        if (name.StartsWith("~$") || IgnoredNames.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name))
        {
            return true;
        }
        foreach (var suffix in TemporarySuffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// True when a change at a path that passed <see cref="IsIgnored"/> matters to the scanner: a book or artwork name, a folder, or a
    /// path that is gone (a deleted or renamed folder has no extension to go by). An existing file of another kind
    /// (<c>notes.txt</c>, <c>ComicInfo.xml</c> next to the books) does not.
    /// </summary>
    public static bool IsRelevant(string path)
    {
        var name = Path.GetFileName(path);
        if (BookFormats.IsBookFile(name) || LocalArtworkFiles.IsCandidate(name))
        {
            return true;
        }
        return !File.Exists(path) || Directory.Exists(path);
    }
}
