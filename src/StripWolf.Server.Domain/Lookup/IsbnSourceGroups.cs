namespace StripWolf.Server.Domain.Lookup;

/// <summary>
/// Which catalogues are asked about an ISBN, by its registration group (the prefix that names the country or language area,
/// docs/isbn-lookup.md): a national library knows its own country's books best. The longest matching prefix wins; an ISBN of a
/// group without a list gets the fallback list (<see cref="LookupSources.Default"/> unless configured).
/// </summary>
public sealed class IsbnSourceGroups
{
    /// <summary>The built-in lists, by ISBN-13 prefix (digits only)</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Defaults { get; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
    {
        // German-speaking countries (Germany, Austria, Switzerland): every German publisher delivers to the DNB
        ["9783"] = [LookupSources.Dnb, LookupSources.OpenLibrary, LookupSources.GoogleBooks],
        // French-speaking countries (France, Belgium, Switzerland, Canada) and France's second range
        ["9782"] = [LookupSources.Bnf, LookupSources.OpenLibrary, LookupSources.GoogleBooks],
        ["97910"] = [LookupSources.Bnf, LookupSources.OpenLibrary, LookupSources.GoogleBooks],
        // Dutch-speaking (the Netherlands and Flanders)
        ["97890"] = [LookupSources.Kb, LookupSources.OpenLibrary, LookupSources.GoogleBooks],
        ["97894"] = [LookupSources.Kb, LookupSources.OpenLibrary, LookupSources.GoogleBooks],
        // English-speaking countries and the US' second range
        ["9780"] = [LookupSources.Loc, LookupSources.OpenLibrary, LookupSources.GoogleBooks],
        ["9781"] = [LookupSources.Loc, LookupSources.OpenLibrary, LookupSources.GoogleBooks],
        ["9798"] = [LookupSources.Loc, LookupSources.OpenLibrary, LookupSources.GoogleBooks],
    };

    private readonly Dictionary<string, IReadOnlyList<string>> _groups;
    private readonly IReadOnlyList<string> _fallback;

    /// <param name="fallback">The list for other groups</param>
    /// <param name="overrides">Configured lists by prefix ("978-3" or "9783"), each replacing the built-in list of that prefix</param>
    public IsbnSourceGroups(IReadOnlyList<string> fallback, IReadOnlyDictionary<string, IReadOnlyList<string>>? overrides = null)
    {
        _fallback = fallback;
        _groups = new Dictionary<string, IReadOnlyList<string>>(Defaults, StringComparer.Ordinal);
        foreach (var (prefix, sources) in overrides ?? new Dictionary<string, IReadOnlyList<string>>())
        {
            if (NormalizePrefix(prefix) is { } key)
            {
                _groups[key] = sources;
            }
        }
    }

    /// <summary>The prefix as digits ("978-3" → "9783"), or null when it is not one (empty, other characters, longer than an ISBN)</summary>
    public static string? NormalizePrefix(string? prefix)
    {
        var digits = prefix?.Replace("-", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);
        return string.IsNullOrEmpty(digits) || digits.Length > 13 || !digits.All(char.IsAsciiDigit) ? null : digits;
    }

    /// <summary>The catalogues to ask about <paramref name="isbn"/> (ISBN-13 digits), in order</summary>
    public IReadOnlyList<string> For(string isbn)
    {
        for (var length = Math.Min(isbn.Length, 13); length > 0; length--)
        {
            if (_groups.TryGetValue(isbn[..length], out var sources))
            {
                return sources;
            }
        }
        return _fallback;
    }

    /// <summary>The prefixes whose lists hold <paramref name="source"/> ("978-3", "979-10"), and "*" when the fallback list holds it</summary>
    public IReadOnlyList<string> PrefixesOf(string source)
    {
        var prefixes = _groups.Where(g => g.Value.Contains(source)).Select(g => g.Key).Order(StringComparer.Ordinal)
            .Select(p => p.Length > 3 ? p[..3] + "-" + p[3..] : p).ToList();
        if (_fallback.Contains(source))
        {
            prefixes.Add("*");
        }
        return prefixes;
    }

    /// <summary>Every catalogue that any group or the fallback asks</summary>
    public IReadOnlyList<string> InUse => [.. _groups.Values.SelectMany(s => s).Concat(_fallback).Distinct()];
}
