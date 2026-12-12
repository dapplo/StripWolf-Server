using StripWolf.Server.Application.Persistence;
using StripWolf.Server.StripWolfApi;
using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Tests.Data;

/// <summary>Read progress transitions, series counters, on-deck, in-progress, siblings and pages</summary>
public sealed class ReadProgressTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    [Fact]
    public async Task Progress_transitions_follow_komga()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var series = await db.AddSeriesAsync(library, "S", 10, "1", "2");
        var user = await db.AddUserAsync();
        var book = (await db.BookIdsAsync(series.SeriesId))[0];
        var all = LibraryAccess.All;

        Assert.Null(await db.Progress.GetAsync(user.Id, book, all, Ct));

        // page within the book: in progress
        var r1 = await db.Progress.UpdateAsync(user.Id, book, new ReadProgressUpdate(3, null, "dev1", "Tablet"), all, Ct);
        Assert.Equal(ReadProgressOutcome.Applied, r1.Outcome);
        Assert.Equal(3, r1.Progress!.Page);
        Assert.False(r1.Progress.Completed);
        Assert.Equal("dev1", r1.Progress.DeviceId);
        Assert.Equal("Tablet", r1.Progress.DeviceName);
        var s = await db.Series.GetAsync(series.SeriesId, user.Id, all, Ct);
        Assert.Equal((0, 1, 1), (s!.BooksReadCount, s.BooksInProgressCount, s.BooksUnreadCount));
        Assert.Equal(3, (await db.Books.GetAsync(book, user.Id, all, Ct))!.ReadProgress!.Page);

        // out of range pages are invalid and change nothing
        Assert.Equal(ReadProgressOutcome.Invalid, (await db.Progress.UpdateAsync(user.Id, book, new ReadProgressUpdate(0, null), all, Ct)).Outcome);
        Assert.Equal(ReadProgressOutcome.Invalid, (await db.Progress.UpdateAsync(user.Id, book, new ReadProgressUpdate(11, null), all, Ct)).Outcome);
        Assert.Equal(ReadProgressOutcome.Invalid, (await db.Progress.UpdateAsync(user.Id, book, new ReadProgressUpdate(null, null), all, Ct)).Outcome);
        Assert.Equal(3, (await db.Progress.GetAsync(user.Id, book, all, Ct))!.Page);

        // the last page completes the book
        db.Clock.Advance(TimeSpan.FromMinutes(5));
        var r2 = await db.Progress.UpdateAsync(user.Id, book, new ReadProgressUpdate(10, null), all, Ct);
        Assert.True(r2.Progress!.Completed);
        Assert.Equal(db.Clock.Now.UtcDateTime, r2.Progress.ReadDate);

        // going back un-completes it
        var r3 = await db.Progress.UpdateAsync(user.Id, book, new ReadProgressUpdate(2, null), all, Ct);
        Assert.False(r3.Progress!.Completed);

        // completed = true means the last page, whatever page was sent
        var r4 = await db.Progress.UpdateAsync(user.Id, book, new ReadProgressUpdate(4, true), all, Ct);
        Assert.Equal(10, r4.Progress!.Page);
        Assert.True(r4.Progress.Completed);
        // completed = false with a page is a page update
        var r5 = await db.Progress.UpdateAsync(user.Id, book, new ReadProgressUpdate(5, false), all, Ct);
        Assert.Equal(5, r5.Progress!.Page);
        Assert.False(r5.Progress.Completed);

        // mark unread
        Assert.True(await db.Progress.DeleteAsync(user.Id, book, all, Ct));
        Assert.Null(await db.Progress.GetAsync(user.Id, book, all, Ct));
        s = await db.Series.GetAsync(series.SeriesId, user.Id, all, Ct);
        Assert.Equal((0, 0, 2), (s!.BooksReadCount, s.BooksInProgressCount, s.BooksUnreadCount));

        // progress is per user
        var other = await db.AddUserAsync("other@example.com");
        await db.Progress.UpdateAsync(other.Id, book, new ReadProgressUpdate(null, true), all, Ct);
        Assert.Null(await db.Progress.GetAsync(user.Id, book, all, Ct));
        Assert.Equal(0, (await db.Series.GetAsync(series.SeriesId, user.Id, all, Ct))!.BooksReadCount);
        Assert.Equal(1, (await db.Series.GetAsync(series.SeriesId, other.Id, all, Ct))!.BooksReadCount);
    }

    [Fact]
    public async Task Series_mark_read_and_unread()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var series = await db.AddSeriesAsync(library, "S", 7, "1", "2", "3");
        var user = await db.AddUserAsync();
        await db.Progress.UpdateAsync(user.Id, series.BooksAdded[0], new ReadProgressUpdate(2, null), LibraryAccess.All, Ct);
        Assert.True(await db.Progress.MarkSeriesReadAsync(user.Id, series.SeriesId, LibraryAccess.All, Ct));
        var s = await db.Series.GetAsync(series.SeriesId, user.Id, LibraryAccess.All, Ct);
        Assert.Equal(3, s!.BooksReadCount);
        var books = await db.Books.GetManyAsync(series.BooksAdded, user.Id, LibraryAccess.All, Ct);
        Assert.All(books, b => Assert.Equal((7, true), (b.ReadProgress!.Page, b.ReadProgress.Completed)));

        Assert.True(await db.Progress.MarkSeriesUnreadAsync(user.Id, series.SeriesId, LibraryAccess.All, Ct));
        s = await db.Series.GetAsync(series.SeriesId, user.Id, LibraryAccess.All, Ct);
        Assert.Equal((0, 3), (s!.BooksReadCount, s.BooksUnreadCount));
        var unread = await db.Series.SearchAsync(new SearchRequest(new StringCondition(SearchField.ReadStatus, SearchOperator.Is, "UNREAD"), null),
            user.Id, LibraryAccess.All, PageRequest.Of(0, 20), Ct);
        Assert.Single(unread.Content);
    }

    [Fact]
    public async Task Batch_is_last_writer_wins()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var series = await db.AddSeriesAsync(library, "S", 10, "1", "2");
        var user = await db.AddUserAsync();
        var (b1, b2) = (series.BooksAdded[0], series.BooksAdded[1]);
        var t0 = new DateTime(2024, 6, 1, 10, 0, 0, DateTimeKind.Utc);

        var first = await db.Progress.ApplyBatchAsync(user.Id, [
            new ReadProgressBatchItem(b1, 5, null, t0, DeviceId: "phone"),
            new ReadProgressBatchItem(b2, null, true, t0),
            new ReadProgressBatchItem("missing", 1, null, t0),
            new ReadProgressBatchItem(b1, 99, null, t0.AddSeconds(1)),
        ], LibraryAccess.All, Ct);
        Assert.Equal([ReadProgressBatchStatus.Applied, ReadProgressBatchStatus.Applied, ReadProgressBatchStatus.NotFound, ReadProgressBatchStatus.Invalid],
            first.Results.Select(r => r.Status));
        Assert.Equal(t0, (await db.Progress.GetAsync(user.Id, b1, LibraryAccess.All, Ct))!.LastModified);

        // an older update from another device is stale and returns the current state
        var stale = await db.Progress.ApplyBatchAsync(user.Id, [new ReadProgressBatchItem(b1, 2, null, t0.AddMinutes(-1), DeviceId: "tablet")], LibraryAccess.All, Ct);
        Assert.Equal(ReadProgressBatchStatus.Stale, stale.Results[0].Status);
        Assert.Equal(5, stale.Results[0].Current!.Page);
        Assert.Equal("phone", stale.Results[0].Current!.DeviceId);

        // a newer one wins; an older delete is stale, a newer delete applies
        var newer = await db.Progress.ApplyBatchAsync(user.Id, [new ReadProgressBatchItem(b1, 8, null, t0.AddMinutes(1))], LibraryAccess.All, Ct);
        Assert.Equal(8, newer.Results[0].Current!.Page);
        var oldDelete = await db.Progress.ApplyBatchAsync(user.Id, [new ReadProgressBatchItem(b1, null, null, t0, Deleted: true)], LibraryAccess.All, Ct);
        Assert.Equal(ReadProgressBatchStatus.Stale, oldDelete.Results[0].Status);
        var newDelete = await db.Progress.ApplyBatchAsync(user.Id, [new ReadProgressBatchItem(b1, null, null, t0.AddMinutes(2), Deleted: true)], LibraryAccess.All, Ct);
        Assert.Equal(ReadProgressBatchStatus.Applied, newDelete.Results[0].Status);
        Assert.Null(await db.Progress.GetAsync(user.Id, b1, LibraryAccess.All, Ct));
    }

    [Fact]
    public async Task On_deck_follows_komga()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var user = await db.AddUserAsync();
        var all = LibraryAccess.All;
        var started = await db.AddSeriesAsync(library, "Started", 5, "1", "2", "3");      // book 1 read -> book 2 on deck
        var inProgress = await db.AddSeriesAsync(library, "InProgress", 5, "1", "2");     // book 1 read, book 2 in progress -> not on deck
        var finished = await db.AddSeriesAsync(library, "Finished", 5, "1");              // all read -> not on deck
        var untouched = await db.AddSeriesAsync(library, "Untouched", 5, "1", "2");       // nothing read -> not on deck
        var gap = await db.AddSeriesAsync(library, "Gap", 5, "1", "2", "3");              // book 2 read -> book 1 on deck (first unread)
        _ = untouched;

        var s1 = await db.BookIdsAsync(started.SeriesId);
        var s2 = await db.BookIdsAsync(inProgress.SeriesId);
        var s4 = await db.BookIdsAsync(gap.SeriesId);
        await db.Progress.UpdateAsync(user.Id, s1[0], new ReadProgressUpdate(null, true), all, Ct);
        db.Clock.Advance(TimeSpan.FromMinutes(1));
        await db.Progress.UpdateAsync(user.Id, s2[0], new ReadProgressUpdate(null, true), all, Ct);
        await db.Progress.UpdateAsync(user.Id, s2[1], new ReadProgressUpdate(2, null), all, Ct);
        await db.Progress.MarkSeriesReadAsync(user.Id, finished.SeriesId, all, Ct);
        db.Clock.Advance(TimeSpan.FromMinutes(1));
        await db.Progress.UpdateAsync(user.Id, s4[1], new ReadProgressUpdate(null, true), all, Ct);

        var deck = await db.Books.OnDeckAsync(user.Id, all, PageRequest.Of(0, 20), cancellationToken: Ct);
        // most recently read series first
        Assert.Equal([s4[0], s1[1]], deck.Content.Select(b => b.Id));
        Assert.Equal(2, deck.TotalElements);
        Assert.All(deck.Content, b => Assert.Null(b.ReadProgress));
        Assert.Equal("Gap", deck.Content[0].SeriesTitle);

        var paged = (await db.Books.OnDeckAsync(user.Id, all, PageRequest.Of(1, 1), cancellationToken: Ct)).ToDto(item => item);
        Assert.Equal([s1[1]], paged.Content.Select(b => b.Id));
        Assert.Equal(2, paged.TotalPages);

        // a deleted next book is skipped
        await db.Scan.SoftDeleteBooksAsync([s1[1]], Ct);
        deck = await db.Books.OnDeckAsync(user.Id, all, PageRequest.Of(0, 20), cancellationToken: Ct);
        Assert.Contains(s1[2], deck.Content.Select(b => b.Id));

        // in progress books
        var reading = await db.Books.InProgressAsync(user.Id, all, PageRequest.Of(0, 20), Ct);
        Assert.Equal([s2[1]], reading.Content.Select(b => b.Id));
    }

    [Fact]
    public async Task Siblings_and_pages()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var series = await db.AddSeriesAsync(library, "S", 3, "1", "2", "3");
        var ids = await db.BookIdsAsync(series.SeriesId);
        Assert.Equal(ids[1], (await db.Books.SiblingInSeriesAsync(ids[0], true, "u", LibraryAccess.All, Ct))!.Id);
        Assert.Equal(ids[0], (await db.Books.SiblingInSeriesAsync(ids[1], false, "u", LibraryAccess.All, Ct))!.Id);
        Assert.Null(await db.Books.SiblingInSeriesAsync(ids[0], false, "u", LibraryAccess.All, Ct));
        Assert.Null(await db.Books.SiblingInSeriesAsync(ids[2], true, "u", LibraryAccess.All, Ct));
        await db.Scan.SoftDeleteBooksAsync([ids[1]], Ct);
        Assert.Equal(ids[2], (await db.Books.SiblingInSeriesAsync(ids[0], true, "u", LibraryAccess.All, Ct))!.Id);

        var pages = await db.Books.GetPagesAsync(ids[0], LibraryAccess.All, Ct);
        Assert.NotNull(pages);
        Assert.Equal([1, 2, 3], pages.Select(p => p.Number));
        Assert.Equal("page001.jpg", pages![0].FileName);
        Assert.Equal((300, 450, 5001L), (pages[0].Width, pages[0].Height, pages[0].SizeBytes));
        Assert.Equal("4.9 KiB", pages[0].Size);
        var infos = await db.Books.GetPageInfosAsync(ids[0], LibraryAccess.All, Ct);
        Assert.Equal("image/jpeg", infos![2].MediaType);
        var file = await db.Books.GetFileInfoAsync(ids[0], LibraryAccess.All, Ct);
        Assert.NotNull(file);
    }
}
