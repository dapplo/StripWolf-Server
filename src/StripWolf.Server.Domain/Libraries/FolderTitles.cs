using System.Text.RegularExpressions;
using StripWolf.Formats.Naming;

namespace StripWolf.Server.Domain;

/// <summary>
/// The title of a series from its folder (<see cref="SeriesNameChooser"/>). A folder name that says nothing on its own ("Annuals",
/// "001-050", "v2 (1960-1989)") gets the names of the folders above it in front, up to one that does: "Green Lantern v2 (1960-1989):
/// Annuals". An author's name is never put in front.
/// </summary>
public static partial class FolderTitles
{
    /// <param name="authorFolder">The author folder the series lies in (<see cref="FolderRules.AuthorFolder"/>), null without one</param>
    /// <param name="folder">The series' folder, relative to the library folder, '/' separated</param>
    /// <param name="bookSeries">The series names its books' file names spell</param>
    public static string Of(string? authorFolder, string folder, IEnumerable<string?> bookSeries, NamingRules rules)
    {
        var title = SeriesNameChooser.Choose(FolderRules.Name(folder), bookSeries, rules);
        return IsUnclear(title) && Above(authorFolder, folder, rules) is { } above ? above + ": " + title : title;
    }

    private static string? Above(string? authorFolder, string folder, NamingRules rules)
    {
        var parent = FolderRules.Parent(folder);
        if (parent.Length == 0 || parent == authorFolder)
        {
            return null;
        }
        var name = FolderRules.Name(parent);
        var title = SeriesNameChooser.Choose(name, [], rules);
        // the capital a title starts with is out of place in its middle: "Green Lantern v2"
        return IsUnclear(title) && Above(authorFolder, parent, rules) is { } above ? above + " " + (char.IsLower(name[0]) ? char.ToLowerInvariant(title[0]) + title[1..] : title) : title;
    }

    /// <summary>The title has nothing but numbers and words any series could have ("Special", "Volume 2", "1977")</summary>
    public static bool IsUnclear(string title) => Unclear().IsMatch(title);

    [GeneratedRegex(@"^(?:[\W_]*(?:v?\d+[a-z]?|v|vol|vols|volumes?|nr|no|issues?|parts?|books?|bonus|extras?|covers?|specials?|annuals?|cross-?overs?|tie-?ins?|mini-?series|minis|one-?shots?|misc|miscellaneous|various|collections?|b(?:an)?d|bände|hefte?|teil|sonderb(?:and|ände)|sonderhefte?|jahrbuch|jahrbücher|diverse|tomes?|hors[ -]s[ée]ries?|int[ée]grales?|deel|delen|albums?|bundels?|jaargang))+[\W_]*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Unclear();
}
