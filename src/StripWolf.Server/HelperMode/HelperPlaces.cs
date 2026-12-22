using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Domain;

namespace StripWolf.Server.HelperMode;

/// <summary>What the console and the page of a helper both need to know about addresses and folders</summary>
internal static class HelperPlaces
{
    /// <summary>The server's folder was answered for, or is in one that was and is there</summary>
    public static bool IsKnown(string serverPath, IReadOnlyCollection<HelperFolderPair> folders) =>
        folders.Any(pair => pair.Server == serverPath) || (Inside(serverPath, folders) is { } inside && Directory.Exists(inside));

    /// <summary>Where the folder is when it lies in a known one</summary>
    public static string? Inside(string serverPath, IEnumerable<HelperFolderPair> folders) => new HelperFolderMap(folders).LocalPath(serverPath);

    /// <summary>A folder beside a known one: with /comics/English at \\nas\comics\English, /comics/Deutsch is \\nas\comics\Deutsch when that exists</summary>
    public static string? Beside(string serverPath, IEnumerable<HelperFolderPair> folders)
    {
        var name = serverPath[(serverPath.LastIndexOfAny(['/', '\\']) + 1)..];
        foreach (var pair in folders.Where(pair => pair.Local.Length > 0))
        {
            var cut = pair.Server.LastIndexOfAny(['/', '\\']);
            if (cut < 0 || serverPath.Length != cut + 1 + name.Length || !serverPath.StartsWith(pair.Server[..(cut + 1)], StringComparison.Ordinal)
                || !string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(pair.Local)), pair.Server[(cut + 1)..], StringComparison.OrdinalIgnoreCase)
                || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(pair.Local)) is not { } parent)
            {
                continue;
            }
            if (Path.Combine(parent, name) is var local && Directory.Exists(local))
            {
                return local;
            }
        }
        return null;
    }

    /// <summary>The address as the server is asked at; without http:// it is added. Null when it is none.</summary>
    public static string? Normalize(string address) =>
        PairingAddress.TryNormalize(address.Contains("://", StringComparison.Ordinal) ? address : "http://" + address, out var normalized, out _) ? normalized : null;
}
