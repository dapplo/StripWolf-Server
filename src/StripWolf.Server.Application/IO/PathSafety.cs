namespace StripWolf.Server.Application.IO;

/// <summary>Canonical paths (all symbolic links resolved, like POSIX <c>realpath</c>) and containment checks.</summary>
public static class PathSafety
{
    /// <summary>Like the kernel's limit: more links in one resolution is treated as a loop.</summary>
    private const int MaxLinkHops = 40;

    private static readonly char[] Separators = Path.DirectorySeparatorChar == Path.AltDirectorySeparatorChar
        ? [Path.DirectorySeparatorChar]
        : [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    private static StringComparison PathComparison => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>
    /// Resolves every symbolic link in every component of the path and removes <c>.</c> and <c>..</c> (a <c>..</c> after a link
    /// goes to the link target's parent, as the kernel does). Components that do not exist are kept as they are.
    /// </summary>
    /// <exception cref="IOException">Too many levels of symbolic links (a loop).</exception>
    public static string GetCanonicalPath(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var absolute = Path.IsPathRooted(path) ? path : Path.Join(Environment.CurrentDirectory, path);
        var current = Path.GetPathRoot(absolute)!;

        // The components still to resolve, as a stack (next component on top)
        var pending = new List<string>();
        PushComponents(pending, absolute[current.Length..]);
        var hops = 0;
        while (pending.Count > 0)
        {
            var component = pending[^1];
            pending.RemoveAt(pending.Count - 1);
            if (component is "" or ".")
            {
                continue;
            }

            if (component == "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var candidate = Path.Join(current, component);
            var target = new FileInfo(candidate).LinkTarget;
            if (target is null)
            {
                current = candidate;
                continue;
            }

            if (++hops > MaxLinkHops)
            {
                throw new IOException($"Too many levels of symbolic links: {path}");
            }

            if (Path.IsPathRooted(target))
            {
                current = Path.GetPathRoot(target)!;
                PushComponents(pending, target[current.Length..]);
            }
            else
            {
                PushComponents(pending, target);
            }
        }

        return current;
    }

    /// <summary>True when <paramref name="canonicalPath"/> is <paramref name="canonicalRoot"/> or inside it (both must be canonical).</summary>
    public static bool IsUnder(string canonicalPath, string canonicalRoot)
    {
        var root = canonicalRoot.TrimEnd(Separators);
        if (root.Length == 0)
        {
            // The file-system root contains everything absolute
            return Path.IsPathRooted(canonicalPath);
        }

        if (!canonicalPath.StartsWith(root, PathComparison))
        {
            return false;
        }

        return canonicalPath.Length == root.Length || Array.IndexOf(Separators, canonicalPath[root.Length]) >= 0;
    }

    private static void PushComponents(List<string> pending, string relative)
    {
        var components = relative.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        for (var i = components.Length - 1; i >= 0; i--)
        {
            pending.Add(components[i]);
        }
    }
}
