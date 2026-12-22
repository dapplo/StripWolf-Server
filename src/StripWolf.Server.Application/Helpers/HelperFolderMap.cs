namespace StripWolf.Server.Application.Helpers;

/// <summary>A folder of the server and where the same folder is on the helper's computer</summary>
public sealed record HelperFolderPair(string Server, string Local);

/// <summary>
/// Finds the server's files on the helper's computer: the folder of the server (<c>/comics</c>) stands for the mounted one
/// (<c>\\nas\comics</c>). A file counts as the same only with the same size and time; anything else is read through the server.
/// </summary>
public sealed class HelperFolderMap
{
    /// <summary>File systems and network shares keep times at different precision (FAT: two seconds)</summary>
    private static readonly TimeSpan SameTime = TimeSpan.FromSeconds(2);

    private readonly (string Server, string Local)[] _folders;

    public HelperFolderMap(IEnumerable<HelperFolderPair> folders) =>
        // the longest first: a folder inside another one may be mounted somewhere else
        _folders = [.. folders.Where(pair => pair.Server.Length > 0 && pair.Local.Length > 0)
            .Select(pair => (Trim(pair.Server), Path.GetFullPath(pair.Local))).OrderByDescending(pair => pair.Item1.Length)];

    /// <summary>The file on this computer, null when it is not there, or not the same</summary>
    public FileInfo? Find(HelperFile file)
    {
        if (LocalPath(file.Path) is not { } path)
        {
            return null;
        }
        try
        {
            var local = new FileInfo(path);
            return local.Exists && local.Length == file.Size && (local.LastWriteTimeUtc - file.Modified.ToUniversalTime()).Duration() <= SameTime ? local : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>The name of a file of the server, whatever system the server runs on</summary>
    public static string FileName(string serverPath) => serverPath[(serverPath.LastIndexOfAny(['/', '\\']) + 1)..];

    /// <summary>Where the server's file would be here, null when it is in no known folder</summary>
    public string? LocalPath(string serverPath)
    {
        foreach (var (server, local) in _folders)
        {
            // a server on Windows does not tell upper from lower case
            var windows = !server.StartsWith('/');
            if (serverPath.Length <= server.Length || !serverPath.StartsWith(server, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                || !(IsSeparator(serverPath[server.Length], windows) || server.EndsWith('/')))
            {
                continue;
            }
            var names = serverPath[server.Length..].Split(windows ? ['/', '\\'] : ['/'], StringSplitOptions.RemoveEmptyEntries);
            // the server decides what is read on this computer: only names below the folder, and only ones that are one name here too
            if (names.Length == 0 || names.Any(name => name is "." or ".." || name.Contains('\0') || name.Contains(Path.DirectorySeparatorChar) || name.Contains(Path.AltDirectorySeparatorChar)
                || (OperatingSystem.IsWindows() && name.Contains(':'))))
            {
                return null;
            }
            return Path.Combine([local, .. names]);
        }
        return null;
    }

    private static bool IsSeparator(char character, bool windows) => character == '/' || (windows && character == '\\');

    /// <summary>Without the separator at the end, but <c>/</c> stays <c>/</c></summary>
    private static string Trim(string folder) => folder.Length > 1 ? folder.TrimEnd('/', '\\') is { Length: > 0 } trimmed ? trimmed : "/" : folder;
}
