using StripWolf.Formats.Naming;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Logic;

/// <summary>Who made a comic, grouped by role, with links to everything of a person or publisher (docs/client.md, "Credits")</summary>
public static class Credits
{
    /// <summary>The names per role: story first, then art, then the rest; a role Komga does not know comes last</summary>
    public static IReadOnlyList<(string Role, IReadOnlyList<string> Names)> ByRole(IEnumerable<AuthorDto> authors) =>
        authors.GroupBy(a => a.Role, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => Order(g.Key))
            .Select(g => (g.Key, (IReadOnlyList<string>)g.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();

    /// <summary>The roles a person has in a book; the name is compared as the search does (without case and accents)</summary>
    public static IReadOnlyList<string> RolesOf(IEnumerable<AuthorDto> authors, string person)
    {
        var key = TextKey.Fold(person);
        return authors.Where(a => TextKey.Fold(a.Name) == key).Select(a => a.Role).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Order).ToList();
    }

    /// <summary>All books a person worked on, in any role</summary>
    public static string PersonHref(string name) => "books/search?person=" + Uri.EscapeDataString(name);

    /// <summary>All books of a publisher</summary>
    public static string PublisherHref(string publisher) => "books/search?publisher=" + Uri.EscapeDataString(publisher);

    /// <summary>
    /// The publisher that applies to a book, and whether it is the series': the rule of the server's search (the book's own, unless a
    /// person edited only the series')
    /// </summary>
    public static (string Publisher, bool FromSeries) PublisherOf(BookMetadataDto book, SeriesMetadataDto? series)
    {
        var own = book.Publisher.Length > 0 && (book.PublisherLock || series is not { PublisherLock: true, Publisher.Length: > 0 });
        return own || series is null ? (book.Publisher, false) : (series.Publisher, true);
    }

    private static int Order(string role)
    {
        for (var i = 0; i < BulkEditForm.Roles.Count; i++)
        {
            if (string.Equals(BulkEditForm.Roles[i], role, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return BulkEditForm.Roles.Count;
    }
}
