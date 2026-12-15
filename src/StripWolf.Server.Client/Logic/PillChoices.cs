namespace StripWolf.Server.Client.Logic;

/// <summary>
/// What a pill input (genres, tags, labels) offers while typing: the known values that are not picked yet and contain the typed text,
/// best matches first, and whether the typed text can be added as a new value. Values compare without case, as Komga stores them.
/// </summary>
public static class PillChoices
{
    /// <summary>At most this many known values are listed; typing narrows the list</summary>
    public const int MaxShown = 50;

    /// <summary>Known values to list for <paramref name="typed"/>: starts-with matches before contains matches, each alphabetical</summary>
    public static IReadOnlyList<string> Matches(IEnumerable<string> known, IReadOnlyCollection<string> picked, string typed)
    {
        var text = typed.Trim();
        var taken = new HashSet<string>(picked, StringComparer.OrdinalIgnoreCase);
        return known
            .Where(k => !string.IsNullOrWhiteSpace(k) && !taken.Contains(k) && k.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(k => k, StringComparer.CurrentCultureIgnoreCase)
            .Take(MaxShown)
            .ToList();
    }

    /// <summary>The typed text as a new value, or null when it is empty, already picked or already known (then it is picked from the list)</summary>
    public static string? NewValue(IEnumerable<string> known, IReadOnlyCollection<string> picked, string typed)
    {
        var text = typed.Trim();
        if (text.Length == 0 || picked.Contains(text, StringComparer.OrdinalIgnoreCase) || known.Contains(text, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }
        return text;
    }

    /// <summary>
    /// The value that <paramref name="typed"/> stands for when it is confirmed: the known value with the same letters (keeping its spelling),
    /// else the typed text; null when it is empty or already picked
    /// </summary>
    public static string? Resolve(IEnumerable<string> known, IReadOnlyCollection<string> picked, string typed)
    {
        var text = typed.Trim();
        if (text.Length == 0 || picked.Contains(text, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }
        return known.FirstOrDefault(k => string.Equals(k, text, StringComparison.OrdinalIgnoreCase)) ?? text;
    }

    /// <summary>"a, b" → the confirmed parts ["a", "b"] and what is left after the last comma (still being typed)</summary>
    public static (IReadOnlyList<string> Done, string Typing) SplitTyped(string typed)
    {
        var last = typed.LastIndexOf(',');
        if (last < 0)
        {
            return ([], typed);
        }
        var done = typed[..last].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return (done, typed[(last + 1)..].TrimStart());
    }
}
