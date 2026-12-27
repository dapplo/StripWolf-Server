using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Data;

/// <summary>A user's own page bookmarks: last writer wins, the list over all books, and the sync</summary>
public sealed class PageBookmarkTests
{
    private static readonly DateTime T0 = new(2024, 5, 1, 10, 0, 0, 250, DateTimeKind.Utc);

    private static CancellationToken Ct => TestDatabase.Ct;

    private static async Task<PageBookmarkResult> ApplyAsync(TestDatabase db, string user, PageBookmarkChange change, LibraryAccess? access = null) =>
        Assert.Single(await db.Bookmarks.ApplyAsync(user, [change], access ?? LibraryAccess.All, Ct));

    [Fact]
    public async Task The_newest_change_of_a_page_wins()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var book = (await db.AddSeriesAsync(library, "S", 10, "1")).BooksAdded[0];
        var user = (await db.AddUserAsync()).Id;

        var set = await ApplyAsync(db, user, new(book, 7, "the storm", T0));
        Assert.Equal((PageBookmarkOutcome.Applied, new PageBookmark(7, "the storm", T0, T0)), (set.Outcome, set.Current));

        // setting it again without a note keeps the note and the day it was set
        var again = await ApplyAsync(db, user, new(book, 7, null, T0.AddMinutes(1)));
        Assert.Equal(new PageBookmark(7, "the storm", T0, T0.AddMinutes(1)), again.Current);

        // an older removal made offline does not win, a newer one does, and then an older bookmark does not come back
        var late = await ApplyAsync(db, user, new(book, 7, null, T0, Deleted: true));
        Assert.Equal((PageBookmarkOutcome.Stale, 7), (late.Outcome, late.Current!.Page));
        Assert.Equal(PageBookmarkOutcome.Applied, (await ApplyAsync(db, user, new(book, 7, null, T0.AddMinutes(2), Deleted: true))).Outcome);
        var old = await ApplyAsync(db, user, new(book, 7, "old", T0.AddMinutes(1)));
        Assert.Equal((PageBookmarkOutcome.Stale, null), (old.Outcome, old.Current));
        Assert.Empty((await db.Bookmarks.ListAsync(user, book, LibraryAccess.All, Ct))!);

        // set anew: the old note is gone
        Assert.Equal(new PageBookmark(7, "", T0.AddMinutes(3), T0.AddMinutes(3)), (await ApplyAsync(db, user, new(book, 7, null, T0.AddMinutes(3)))).Current);

        Assert.Equal(PageBookmarkOutcome.Invalid, (await ApplyAsync(db, user, new(book, 11, null, T0))).Outcome);
        Assert.Equal(PageBookmarkOutcome.Invalid, (await ApplyAsync(db, user, new(book, 0, null, T0))).Outcome);
        Assert.Equal(PageBookmarkOutcome.NotFound, (await ApplyAsync(db, user, new("missing", 1, null, T0))).Outcome);
        Assert.Equal(PageBookmarkOutcome.NotFound, (await ApplyAsync(db, user, new(book, 1, null, T0), LibraryAccess.Only([]))).Outcome);
        Assert.Null(await db.Bookmarks.ListAsync(user, book, LibraryAccess.Only([]), Ct));
    }

    [Fact]
    public async Task The_books_are_listed_by_their_newest_bookmark_for_that_user_only()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var books = (await db.AddSeriesAsync(library, "S", 10, "1", "2", "3")).BooksAdded;
        var user = (await db.AddUserAsync()).Id;
        var other = (await db.AddUserAsync("other@example.com")).Id;
        await db.Bookmarks.ApplyAsync(user, [
            new(books[0], 9, null, T0), new(books[1], 2, null, T0.AddMinutes(1)), new(books[0], 3, "x", T0.AddMinutes(2)),
            new(books[2], 1, null, T0), new(books[2], 1, null, T0.AddMinutes(5), Deleted: true),
        ], LibraryAccess.All, Ct);
        await ApplyAsync(db, other, new(books[2], 4, null, T0));

        var list = await db.Bookmarks.ListBooksAsync(user, LibraryAccess.All, PageRequest.Of(0, 20), Ct);
        Assert.Equal(2, list.TotalElements);
        Assert.Equal([books[0], books[1]], list.Content.Select(entry => entry.Book.Id));
        Assert.Equal([3, 9], list.Content[0].Bookmarks.Select(b => b.Page));
        var second = await db.Bookmarks.ListBooksAsync(user, LibraryAccess.All, PageRequest.Of(1, 1), Ct);
        Assert.Equal(books[1], Assert.Single(second.Content).Book.Id);
        Assert.Empty((await db.Bookmarks.ListBooksAsync(user, LibraryAccess.Only([]), PageRequest.Of(0, 20), Ct)).Content);
    }

    [Fact]
    public async Task Sync_sends_the_whole_list_of_a_book_whose_bookmarks_changed()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var books = (await db.AddSeriesAsync(library, "S", 10, "1", "2")).BooksAdded;
        var user = (await db.AddUserAsync()).Id;
        var other = (await db.AddUserAsync("other@example.com")).Id;
        await db.Bookmarks.ApplyAsync(user, [new(books[0], 2, null, T0), new(books[0], 5, null, T0), new(books[1], 1, null, T0)], LibraryAccess.All, Ct);

        // a full pass, in small pages: every book with bookmarks once
        var passed = new List<SyncBookmarks>();
        SyncPosition? position = null;
        long cursor;
        while (true)
        {
            var page = await db.Sync.GetSnapshotAsync(position, user, LibraryAccess.All, 2, Ct);
            passed.AddRange(page.Bookmarks);
            cursor = page.Cursor;
            if (!page.HasMore)
            {
                break;
            }
            position = SyncPosition.Parse(page.Continuation);
            Assert.NotNull(position);
        }
        Assert.Equal(books.Order(StringComparer.Ordinal), passed.Select(b => b.BookId));
        Assert.Equal([2, 5], passed.Single(b => b.BookId == books[0]).Bookmarks.Select(b => b.Page));

        await db.Bookmarks.ApplyAsync(user, [new(books[0], 2, null, T0.AddMinutes(1), Deleted: true), new(books[1], 1, null, T0.AddMinutes(1), Deleted: true)], LibraryAccess.All, Ct);
        var changes = await db.Sync.GetChangesAsync(cursor, user, LibraryAccess.All, cancellationToken: Ct);
        Assert.Equal([5], changes.Bookmarks.Single(b => b.BookId == books[0]).Bookmarks.Select(b => b.Page));
        Assert.Empty(changes.Bookmarks.Single(b => b.BookId == books[1]).Bookmarks);

        // nobody else hears of them, and a refused change is no change
        Assert.Empty((await db.Sync.GetChangesAsync(cursor, other, LibraryAccess.All, cancellationToken: Ct)).Bookmarks);
        await ApplyAsync(db, user, new(books[0], 5, "old", T0.AddMinutes(-1)));
        Assert.Empty((await db.Sync.GetChangesAsync(changes.Cursor, user, LibraryAccess.All, cancellationToken: Ct)).Bookmarks);
    }
}
