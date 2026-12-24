using StripWolf.Server.Domain.Lookup;
using System.Text;
using System.Text.Json;
using StripWolf.Catalogues;
using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.Tests.Core;

/// <summary>"Find in catalogue" (docs/isbn-lookup.md): Metron's series and issue lists, lining books up by number, ranking volumes</summary>
public class IssueLineUpTests
{
    /// <summary>A page of <c>/api/series/?name=batman</c> as Metron answers it (shortened)</summary>
    public static string SeriesListAnswer(string? next = null) => $$"""
        {"count": 5, "next": {{(next is null ? "null" : "\"" + next + "\"")}}, "previous": null, "results": [
          {"id": 2547, "series": "All Star Batman (2016)", "year_began": 2016, "year_end": 2017, "volume": 1, "issue_count": 14,
           "publisher": {"id": 2, "name": "DC Comics"}, "series_type": {"id": 1, "name": "Single Issue"}, "modified": "2024-01-01T00:00:00Z"},
          {"id": 2481, "series": "Batman (1940)", "year_began": 1940, "year_end": 2011, "volume": 1, "issue_count": 715,
           "publisher": {"id": 2, "name": "DC Comics"}, "series_type": {"id": 1, "name": "Single Issue"}, "modified": "2024-01-01T00:00:00Z"},
          {"id": 763, "series": "Batman (2011)", "year_began": 2011, "year_end": 2016, "volume": 2, "issue_count": 57,
           "publisher": {"id": 2, "name": "DC Comics"}, "series_type": {"id": 1, "name": "Single Issue"}, "modified": "2024-01-01T00:00:00Z"},
          {"id": 9813, "series": "Batman TPB (2017)", "year_began": 2017, "year_end": null, "volume": 1, "issue_count": 13,
           "publisher": {"id": 2, "name": "DC Comics"}, "series_type": {"id": 10, "name": "Trade Paperback"}, "modified": "2024-01-01T00:00:00Z"},
          {"id": 93, "series": "Batman (2016)", "year_began": 2016, "year_end": null, "volume": 3, "issue_count": 163,
           "publisher": {"id": 2, "name": "DC Comics"}, "series_type": {"id": 1, "name": "Single Issue"}, "modified": "2024-01-01T00:00:00Z"},
          {"id": 11916, "series": "Batman '66 (2013) Digital", "year_began": 2013, "year_end": null, "volume": 1, "issue_count": 73,
           "publisher": {"id": 2, "name": "DC Comics"}, "series_type": {"id": 11, "name": "Digital Chapter"}, "modified": "2024-01-01T00:00:00Z"},
          {"id": "bad"}]}
        """;

    /// <summary>A page of <c>/api/issue/?series_id=2894</c> (Moon Knight 2021), issues 1, 2 and 3</summary>
    public static string IssueListAnswer(string? next = null, int first = 1, int count = 3) =>
        "{\"count\": 3, \"next\": " + (next is null ? "null" : "\"" + next + "\"") + ", \"previous\": null, \"results\": ["
        + string.Join(",", Enumerable.Range(first, count).Select(n =>
            $$"""{"id": {{113905 + n}}, "series": {"id": 2894, "name": "Moon Knight", "volume": 10, "year_began": 2021}, "number": "{{n}}", "issue": "Moon Knight (2021) #{{n}}", "cover_date": "2021-{{(8 + n):00}}-01", "store_date": null, "image": "https://static.metron.cloud/media/issue/2021/{{n}}.jpg", "cover_hash": "f485fae992160d72", "modified": "2024-01-01T00:00:00Z"}"""))
        + "]}";

    private static Stream Utf8(string text) => new MemoryStream(Encoding.UTF8.GetBytes(text.TrimStart()));

    [Fact]
    public void Metron_series_list_gives_volumes_without_their_year_in_the_name()
    {
        var page = MetronParser.ParseSeriesList(Utf8(SeriesListAnswer("https://metron.cloud/api/series/?name=batman&page=2")));
        Assert.True(page.HasNext);
        Assert.Equal(6, page.Items.Count);
        var batman = page.Items.Single(v => v.Id == "93");
        Assert.Equal(new CatalogueVolume(LookupSources.Metron, "93", "Batman", 2016, null, 163, "DC Comics", "Single Issue"), batman);
        Assert.Equal("Batman '66 Digital", page.Items.Single(v => v.Id == "11916").Name);
        Assert.False(MetronParser.ParseSeriesList(Utf8(SeriesListAnswer())).HasNext);
        Assert.Throws<JsonException>(() => MetronParser.ParseSeriesList(Utf8("""{"detail": "Not found."}""")));
    }

    [Fact]
    public void Metron_issue_list_gives_numbers_dates_and_covers_on_its_own_image_host_only()
    {
        var page = MetronParser.ParseIssueList(Utf8(IssueListAnswer()));
        Assert.False(page.HasNext);
        Assert.Equal(["1", "2", "3"], page.Items.Select(i => i.Number));
        Assert.Equal(new CatalogueIssue("113906", "1", new DateOnly(2021, 9, 1), "https://static.metron.cloud/media/issue/2021/1.jpg"), page.Items[0]);
        var other = MetronParser.ParseIssueList(Utf8("""
            {"count": 1, "next": null, "results": [{"id": 5, "number": "1", "cover_date": null, "store_date": "2020-02-05", "image": "https://evil.example/x.jpg"}]}
            """));
        Assert.Null(other.Items[0].ImageUrl);
        Assert.Equal(new DateOnly(2020, 2, 5), other.Items[0].CoverDate);
    }

    [Theory]
    [InlineData("https://static.metron.cloud/media/issue/a.jpg", true)]
    [InlineData("http://static.metron.cloud/media/issue/a.jpg", false)]
    [InlineData("https://static.metron.cloud:8443/a.jpg", false)]
    [InlineData("https://user@static.metron.cloud/a.jpg", false)]
    [InlineData("https://static.metron.cloud.evil.example/a.jpg", false)]
    [InlineData("https://metron.cloud/api/issue/1/", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_metron_cover_images_are_fetched(string? url, bool allowed) => Assert.Equal(allowed, MetronParser.IsImageUrl(url));

    [Theory]
    [InlineData("007", "7")]
    [InlineData("1", "1")]
    [InlineData(" 1.0 ", "1")]
    [InlineData("0", "0")]
    [InlineData("000", "0")]
    [InlineData("½", "0.5")]
    [InlineData("1/2", "0.5")]
    [InlineData("1a", "1a")]
    [InlineData("1.MU", "1.mu")]
    [InlineData("12.5", "12.5")]
    [InlineData("9 [Jubiläumsausgabe]", "9")]
    [InlineData("[4]", "[4]")]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Numbers_are_compared_without_leading_zeros(string? number, string? key) => Assert.Equal(key, IssueLineUp.NumberKey(number));

    /// <summary>As comics.org lists "Die Schiffbrüchigen von Ythaq": #9 also as a limited anniversary edition</summary>
    [Fact]
    public void A_special_edition_is_the_issue_of_its_number()
    {
        CatalogueIssue[] issues = [new("1", "8", null, null), new("2", "9 [Jubiläumsausgabe]", null, null), new("3", "9", null, null), new("4", "10 [Vorzugsausgabe]", null, null)];

        // the regular #9 is here: its special edition is not missing
        IssueLineUpBook[] books = [new("a", "8"), new("b", "9")];
        Assert.Equal(["10 [Vorzugsausgabe]"], IssueLineUp.Missing(books, issues).Select(i => i.Number));
        Assert.Equal(["1", "3"], IssueLineUp.Place(books, issues).Select(place => place.Issue!.Id));
        // both are missing: one entry, the regular one
        Assert.Equal(["9", "10 [Vorzugsausgabe]"], IssueLineUp.Missing([books[0]], issues).Select(i => i.Number));
        // only the special edition is listed: a book with its number is that issue
        Assert.Empty(IssueLineUp.Missing([.. books, new("c", "10")], issues));
        Assert.True(IssueLineUp.Covers(issues, [8, 9, 10]));
    }

    [Fact]
    public void Books_get_the_issue_of_their_number()
    {
        var issues = new[]
        {
            new CatalogueIssue("10", "1", null, null), new CatalogueIssue("11", "2", null, null), new CatalogueIssue("12", "3", null, null),
            new CatalogueIssue("13", "4", null, null), new CatalogueIssue("99", "1", null, null),
        };
        var books = new[]
        {
            new IssueLineUpBook("a", "001"), new IssueLineUpBook("b", "2"), new IssueLineUpBook("c", "2"), new IssueLineUpBook("d", ""),
            new IssueLineUpBook("e", "50"),
        };
        var places = IssueLineUp.Place(books, issues);
        Assert.Equal(("10", (string?)null), (places[0].Issue!.Id, places[0].Reason));
        Assert.Equal(("11", IssueLineUp.SameNumber), (places[1].Issue!.Id, places[1].Reason));
        Assert.Equal(("11", IssueLineUp.SameNumber), (places[2].Issue!.Id, places[2].Reason));
        Assert.Equal((null, IssueLineUp.NoNumber), (places[3].Issue, places[3].Reason));
        Assert.Equal((null, IssueLineUp.NoIssue), (places[4].Issue, places[4].Reason));
        Assert.Equal(["3", "4"], IssueLineUp.Missing(books, issues).Select(i => i.Number));
    }

    [Theory]
    [InlineData("Batman (2016)", "Batman", 2016)]
    [InlineData("Batman", "Batman", null)]
    [InlineData("Saga (2012-)", "Saga", 2012)]
    [InlineData("Moon Knight (2021) [Digital]", "Moon Knight", 2021)]
    [InlineData("Lucifer (Vertigo)", "Lucifer", null)]
    [InlineData("(2016)", "(2016)", 2016)]
    public void A_year_in_brackets_is_taken_from_the_series_title(string title, string name, int? year) =>
        Assert.Equal((name, year), IssueLineUp.SplitYear(title));

    private static readonly IReadOnlyList<CatalogueVolume> Batmans = MetronParser.ParseSeriesList(Utf8(SeriesListAnswer())).Items;

    [Fact]
    public void The_year_of_the_series_title_suggests_its_volume()
    {
        var (volumes, suggested) = IssueLineUp.Rank(Batmans, "Batman", 2016, [new IssueLineUpBook("a", "1")]);
        Assert.Equal("93", suggested?.Id);
        Assert.Equal("93", volumes[0].Id);
        // the volumes named exactly like the series come before those that only have its words
        Assert.Equal(["93", "2481", "763"], volumes.Take(3).Select(v => v.Id));
    }

    [Fact]
    public void Without_a_year_the_issue_numbers_suggest_a_volume_only_when_one_fits()
    {
        // number 100: only the 1940 and 2016 volumes have that many issues
        Assert.Null(IssueLineUp.Rank(Batmans, "Batman", null, [new IssueLineUpBook("a", "100")]).Suggested);
        // number 200: only the 1940 volume
        Assert.Equal("2481", IssueLineUp.Rank(Batmans, "Batman", null, [new IssueLineUpBook("a", "200")]).Suggested?.Id);
        // one volume of that name: it is the one
        Assert.Equal("2547", IssueLineUp.Rank(Batmans, "All-Star Batman", null, []).Suggested?.Id);
        Assert.Equal("2547", IssueLineUp.Rank(Batmans, "All Star Batman", null, []).Suggested?.Id);
        // a year no volume began in: none
        Assert.Null(IssueLineUp.Rank(Batmans, "Batman", 1999, []).Suggested);
    }

    [Theory]
    [InlineData("The Amazing Spider-Man", "Amazing Spider-Man")]
    [InlineData("Saga", "SAGA")]
    [InlineData("Astérix", "Asterix")]
    [InlineData("De Rode Ridder", "Rode Ridder, De")]
    [InlineData("Les Légendaires", "Legendaires")]
    public void Names_are_compared_without_case_accents_punctuation_and_articles(string a, string b) =>
        Assert.Equal(IssueLineUp.NameKey(a), IssueLineUp.NameKey(b));

    private static CatalogueVolume Album(string id, string name, int began, int issues, string publisher = "Le Lombard", string language = "nl") =>
        new(LookupSources.Gcd, id, name, began, null, issues, publisher, "album") { Language = language };

    [Fact]
    public void A_volume_is_sure_only_when_nothing_else_could_be_meant()
    {
        int[] numbers = [1, 2, 40];
        var soft = Album("44029", "Thorgal", 1980, 44);
        var hard = Album("62111", "Thorgal", 1985, 44);
        // two editions of one publisher number alike: the older; other names do not count
        Assert.Equal("44029", IssueLineUp.Sure([hard, soft, Album("3", "Thorgal Saga", 2023, 50)], "Thorgal", null, numbers)?.Id);
        Assert.Equal("62111", IssueLineUp.Sure([hard, soft], "Thorgal", 1985, numbers)?.Id);
        Assert.Null(IssueLineUp.Sure([hard, soft], "Thorgal", 1999, numbers));
        // another publisher or language: a person decides, unless it is too short for the numbers
        Assert.Null(IssueLineUp.Sure([soft, Album("4", "Thorgal", 1990, 44, "Other")], "Thorgal", null, numbers));
        Assert.Null(IssueLineUp.Sure([soft, Album("4", "Thorgal", 1990, 44, language: "fr")], "Thorgal", null, numbers));
        Assert.Equal("44029", IssueLineUp.Sure([soft, Album("4", "Thorgal", 1990, 12, "Other")], "Thorgal", null, numbers)?.Id);
        // too few issues: only when it is the only one of that name
        Assert.Equal("4", IssueLineUp.Sure([Album("4", "Thorgal", 1990, 12)], "Thorgal", null, numbers)?.Id);
        Assert.Null(IssueLineUp.Sure([Album("4", "Thorgal", 1990, 12), Album("5", "Thorgal", 1991, 12)], "Thorgal", null, numbers));
        Assert.Null(IssueLineUp.Sure([soft], "Thorgal", null, []));
    }

    [Fact]
    public void Issues_cover_a_series_when_they_have_nine_in_ten_of_its_numbers()
    {
        List<CatalogueIssue> issues = [.. Enumerable.Range(1, 9).Select(n => new CatalogueIssue($"{n}", $"{n}", null, null))];
        Assert.True(IssueLineUp.Covers(issues, [.. Enumerable.Range(1, 10)]));
        Assert.False(IssueLineUp.Covers(issues, [1, 2, 30]));
        Assert.False(IssueLineUp.Covers(issues, []));
    }
}
