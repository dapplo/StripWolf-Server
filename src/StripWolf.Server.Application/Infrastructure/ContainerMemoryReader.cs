using System.Globalization;

namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// Reads the memory of the server's control group (Linux cgroup v1 or v2): what Docker and Synology's Container Manager show for the
/// container. Inside a container the group's files are mounted at <c>/sys/fs/cgroup</c> itself; outside one (or with the host's
/// cgroup namespace) they are under the path <c>/proc/self/cgroup</c> names, which is tried first.
/// </summary>
public static class ContainerMemoryReader
{
    /// <summary>v1 reports "no limit" as a huge number (the largest page count times the page size)</summary>
    private const long NoLimit = 1L << 60;

    /// <summary>The control group's memory; null where there is none to read (not Linux, no memory controller, unreadable)</summary>
    public static ContainerMemory? Read() => OperatingSystem.IsLinux() ? Read("/proc/self/cgroup", "/sys/fs/cgroup") : null;

    /// <summary><see cref="Read()"/> with another <c>/proc/self/cgroup</c> file and cgroup mount point (tests)</summary>
    public static ContainerMemory? Read(string cgroupFile, string root)
    {
        try
        {
            if (!File.Exists(cgroupFile))
            {
                return null;
            }
            string? v1Path = null;
            string? v2Path = null;
            foreach (var line in File.ReadLines(cgroupFile))
            {
                // "hierarchy-id:controllers:path"; the path may contain ':'
                var parts = line.Split(':', 3);
                if (parts.Length != 3)
                {
                    continue;
                }
                if (parts[1].Split(',').Contains("memory"))
                {
                    v1Path = parts[2];
                }
                else if (parts[0] == "0" && parts[1].Length == 0)
                {
                    v2Path = parts[2];
                }
            }
            if (v1Path is not null)
            {
                return ReadV1(Candidates(Path.Join(root, "memory"), v1Path), "memory.usage_in_bytes");
            }
            return v2Path is null ? null : ReadV2(Candidates(root, v2Path), "memory.current");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>The group's own folder first, then the mount point itself (a container sees its group there)</summary>
    private static IEnumerable<string> Candidates(string mount, string groupPath)
    {
        var relative = groupPath.Trim('/');
        if (relative.Length > 0 && !relative.Split('/').Contains(".."))
        {
            yield return Path.Join(mount, relative);
        }
        yield return mount;
    }

    private static string? Folder(IEnumerable<string> candidates, string usageFile) =>
        candidates.FirstOrDefault(folder => File.Exists(Path.Join(folder, usageFile)));

    private static ContainerMemory? ReadV1(IEnumerable<string> candidates, string usageFile)
    {
        if (Folder(candidates, usageFile) is not { } folder)
        {
            return null;
        }
        var usage = ReadNumber(Path.Join(folder, usageFile)) ?? 0;
        var stat = ReadStat(Path.Join(folder, "memory.stat"));
        long? limit = ReadNumber(Path.Join(folder, "memory.limit_in_bytes"));
        if (stat.TryGetValue("hierarchical_memory_limit", out var hierarchical) && (limit is null || hierarchical < limit))
        {
            limit = hierarchical;
        }
        // the total_ values include child groups (a v1 container's processes can sit in one)
        return new ContainerMemory(
            CgroupVersion: 1,
            UsageBytes: usage,
            LimitBytes: limit is { } l && l < NoLimit ? l : null,
            ProcessBytes: Value(stat, "total_rss", "rss"),
            FileCacheBytes: Value(stat, "total_cache", "cache"),
            ActiveFileCacheBytes: Value(stat, "total_active_file", "active_file"),
            InactiveFileCacheBytes: Value(stat, "total_inactive_file", "inactive_file"));
    }

    private static ContainerMemory? ReadV2(IEnumerable<string> candidates, string usageFile)
    {
        if (Folder(candidates, usageFile) is not { } folder)
        {
            return null;
        }
        var usage = ReadNumber(Path.Join(folder, usageFile)) ?? 0;
        var stat = ReadStat(Path.Join(folder, "memory.stat"));
        var limit = ReadNumber(Path.Join(folder, "memory.max"));
        return new ContainerMemory(
            CgroupVersion: 2,
            UsageBytes: usage,
            LimitBytes: limit is { } l && l < NoLimit ? l : null,
            ProcessBytes: Value(stat, "anon", "anon"),
            FileCacheBytes: Value(stat, "file", "file"),
            ActiveFileCacheBytes: Value(stat, "active_file", "active_file"),
            InactiveFileCacheBytes: Value(stat, "inactive_file", "inactive_file"));
    }

    private static long Value(Dictionary<string, long> stat, string name, string fallback) =>
        stat.TryGetValue(name, out var value) || stat.TryGetValue(fallback, out value) ? value : 0;

    /// <summary>A file holding one number; null when missing or not a number ("max": no limit)</summary>
    private static long? ReadNumber(string file)
    {
        if (!File.Exists(file))
        {
            return null;
        }
        var text = File.ReadAllText(file).Trim();
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>"name value" lines</summary>
    private static Dictionary<string, long> ReadStat(string file)
    {
        var values = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!File.Exists(file))
        {
            return values;
        }
        foreach (var line in File.ReadLines(file))
        {
            var space = line.IndexOf(' ');
            if (space > 0 && long.TryParse(line.AsSpan(space + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                values[line[..space]] = value;
            }
        }
        return values;
    }
}
