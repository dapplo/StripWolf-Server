using System.Text;
using System.Text.Json;
using StripWolf.Server.Catalogues;
using StripWolf.Server.Domain.Lookup;

namespace StripWolf.Server.Tests.Core;

/// <summary>The UPC lookup's codes and the Metron parser (docs/isbn-lookup.md, "UPC lookup") on answers shaped like Metron's</summary>
public class MetronParserTests
{
    /// <summary>The book_gtin key of a US comic's barcode with its add-on (issue 1, cover 1, printing 1)</summary>
    public const string UpcKey = "0759606095582+00111";

    /// <summary>The same issue's second cover: Metron knows only the first</summary>
    public const string VariantKey = "0759606095582+00121";

    public const long IssueId = 113906;

    /// <summary>The issue list (<c>/api/issue/?upc=...</c>), one issue or none</summary>
    public static string ListAnswer(long? id = IssueId) => id is null
        ? """{"count": 0, "next": null, "previous": null, "results": []}"""
        : $$"""
        {"count": 1, "next": null, "previous": null, "results": [
          {"id": {{id}}, "series": {"name": "Moon Knight", "volume": 10, "year_began": 2021}, "number": "1",
           "issue": "Moon Knight (2021) #1", "cover_date": "2021-09-01", "store_date": "2021-07-07",
           "image": "https://static.metron.cloud/media/issue/2021/07/07/moon-knight-1.jpg", "cover_hash": "c3c3c3c3c3c3c3c3",
           "modified": "2024-01-02T10:00:00.000000-05:00"}]}
        """;

    /// <summary>
    /// A search (<c>/api/issue/?series_name=moon knight&amp;number=1</c>), shaped like Metron's issue list (IssueListSerializer): the
    /// issue, an issue of another series whose name holds the words, and another number (as a filter that went wrong would list)
    /// </summary>
    public static string SearchAnswer() => $$"""
        {"count": 3, "next": null, "previous": null, "results": [
          {"id": {{IssueId}}, "series": {"id": 2894, "name": "Moon Knight", "volume": 10, "year_began": 2021}, "number": "1",
           "issue": "Moon Knight (2021) #1", "cover_date": "2021-09-01", "store_date": "2021-07-07", "image": null, "cover_hash": "", "modified": "2024-01-02T10:00:00Z"},
          {"id": 120001, "series": {"id": 3001, "name": "Vengeance of the Moon Knight", "volume": 2, "year_began": 2024}, "number": "1",
           "issue": "Vengeance of the Moon Knight (2024) #1", "cover_date": "2024-05-01", "store_date": "2024-03-20", "image": null, "cover_hash": "", "modified": "2024-04-02T10:00:00Z"},
          {"id": 113907, "series": {"id": 2894, "name": "Moon Knight", "volume": 10, "year_began": 2021}, "number": "2",
           "issue": "Moon Knight (2021) #2", "cover_date": "2021-10-01", "store_date": "2021-08-04", "image": null, "cover_hash": "", "modified": "2024-01-02T10:00:00Z"}]}
        """;

    /// <summary>One issue (<c>/api/issue/{id}/</c>), shortened from a real answer</summary>
    public static string IssueAnswer() => $$"""
        {"id": {{IssueId}},
         "publisher": {"id": 1, "name": "Marvel"},
         "imprint": null,
         "series": {"id": 2894, "name": "Moon Knight", "sort_name": "Moon Knight", "volume": 10, "year_began": 2021,
                    "series_type": {"id": 1, "name": "Ongoing Series"}, "genres": [{"id": 10, "name": "Super-Hero"}], "language": "en"},
         "number": "1", "alt_number": "", "title": "", "name": ["The Midnight Mission", "Bonus Story"],
         "cover_date": "2021-09-01", "store_date": "2021-07-07", "foc_date": null,
         "price": "4.99", "price_currency": "USD", "rating": {"id": 3, "name": "Teen"}, "sku": "MAY210624", "isbn": "",
         "upc": "75960609558200111", "page": 32,
         "desc": "Marc Spector opens the Midnight Mission to help the people of New York.",
         "desc_is_solicitation": false,
         "arcs": [], "characters": [{"id": 1, "name": "Moon Knight", "modified": "2024-01-02T10:00:00Z"}], "teams": [], "universes": [],
         "credits": [
           {"id": 1, "creator": "Alessandro Cappuccio", "role": [{"id": 3, "name": "Artist"}]},
           {"id": 2, "creator": "Cory Petit", "role": [{"id": 8, "name": "Letterer"}]},
           {"id": 3, "creator": "Jed MacKay", "role": [{"id": 1, "name": "Writer"}]},
           {"id": 4, "creator": "Rachelle Rosenberg", "role": [{"id": 7, "name": "Colorist"}]},
           {"id": 5, "creator": "Steve McNiven", "role": [{"id": 9, "name": "Cover"}, {"id": 99, "name": "Variant Cover"}]},
           {"id": 6, "creator": "Tom Brevoort", "role": [{"id": 12, "name": "Editor"}]},
           {"id": 7, "creator": "Erick Arciniega", "role": [{"id": 30, "name": "Production"}]}],
         "reprints": [], "variants": [{"name": "McNiven Variant", "sku": "", "upc": "75960609558200121", "image": null}],
         "average_rating": null, "rating_count": 0, "cv_id": 862100, "gcd_id": 2289300,
         "resource_url": "https://metron.cloud/issue/moon-knight-2021-1/",
         "modified": "2024-01-02T10:00:00.000000-05:00"}
        """;

    private static Stream Utf8(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text.TrimStart()));

    [Theory]
    [InlineData(UpcKey, true)]
    [InlineData("4019238160139+01", false)] // a 2-digit add-on: a magazine's month, not an issue UPC
    [InlineData("9783958391017", false)]
    [InlineData("0759606095582", false)]
    [InlineData("0759606095582 00111", false)]
    [InlineData("9771234567890+00101", false)] // a periodical's ISSN with an add-on: no comic database knows it
    [InlineData("8712345678906+00123", false)] // a Dutch product code with an add-on
    [InlineData("1234567890128+00101", true)] // prefix 1 is North American too
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Issue_upc_keys_are_told_from_isbns(string? code, bool upc) => Assert.Equal(upc, IssueCodes.IsUpc(code));

    [Fact]
    public void A_upc_is_written_as_the_comic_databases_write_it()
    {
        Assert.Equal("75960609558200111", IssueCodes.Upc(UpcKey));
        Assert.Equal("759606095582001", IssueCodes.IssuePrefix(VariantKey));
        // prefix 1 is no UPC-A, so it keeps its 13 digits; a periodical's ISSN with an add-on is not looked up at all
        Assert.Equal("123456789012800101", IssueCodes.Upc("1234567890128+00101"));
        Assert.Null(IssueCodes.Upc("9771234567890+00101"));
        Assert.Null(IssueCodes.Upc("9783958391017"));
    }

    [Fact]
    public void A_list_gives_its_first_issue()
    {
        Assert.Equal(IssueId, MetronParser.ParseList(Utf8(ListAnswer())));
        Assert.Null(MetronParser.ParseList(Utf8(ListAnswer(null))));
        // an error page or another shape is unreadable, not "unknown"
        Assert.ThrowsAny<JsonException>(() => MetronParser.ParseList(Utf8("""{"detail": "Not found."}""")));
        Assert.ThrowsAny<JsonException>(() => MetronParser.ParseList(Utf8("<html>")));
    }

    [Fact]
    public void An_issue_becomes_a_book_record()
    {
        var record = MetronParser.ParseIssue(Utf8(IssueAnswer()));
        Assert.NotNull(record);
        Assert.Equal(LookupSources.Metron, record.Source);
        // no collection title: the story titles
        Assert.Equal("The Midnight Mission; Bonus Story", record.Title);
        Assert.Equal("Moon Knight", record.Series);
        Assert.Equal("1", record.Number);
        Assert.Equal("Marvel", record.Publisher);
        // the cover date, as ComicInfo's Year and Month
        Assert.Equal(new DateOnly(2021, 9, 1), record.ReleaseDate);
        Assert.Equal("Marc Spector opens the Midnight Mission to help the people of New York.", record.Summary);
        Assert.Equal("en", record.Language);
        Assert.Equal("https://metron.cloud/issue/moon-knight-2021-1/", record.Url);
        // writers first, then the art; production is left out
        Assert.Equal(["Jed MacKay/writer", "Alessandro Cappuccio/penciller", "Rachelle Rosenberg/colorist", "Cory Petit/letterer", "Steve McNiven/cover", "Tom Brevoort/editor"],
            record.Authors.Select(a => a.Name + "/" + a.Role));
    }

    [Fact]
    public void A_trade_keeps_its_collection_title_and_foreign_links_are_dropped()
    {
        var json = IssueAnswer().Replace("\"title\": \"\"", "\"title\": \"The Midnight Mission\"", StringComparison.Ordinal)
            .Replace("https://metron.cloud/issue/", "https://evil.example/issue/", StringComparison.Ordinal);
        var record = MetronParser.ParseIssue(Utf8(json));
        Assert.Equal("The Midnight Mission", record!.Title);
        Assert.Null(record.Url);
    }

    [Theory]
    [InlineData("Writer", "writer")]
    [InlineData("Script", "writer")]
    [InlineData("Penciller", "penciller")]
    [InlineData("Inker", "inker")]
    [InlineData("Color Separations", "colorist")]
    [InlineData("Editor In Chief", "editor")]
    [InlineData("Translator", "translator")]
    [InlineData("Designer", null)]
    public void Metron_roles_become_komga_roles(string metron, string? komga) => Assert.Equal(komga, MetronParser.Role(metron));
}
