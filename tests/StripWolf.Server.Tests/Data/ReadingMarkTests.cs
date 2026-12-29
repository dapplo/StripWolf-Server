using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Data;

/// <summary>What a user wants to read, the series they set aside, and the history of what they read</summary>
public sealed class ReadingMarkTests
{
    private static readonly DateTime T0 = new(2024, 5, 1, 10, 0, 0, DateTimeKind.Utc);

    private static CancellationToken Ct => TestDatabase.Ct;

    private static ReadingMarkChange Want(string? series, string? book, DateTime at, bool set = true) => new(ReadingMarkKind.WantToRead, series, book, set, at);

    private static ReadingMarkChange Aside(string series, DateTime at, bool set = true) => new(ReadingMarkKind.SetAside, series, null, set, at);

    private static async Task<ReadingMarkOutcome> ApplyAsync(TestDatabase db, string user, ReadingMarkChange change, LibraryAccess? access = null) =>
        Assert.Single(await db.Marks.ApplyAsync(user, [change], access ?? LibraryAccess.All, Ct));

    private static Task ReadAsync(TestDatabase db, string user, string book, int page, DateTime at) =>
        db.Progress.ApplyBatchAsync(user, [new ReadProgressBatchItem(book, page, null, at)], LibraryAccess.All, Ct);

    private static async Task<IEnumerable<string>> WantedAsync(TestDatabase db, string user, LibraryAccess? access = null, params string[] libraries) =>
        (await db.Marks.WantToReadAsync(user, access ?? LibraryAccess.All, PageRequest.Of(0, 20), libraries.Length > 0 ? libraries : null, Ct)).Content.Select(entry => entry.Book?.Id ?? entry.Series!.Id);

    [Fact]
    public async Task The_newest_change_of_a_mark_wins()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var series = await db.AddSeriesAsync(library, "S", 10, "1", "2");
        var other = await db.AddSeriesAsync(await db.AddLibraryAsync("Other"), "T", 10, "1");
        var user = (await db.AddUserAsync()).Id;
        var book = series.BooksAdded[1];

        Assert.Equal(ReadingMarkOutcome.Applied, await ApplyAsync(db, user, Want(null, book, T0)));
        Assert.Equal(ReadingMarkOutcome.Applied, await ApplyAsync(db, user, Want(other.SeriesId, null, T0.AddMinutes(1))));
        Assert.Equal([other.SeriesId, book], await WantedAsync(db, user));
        Assert.Equal([book], await WantedAsync(db, user, null, library.Id));
        Assert.Equal([book], await WantedAsync(db, user, LibraryAccess.Only([library.Id])));
        var second = await db.Marks.WantToReadAsync(user, LibraryAccess.All, PageRequest.Of(1, 1), null, Ct);
        Assert.Equal((2, book), (second.TotalElements, Assert.Single(second.Content).Book!.Id));
        Assert.Empty(await WantedAsync(db, (await db.AddUserAsync("other@example.com")).Id));

        // an older removal made offline does not win; a newer one does, and then an older mark does not come back
        Assert.Equal(ReadingMarkOutcome.Stale, await ApplyAsync(db, user, Want(null, book, T0.AddMinutes(-1), set: false)));
        Assert.Equal(ReadingMarkOutcome.Applied, await ApplyAsync(db, user, Want(null, book, T0.AddMinutes(2), set: false)));
        Assert.Equal(ReadingMarkOutcome.Stale, await ApplyAsync(db, user, Want(null, book, T0.AddMinutes(1))));
        Assert.Equal([other.SeriesId], await WantedAsync(db, user));

        Assert.Equal(ReadingMarkOutcome.NotFound, await ApplyAsync(db, user, Want(null, "missing", T0)));
        Assert.Equal(ReadingMarkOutcome.NotFound, await ApplyAsync(db, user, Want(series.SeriesId, null, T0), LibraryAccess.Only([])));
    }

    [Fact]
    public async Task Reading_ends_want_to_read_and_an_unread_book_brings_it_back()
    {
        await using var db = await TestDatabase.CreateAsync();
        var series = await db.AddSeriesAsync(await db.AddLibraryAsync(), "S", 10, "1", "2");
        var (first, last) = (series.BooksAdded[0], series.BooksAdded[1]);
        var user = (await db.AddUserAsync()).Id;
        await db.Marks.ApplyAsync(user, [Want(series.SeriesId, null, T0), Want(null, first, T0.AddMinutes(1))], LibraryAccess.All, Ct);

        await ReadAsync(db, user, first, 4, T0.AddHours(1));
        Assert.Equal([first, series.SeriesId], await WantedAsync(db, user));
        await ReadAsync(db, user, first, 10, T0.AddHours(2));
        Assert.Equal([series.SeriesId], await WantedAsync(db, user));
        await ReadAsync(db, user, last, 10, T0.AddHours(3));
        Assert.Empty(await WantedAsync(db, user));
        Assert.Empty(await db.Marks.ListAsync(user, LibraryAccess.All, Ct));

        // wanting a finished book means reading it again
        await ApplyAsync(db, user, Want(null, first, T0.AddHours(4)));
        Assert.Equal([first], await WantedAsync(db, user));

        await db.Progress.DeleteAsync(user, last, LibraryAccess.All, Ct);
        Assert.Equal([first, series.SeriesId], await WantedAsync(db, user));
    }

    [Fact]
    public async Task A_series_set_aside_stays_out_of_both_lists_until_it_is_read_again()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var begun = await db.AddSeriesAsync(library, "Begun", 10, "1", "2");
        var next = await db.AddSeriesAsync(library, "Next", 10, "1", "2");
        var user = (await db.AddUserAsync()).Id;
        await ReadAsync(db, user, begun.BooksAdded[0], 4, T0);
        await ReadAsync(db, user, next.BooksAdded[0], 10, T0);

        async Task<(int Reading, int Deck, int KomgaDeck)> ListsAsync() => (
            (await db.Books.InProgressAsync(user, LibraryAccess.All, PageRequest.Of(0, 20), cancellationToken: Ct)).Content.Count,
            (await db.Books.OnDeckAsync(user, LibraryAccess.All, PageRequest.Of(0, 20), withSetAside: false, cancellationToken: Ct)).Content.Count,
            (await db.Books.OnDeckAsync(user, LibraryAccess.All, PageRequest.Of(0, 20), cancellationToken: Ct)).Content.Count);

        Assert.Equal((1, 1, 1), await ListsAsync());
        await db.Marks.ApplyAsync(user, [Aside(begun.SeriesId, T0.AddMinutes(1)), Aside(next.SeriesId, T0.AddMinutes(1))], LibraryAccess.All, Ct);
        Assert.Equal((0, 0, 1), await ListsAsync());
        Assert.Equal(2, (await db.Marks.ListAsync(user, LibraryAccess.All, Ct)).Count(mark => mark.Kind == ReadingMarkKind.SetAside));

        await ReadAsync(db, user, begun.BooksAdded[0], 5, T0.AddMinutes(2));
        await ApplyAsync(db, user, Aside(next.SeriesId, T0.AddMinutes(2), set: false));
        Assert.Equal((1, 1, 1), await ListsAsync());
        Assert.Empty(await db.Marks.ListAsync(user, LibraryAccess.All, Ct));
    }

    [Fact]
    public async Task The_history_has_an_entry_for_each_time_a_book_was_read()
    {
        await using var db = await TestDatabase.CreateAsync();
        var books = (await db.AddSeriesAsync(await db.AddLibraryAsync(), "S", 10, "1", "2", "3")).BooksAdded;
        var user = (await db.AddUserAsync()).Id;
        await ReadAsync(db, user, books[0], 2, T0);
        await ReadAsync(db, user, books[0], 5, T0.AddMinutes(20));
        await ReadAsync(db, user, books[1], 3, T0.AddMinutes(30));
        // the next evening: a new entry from where they were, to the end
        await ReadAsync(db, user, books[0], 6, T0.AddDays(1));
        await ReadAsync(db, user, books[0], 10, T0.AddDays(1).AddMinutes(9));
        // an older page of another device changes nothing
        await ReadAsync(db, user, books[0], 3, T0.AddMinutes(25));
        // marked as read by hand is no reading, an app that finished offline is
        await db.Progress.UpdateAsync(user, books[2], new ReadProgressUpdate(null, true), LibraryAccess.All, Ct);
        await db.Progress.ApplyBatchAsync(user, [new ReadProgressBatchItem(books[1], null, true, T0.AddDays(2), DeviceId: "phone", DeviceName: "Phone")], LibraryAccess.All, Ct);

        var list = await db.History.ListAsync(user, LibraryAccess.All, PageRequest.Of(0, 20), Ct);
        Assert.Equal([
            (books[1], T0.AddDays(2), T0.AddDays(2), 3, 10, true),
            (books[0], T0.AddDays(1), T0.AddDays(1).AddMinutes(9), 5, 10, true),
            (books[1], T0.AddMinutes(30), T0.AddMinutes(30), 1, 3, false),
            (books[0], T0, T0.AddMinutes(20), 1, 5, false),
        ], list.Content.Select(entry => (entry.Book.Id, entry.Started, entry.Ended, entry.FromPage, entry.ToPage, entry.Completed)));
        Assert.Empty((await db.History.ListAsync(user, LibraryAccess.Only([]), PageRequest.Of(0, 20), Ct)).Content);

        var other = (await db.AddUserAsync("other@example.com")).Id;
        Assert.Equal(0, await db.History.DeleteAsync(other, list.Content[0].Id, Ct));
        Assert.Equal(1, await db.History.DeleteAsync(user, list.Content[0].Id, Ct));
        Assert.Equal(3, await db.History.DeleteAsync(user, null, Ct));
        Assert.NotNull(await db.Progress.GetAsync(user, books[0], LibraryAccess.All, Ct));
    }
}
