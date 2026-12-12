using StripWolf.Server.Application.Persistence;
using StripWolf.Server.StripWolfApi;
using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Tests.Data;

/// <summary>FTS5 escaping and SQL injection attempts</summary>
public sealed class FullTextAndInjectionTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    [Theory]
    [InlineData("wolf", "\"wolf\"*")]
    [InlineData("strip wolf", "\"strip\"* \"wolf\"*")]
    [InlineData("\"wolf", "\"wolf\"*")]
    [InlineData("wo\"lf", "\"wo\"* \"lf\"*")]
    [InlineData("wolf*", "\"wolf\"*")]
    [InlineData("title:wolf", "\"title\"* \"wolf\"*")]
    [InlineData("a NEAR b", "\"a\"* \"NEAR\"* \"b\"*")]
    [InlineData("NEAR(a b, 2)", "\"NEAR\"* \"a\"* \"b\"* \"2\"*")]
    [InlineData("-wolf OR ^x", "\"wolf\"* \"OR\"* \"x\"*")]
    [InlineData("Astérix", "\"Astérix\"*")]
    [InlineData("   ", null)]
    [InlineData("\"*:()", null)]
    [InlineData(null, null)]
    public void Match_queries_are_escaped(string? input, string? expected)
    {
        Assert.Equal(expected, FullText.ToMatchQuery(input));
    }

    [Fact]
    public void Match_queries_are_bounded()
    {
        var query = FullText.ToMatchQuery(string.Join(' ', Enumerable.Range(0, 100).Select(i => "w" + i)) + " " + new string('x', 1000));
        Assert.Equal(12, query!.Split(' ').Length);
    }

    private static async Task<(TestDatabase Db, Dictionary<string, string> Series)> SeedAsync()
    {
        var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var ids = new Dictionary<string, string>();
        foreach (var name in new[] { "Astérix", "Asterix Omnibus", "Strip Wolf", "NEAR and far", "Title: colon", "Quote \"me\"", "Star*Trek" })
        {
            ids[name] = (await db.AddSeriesAsync(library, name, 2, "1")).SeriesId;
        }
        return (db, ids);
    }

    private static async Task<List<string>> Find(TestDatabase db, string text)
    {
        var page = await db.Series.SearchAsync(new SearchRequest(null, text), "u", LibraryAccess.All, PageRequest.Of(0, 50, SortOrder.Asc("name")), Ct);
        return page.Content.Select(s => s.Name).ToList();
    }

    [Fact]
    public async Task Full_text_search_finds_by_prefix_and_ignores_syntax()
    {
        var (db, _) = await SeedAsync();
        await using var __ = db;
        // accents removed by the tokenizer, prefix matching
        Assert.Equal(["Asterix Omnibus", "Astérix"], await Find(db, "asterix"));
        Assert.Equal(["Asterix Omnibus", "Astérix"], await Find(db, "ast"));
        Assert.Equal(["Asterix Omnibus"], await Find(db, "aster omni"));
        Assert.Equal(["Strip Wolf"], await Find(db, "wolf strip"));
        // FTS syntax is plain text
        Assert.Equal(["NEAR and far"], await Find(db, "NEAR"));
        Assert.Equal(["NEAR and far"], await Find(db, "near far"));
        Assert.Equal(["Title: colon"], await Find(db, "title:colon"));
        Assert.Equal(["Quote \"me\""], await Find(db, "\"quote"));
        Assert.Equal(["Quote \"me\""], await Find(db, "quote \"me\""));
        Assert.Equal(["Star*Trek"], await Find(db, "star*"));
        Assert.Equal(["Star*Trek"], await Find(db, "star*trek"));
        Assert.Empty(await Find(db, "*"));
        Assert.Empty(await Find(db, "\""));
        Assert.Empty(await Find(db, "nothing-like-this"));

        // relevance is the default sort with full text
        var relevance = (await db.Series.SearchAsync(new SearchRequest(null, "asterix"), "u", LibraryAccess.All, PageRequest.Of(0, 20), Ct)).ToDto(item => item);
        Assert.Equal(2, relevance.Content.Count);
        Assert.True(relevance.Sort.Sorted);

        // full text combines with conditions
        var combined = await db.Series.SearchAsync(new SearchRequest(new StringCondition(SearchField.Title, SearchOperator.Contains, "omni"), "asterix"),
            "u", LibraryAccess.All, PageRequest.Of(0, 20), Ct);
        Assert.Equal(["Asterix Omnibus"], combined.Content.Select(s => s.Name));
    }

    [Fact]
    public async Task Full_text_index_follows_metadata_changes_and_deletion()
    {
        var (db, ids) = await SeedAsync();
        await using var __ = db;
        await db.Metadata.PatchSeriesAsync(ids["Strip Wolf"], new SeriesMetadataUpdate { Title = "Lupus Comicus" }, LibraryAccess.All, Ct);
        Assert.Equal(["Strip Wolf"], await Find(db, "lupus"));
        await db.Scan.ApplySeriesMetadataAsync(ids["Strip Wolf"], new SeriesMetadataInput { Publisher = "Rudel Verlag" }, Ct);
        Assert.Equal(["Strip Wolf"], await Find(db, "rudel"));

        var bookId = (await db.BookIdsAsync(ids["Strip Wolf"]))[0];
        await db.Scan.ApplyBookMetadataAsync(bookId, new BookMetadataInput { Title = "Howling night", Authors = [new Author("Grimm", "writer")] }, Ct);
        var books = await db.Books.SearchAsync(new SearchRequest(null, "howl grimm"), "u", LibraryAccess.All, PageRequest.Of(0, 20), Ct);
        Assert.Equal([bookId], books.Content.Select(b => b.Id));

        await db.Scan.SoftDeleteSeriesAsync([ids["Strip Wolf"]], Ct);
        await db.Scan.EmptyTrashAsync(null, Ct);
        Assert.Empty(await Find(db, "lupus"));
        Assert.Empty((await db.Books.SearchAsync(new SearchRequest(null, "howl"), "u", LibraryAccess.All, PageRequest.Of(0, 20), Ct)).Content);
        Assert.Equal(0L, await db.Database.ReadAsync(s => s.Command("SELECT COUNT(*) FROM search_doc WHERE entity_id IN ($a, $b)")
            .P("$a", ids["Strip Wolf"]).P("$b", bookId).ScalarLong(), Ct));
    }

    public static TheoryData<string> Payloads =>
    [
        "' OR 1=1 --",
        "\" OR \"\"=\"",
        "x'); DROP TABLE series; --",
        "1; DELETE FROM book",
        "%' UNION SELECT id, id FROM \"user\" --",
        "\0",
        "\\'",
    ];

    [Theory]
    [MemberData(nameof(Payloads))]
    public async Task Injection_in_search_values_is_inert(string payload)
    {
        var (db, ids) = await SeedAsync();
        await using var __ = db;
        var conditions = new SearchCondition[]
        {
            new StringCondition(SearchField.Title, SearchOperator.Is, payload),
            new StringCondition(SearchField.Title, SearchOperator.Contains, payload),
            new StringCondition(SearchField.Title, SearchOperator.BeginsWith, payload),
            new StringCondition(SearchField.Title, SearchOperator.EndsWith, payload),
            new StringCondition(SearchField.LibraryId, SearchOperator.Is, payload),
            new StringCondition(SearchField.CollectionId, SearchOperator.Is, payload),
            new StringCondition(SearchField.Tag, SearchOperator.Is, payload),
            new StringCondition(SearchField.Genre, SearchOperator.Is, payload),
            new StringCondition(SearchField.Publisher, SearchOperator.Is, payload),
            new AuthorCondition(SearchOperator.Is, payload, payload),
        };
        foreach (var condition in conditions)
        {
            var page = await db.Series.SearchAsync(new SearchRequest(condition, payload), "u", LibraryAccess.All, PageRequest.Of(0, 20), Ct);
            Assert.Empty(page.Content);
        }
        var books = await db.Books.SearchAsync(new SearchRequest(new StringCondition(SearchField.SeriesId, SearchOperator.Is, payload), null), payload,
            LibraryAccess.Only([payload]), PageRequest.Of(0, 20), Ct);
        Assert.Empty(books.Content);
        Assert.Null(await db.Series.GetAsync(payload, payload, LibraryAccess.All, Ct));
        Assert.Empty(await db.Referential.AuthorsAsync(payload, payload, new ReferentialScope(payload, payload, payload, payload), LibraryAccess.All, Ct));
        Assert.Empty((await db.Collections.ListAsync(LibraryAccess.All, PageRequest.Of(0, 20), payload, [payload], Ct)).Content);
        Assert.Null(await db.Users.FindByEmailAsync(payload, Ct));

        // everything is still there
        var all = await db.Series.SearchAsync(SearchRequest.Empty, "u", LibraryAccess.All, PageRequest.Of(0, 50), Ct);
        Assert.Equal(ids.Count, all.TotalElements);
    }

    [Theory]
    [MemberData(nameof(Payloads))]
    public async Task Injection_in_sort_parameters_is_ignored(string payload)
    {
        var (db, ids) = await SeedAsync();
        await using var __ = db;
        var sort = PageRequest.ParseSort([payload, payload + ",desc", "name;" + payload, "metadata.titleSort," + payload]);
        var series = await db.Series.SearchAsync(SearchRequest.Empty, "u", LibraryAccess.All, PageRequest.Of(0, 50).WithSort([.. sort]), Ct);
        Assert.Equal(ids.Count, series.Content.Count);
        var books = await db.Books.SearchAsync(SearchRequest.Empty, "u", LibraryAccess.All, PageRequest.Of(0, 50).WithSort([.. sort]), Ct);
        Assert.Equal(ids.Count, books.Content.Count);
        var collections = await db.Collections.ListAsync(LibraryAccess.All, PageRequest.Of(0, 50).WithSort([.. sort]), cancellationToken: Ct);
        Assert.Empty(collections.Content);
        Assert.Equal(ids.Count, (await db.Series.SearchAsync(SearchRequest.Empty, "u", LibraryAccess.All, PageRequest.Of(0, 50), Ct)).TotalElements);
    }

    [Fact]
    public async Task Malicious_names_are_stored_verbatim()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync("'); DROP TABLE library; --");
        var series = await db.AddSeriesAsync(library, "Robert'); DROP TABLE series;--", 2, "1");
        var loaded = await db.Series.GetAsync(series.SeriesId, "u", LibraryAccess.All, Ct);
        Assert.Equal("Robert'); DROP TABLE series;--", loaded!.Metadata.Title);
        Assert.Equal("'); DROP TABLE library; --", (await db.Libraries.GetAsync(library.Id, LibraryAccess.All, Ct))!.Name);
    }
}
