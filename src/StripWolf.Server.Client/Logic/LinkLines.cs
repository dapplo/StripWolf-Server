using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// A metadata editor's web links as the text of its <see cref="EditField"/>: one "name | address" line per link. The last " | "
/// separates them, so a name may hold a bar; an address never holds a space.
/// </summary>
public static class LinkLines
{
    private const string Separator = " | ";

    /// <summary>The services offered as a link's name, as the catalogue lookups name their links</summary>
    public static IReadOnlyList<string> Services { get; } =
        [.. LookupSources.All.Append(LookupSources.Gcd).Select(LookupSources.Name).Order(StringComparer.OrdinalIgnoreCase)];

    public static string Join(IEnumerable<(string Name, string Url)> links) => EditField.JoinLines(links.Select(l => l.Name + Separator + l.Url));

    public static IReadOnlyList<(string Name, string Url)> Split(string text) =>
        EditField.SplitLines(text).Select(line =>
        {
            var bar = line.LastIndexOf(Separator, StringComparison.Ordinal);
            return bar < 0 ? ("", line) : (line[..bar].Trim(), line[(bar + Separator.Length)..].Trim());
        }).ToList();

    /// <summary>The name of a link nobody named: the catalogue its address belongs to, else the site; empty for no web address</summary>
    public static string NameOf(string url)
    {
        if (!SafeLinks.TryGet(url, out var safe))
        {
            return "";
        }
        var host = new Uri(safe).Host;
        host = host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
        var source = host switch
        {
            "d-nb.info" or "portal.dnb.de" => LookupSources.Dnb,
            "catalogue.bnf.fr" => LookupSources.Bnf,
            "data.bibliotheken.nl" => LookupSources.Kb,
            "lccn.loc.gov" => LookupSources.Loc,
            "openlibrary.org" => LookupSources.OpenLibrary,
            "metron.cloud" => LookupSources.Metron,
            "comics.org" => LookupSources.Gcd,
            _ when host.StartsWith("books.google.", StringComparison.Ordinal) => LookupSources.GoogleBooks,
            _ => null,
        };
        return source is null ? host : LookupSources.Name(source);
    }
}
