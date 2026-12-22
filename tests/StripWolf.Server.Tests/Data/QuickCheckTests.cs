using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Tests.Data;

/// <summary>The check of the live database (Database.QuickCheckAsync): no false alarm about the search index, real damage still found</summary>
public sealed class QuickCheckTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    private static Task<long> SearchAsync(TestDatabase db) =>
        db.Database.ReadAsync(s => s.Command("SELECT COUNT(*) FROM search_fts WHERE search_fts MATCH 'album*'").ScalarLong(), Ct);

    [Fact]
    public async Task Writes_after_a_search_or_a_check_are_not_reported_as_damage()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        await db.AddSeriesAsync(library, "First", 1, "Album 1", "Album 2");

        // the pooled connection now remembers the layout of the search index, which the next write changes
        Assert.Equal(2, await SearchAsync(db));
        await db.AddSeriesAsync(library, "Second", 1, "Album 3", "Album 4");
        Assert.Null(await db.Database.QuickCheckAsync(Ct));

        await db.AddSeriesAsync(library, "Third", 1, "Album 5");
        Assert.Null(await db.Database.QuickCheckAsync(Ct));
        Assert.Null(db.Database.Damage);
        Assert.Equal(5, await SearchAsync(db));
    }

    [Fact]
    public async Task Checks_during_writes_and_searches_find_nothing()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        await db.AddSeriesAsync(library, "Start", 1, "Album 0");
        var writes = Task.Run(async () =>
        {
            for (var i = 1; i <= 40; i++)
            {
                await db.AddSeriesAsync(library, $"Series {i}", 1, $"Album {i} a", $"Album {i} b", $"Album {i} c");
            }
        }, Ct);
        var checks = 0;
        while (!writes.IsCompleted || checks == 0)
        {
            var search = SearchAsync(db);
            Assert.Null(await db.Database.QuickCheckAsync(Ct));
            await search;
            checks++;
        }
        await writes;
        Assert.Null(await db.Database.QuickCheckAsync(Ct));
        Assert.Null(db.Database.Damage);
    }

    [Fact]
    public async Task A_search_index_that_does_not_match_its_content_is_still_reported()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        await db.AddSeriesAsync(library, "First", 1, "Album 1", "Album 2");
        Assert.Null(await db.Database.QuickCheckAsync(Ct));

        // the text of one document is gone, its words are still in the index
        await db.Database.WriteAsync(s => s.Exec("DELETE FROM search_fts_content WHERE id = (SELECT MAX(id) FROM search_fts_content)"), Ct);

        var problem = await db.Database.QuickCheckAsync(Ct);
        Assert.NotNull(problem);
        Assert.Contains("search_fts", problem, StringComparison.Ordinal);
        Assert.Equal(problem, db.Database.Damage?.Message);
    }
}
