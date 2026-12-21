using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Tests.Data;

/// <summary>The change log behind the delta sync endpoint</summary>
public sealed class SyncTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    [Fact]
    public async Task Null_or_unknown_cursor_requests_a_resync()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        await db.AddSeriesAsync(library, "S", 2, "1");
        var current = await db.Sync.CurrentCursorAsync(Ct);
        Assert.True(current > 0);

        var initial = await db.Sync.GetChangesAsync(null, "u", LibraryAccess.All, cancellationToken: Ct);
        Assert.True(initial.Resync);
        Assert.Equal(current, initial.Cursor);
        Assert.Empty(initial.Series);

        // a cursor from the future (e.g. a restored backup) also resyncs
        Assert.True((await db.Sync.GetChangesAsync(current + 100, "u", LibraryAccess.All, cancellationToken: Ct)).Resync);

        var none = await db.Sync.GetChangesAsync(current, "u", LibraryAccess.All, cancellationToken: Ct);
        Assert.False(none.Resync);
        Assert.False(none.HasMore);
        Assert.Equal(current, none.Cursor);
        Assert.Empty(none.Series);
        Assert.Empty(none.Books);
    }

    [Fact]
    public async Task Changes_are_coalesced_and_carry_current_state()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        var series = await db.AddSeriesAsync(library, "S", 5, "1", "2");
        var cursor = await db.Sync.CurrentCursorAsync(Ct);

        // several edits of the same series and progress
        await db.Metadata.PatchSeriesAsync(series.SeriesId, new SeriesMetadataUpdate { Title = "First" }, LibraryAccess.All, Ct);
        await db.Metadata.PatchSeriesAsync(series.SeriesId, new SeriesMetadataUpdate { Title = "Second" }, LibraryAccess.All, Ct);
        await db.Progress.UpdateAsync(user.Id, series.BooksAdded[0], new ReadProgressUpdate(2, null), LibraryAccess.All, Ct);
        await db.Progress.UpdateAsync(user.Id, series.BooksAdded[0], new ReadProgressUpdate(3, null), LibraryAccess.All, Ct);

        var changes = await db.Sync.GetChangesAsync(cursor, user.Id, LibraryAccess.All, cancellationToken: Ct);
        Assert.False(changes.Resync);
        var s = Assert.Single(changes.Series);
        Assert.Equal("Second", s.Metadata.Title);
        Assert.Equal(1, s.BooksInProgressCount);
        // books embed the series title, so both changed
        Assert.Equal(2, changes.Books.Count);
        Assert.All(changes.Books, b => Assert.Equal("Second", b.SeriesTitle));
        var p = Assert.Single(changes.ReadProgress);
        Assert.Equal(3, p.Progress.Page);
        Assert.Equal(await db.Sync.CurrentCursorAsync(Ct), changes.Cursor);

        // another user does not see this user's progress
        var other = await db.AddUserAsync("other@example.com");
        var otherChanges = await db.Sync.GetChangesAsync(cursor, other.Id, LibraryAccess.All, cancellationToken: Ct);
        Assert.Empty(otherChanges.ReadProgress);
        Assert.Equal(0, Assert.Single(otherChanges.Series).BooksInProgressCount);

        // deletion of progress is reported as a deletion
        var before = await db.Sync.CurrentCursorAsync(Ct);
        await db.Progress.DeleteAsync(user.Id, series.BooksAdded[0], LibraryAccess.All, Ct);
        var deleted = await db.Sync.GetChangesAsync(before, user.Id, LibraryAccess.All, cancellationToken: Ct);
        Assert.Equal([series.BooksAdded[0]], deleted.Deleted.ReadProgress);
        Assert.Empty(deleted.ReadProgress);
    }

    [Fact]
    public async Task Paging_through_changes_with_has_more()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var cursor = await db.Sync.CurrentCursorAsync(Ct);
        var created = new List<string>();
        for (var i = 0; i < 7; i++)
        {
            created.Add((await db.AddSeriesAsync(library, $"S{i}", 1, "1")).SeriesId);
        }
        var seen = new HashSet<string>();
        var rounds = 0;
        while (true)
        {
            var page = await db.Sync.GetChangesAsync(cursor, "u", LibraryAccess.All, limit: 3, Ct);
            Assert.False(page.Resync);
            Assert.True(page.Series.Count + page.Books.Count <= 3);
            foreach (var s in page.Series)
            {
                seen.Add(s.Id);
            }
            Assert.True(page.Cursor > cursor || !page.HasMore);
            cursor = page.Cursor;
            rounds++;
            if (!page.HasMore)
            {
                break;
            }
            Assert.True(rounds < 20);
        }
        Assert.True(rounds > 1);
        Assert.Equal(created.ToHashSet(), seen);

        // a change in between pages is not lost: it shows up later
        var mid = await db.Sync.CurrentCursorAsync(Ct);
        await db.Metadata.PatchSeriesAsync(created[0], new SeriesMetadataUpdate { Summary = "x" }, LibraryAccess.All, Ct);
        var after = await db.Sync.GetChangesAsync(mid, "u", LibraryAccess.All, cancellationToken: Ct);
        Assert.Equal("x", Assert.Single(after.Series).Metadata.Summary);
    }

    [Fact]
    public async Task Hard_deletions_and_access()
    {
        await using var db = await TestDatabase.CreateAsync();
        var open = await db.AddLibraryAsync("Open");
        var secret = await db.AddLibraryAsync("Secret");
        var a = await db.AddSeriesAsync(open, "A", 1, "1");
        var cursor = await db.Sync.CurrentCursorAsync(Ct);
        var b = await db.AddSeriesAsync(secret, "B", 1, "1");
        var changes = await db.Sync.GetChangesAsync(cursor, "u", LibraryAccess.Only([open.Id]), cancellationToken: Ct);
        Assert.Empty(changes.Series);
        Assert.Empty(changes.Books);

        var list = await db.ReadLists.CreateAsync(new ReadListCreation { Name = "L", BookIds = [a.BooksAdded[0]] }, Ct);
        var collection = await db.Collections.CreateAsync(new CollectionCreation { Name = "C", SeriesIds = [a.SeriesId] }, Ct);
        var c2 = await db.Sync.GetChangesAsync(cursor, "u", LibraryAccess.All, cancellationToken: Ct);
        Assert.Equal([list.Id], c2.ReadLists.Select(r => r.Id));
        Assert.Equal([collection.Id], c2.Collections.Select(r => r.Id));
        Assert.Contains(b.SeriesId, c2.Series.Select(s => s.Id));

        var beforeDelete = await db.Sync.CurrentCursorAsync(Ct);
        await db.ReadLists.DeleteAsync(list.Id, Ct);
        await db.Collections.DeleteAsync(collection.Id, Ct);
        await db.Scan.SoftDeleteSeriesAsync([a.SeriesId], Ct);
        var softDeleted = await db.Sync.GetChangesAsync(beforeDelete, "u", LibraryAccess.All, cancellationToken: Ct);
        Assert.Equal([list.Id], softDeleted.Deleted.ReadLists);
        Assert.Equal([collection.Id], softDeleted.Deleted.Collections);
        Assert.True(Assert.Single(softDeleted.Series).Deleted);

        var beforeTrash = await db.Sync.CurrentCursorAsync(Ct);
        await db.Scan.EmptyTrashAsync(null, Ct);
        var trashed = await db.Sync.GetChangesAsync(beforeTrash, "u", LibraryAccess.All, cancellationToken: Ct);
        Assert.Equal([a.SeriesId], trashed.Deleted.Series);
        Assert.Equal([a.BooksAdded[0]], trashed.Deleted.Books);
    }

    [Fact]
    public async Task Pruning_moves_the_minimum_cursor()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        await db.AddSeriesAsync(library, "Old", 1, "1");
        var oldCursor = await db.Sync.CurrentCursorAsync(Ct);
        Assert.Equal(0, await db.Sync.MinimumCursorAsync(Ct));

        db.Clock.Advance(TimeSpan.FromDays(40));
        var fresh = await db.AddSeriesAsync(library, "New", 1, "1");
        var deleted = await db.Sync.PruneAsync(TimeSpan.FromDays(30), cancellationToken: Ct);
        Assert.True(deleted > 0);
        Assert.Equal(oldCursor, await db.Sync.MinimumCursorAsync(Ct));

        // a client older than the pruned range resyncs, one at the boundary still gets complete changes
        Assert.True((await db.Sync.GetChangesAsync(oldCursor - 1, "u", LibraryAccess.All, cancellationToken: Ct)).Resync);
        var boundary = await db.Sync.GetChangesAsync(oldCursor, "u", LibraryAccess.All, cancellationToken: Ct);
        Assert.False(boundary.Resync);
        Assert.Equal([fresh.SeriesId], boundary.Series.Select(s => s.Id));

        // the row cap prunes as well, and the minimum never moves back
        await db.AddSeriesAsync(library, "Newer", 1, "1");
        await db.Sync.PruneAsync(TimeSpan.FromDays(30), maxRows: 1, Ct);
        var min = await db.Sync.MinimumCursorAsync(Ct);
        Assert.Equal(await db.Sync.CurrentCursorAsync(Ct) - 1, min);
        await db.Sync.PruneAsync(TimeSpan.FromDays(3650), cancellationToken: Ct);
        Assert.Equal(min, await db.Sync.MinimumCursorAsync(Ct));
    }

    [Fact]
    public async Task Pruning_deletes_superseded_rows_older_than_a_day_without_changing_any_answer()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        var series = await db.AddSeriesAsync(library, "S", 3, "1", "2");
        await db.Metadata.PatchSeriesAsync(series.SeriesId, new SeriesMetadataUpdate { Title = "First" }, LibraryAccess.All, Ct);
        await db.Progress.UpdateAsync(user.Id, series.BooksAdded[0], new ReadProgressUpdate(2, null), LibraryAccess.All, Ct);
        var cursor = await db.Sync.CurrentCursorAsync(Ct);
        await db.Metadata.PatchSeriesAsync(series.SeriesId, new SeriesMetadataUpdate { Title = "Second" }, LibraryAccess.All, Ct);
        await db.Progress.UpdateAsync(user.Id, series.BooksAdded[0], new ReadProgressUpdate(3, null), LibraryAccess.All, Ct);
        db.Clock.Advance(TimeSpan.FromDays(2));
        // a change of the last day keeps the rows it supersedes... none here: it is the newest row of its entity
        await db.Progress.UpdateAsync(user.Id, series.BooksAdded[1], new ReadProgressUpdate(1, null), LibraryAccess.All, Ct);

        static string Answer(SyncResult result) => string.Join("|", result.Series.Select(s => s.Id + ":" + s.Metadata.Title).Order())
            + "#" + string.Join("|", result.Books.Select(b => b.Id).Order())
            + "#" + string.Join("|", result.ReadProgress.Select(p => p.BookId + ":" + p.Progress.Page).Order());
        var fromStart = Answer(await db.Sync.GetChangesAsync(0, user.Id, LibraryAccess.All, cancellationToken: Ct));
        var fromCursor = Answer(await db.Sync.GetChangesAsync(cursor, user.Id, LibraryAccess.All, cancellationToken: Ct));
        var rowsBefore = await RowsAsync(db);

        var deleted = await db.Sync.PruneAsync(TimeSpan.FromDays(30), cancellationToken: Ct);

        Assert.True(deleted > 0);
        Assert.Equal(rowsBefore - deleted, await RowsAsync(db));
        // nothing was older than 30 days: no client has to resync
        Assert.Equal(0, await db.Sync.MinimumCursorAsync(Ct));
        Assert.Equal(fromStart, Answer(await db.Sync.GetChangesAsync(0, user.Id, LibraryAccess.All, cancellationToken: Ct)));
        Assert.Equal(fromCursor, Answer(await db.Sync.GetChangesAsync(cursor, user.Id, LibraryAccess.All, cancellationToken: Ct)));
        Assert.Equal(0, await db.Sync.PruneAsync(TimeSpan.FromDays(30), cancellationToken: Ct));
    }

    private static Task<long> RowsAsync(TestDatabase db) =>
        db.Database.ReadAsync(session => session.Command("SELECT COUNT(*) FROM change_log").ScalarLong(), Ct);
}
