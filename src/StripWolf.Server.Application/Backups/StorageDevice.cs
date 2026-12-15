namespace StripWolf.Server.Application.Backups;

/// <summary>
/// Tells whether two folders are stored on the same file system (a backup there does not survive that disk). On Linux it reads the
/// device number of the mount that holds each folder from <c>/proc/self/mountinfo</c>, so two Docker bind mounts of the same NAS
/// volume count as the same; elsewhere it compares the drives.
/// </summary>
public static class StorageDevice
{
    /// <summary>true when both folders are on the same device, false when not, null when it cannot be told</summary>
    public static bool? Same(string first, string second)
    {
        try
        {
            var a = Of(first);
            var b = Of(second);
            return a is null || b is null ? null : string.Equals(a, b, StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string? Of(string folder)
    {
        var path = Path.GetFullPath(folder);
        if (!OperatingSystem.IsLinux())
        {
            return Path.GetPathRoot(path)?.ToUpperInvariant();
        }
        const string mountInfo = "/proc/self/mountinfo";
        if (!File.Exists(mountInfo))
        {
            return null;
        }
        string? device = null;
        var longest = -1;
        foreach (var line in File.ReadLines(mountInfo))
        {
            // "36 35 98:0 /mnt1 /mnt/parent rw,noatime master:1 - ext3 /dev/root rw": field 3 is major:minor, field 5 the mount point
            var fields = line.Split(' ');
            if (fields.Length < 5)
            {
                continue;
            }
            var mountPoint = Unescape(fields[4]);
            var inside = mountPoint == "/" || path == mountPoint || path.StartsWith(mountPoint + "/", StringComparison.Ordinal);
            if (inside && mountPoint.Length > longest)
            {
                longest = mountPoint.Length;
                device = fields[2];
            }
        }
        return device;
    }

    /// <summary>mountinfo writes spaces, tabs, newlines and backslashes as octal escapes</summary>
    private static string Unescape(string value) =>
        value.Replace("\\040", " ", StringComparison.Ordinal).Replace("\\011", "\t", StringComparison.Ordinal)
            .Replace("\\012", "\n", StringComparison.Ordinal).Replace("\\134", "\\", StringComparison.Ordinal);
}
