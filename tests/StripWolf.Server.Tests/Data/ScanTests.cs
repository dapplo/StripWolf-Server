using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Tests.Data;

public sealed class ScanTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    [Fact]
    public async Task Scan_creates_series_and_books_in_natural_order()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var result = await db.AddSeriesAsync(library, "Asterix", 12, "Asterix 10", "Asterix 2", "Asterix 1");
        Assert.True(result.SeriesCreated);
        Assert.Equal(3, result.BooksAdded.Count);

        var series = await db.Series.GetAsync(result.SeriesId, "u", LibraryAccess.All, Ct);
        Assert.NotNull(series);
        Assert.Equal("Asterix", series.Metadata.Title);
        Assert.Equal(3, series.BooksCount);
        Assert.Equal(3, series.BooksUnreadCount);

        var books = await db.Books.OfSeriesAsync(result.SeriesId, null, "u", LibraryAccess.All, PageRequest.Of(0, 20), Ct);
        Assert.Equal(["Asterix 1", "Asterix 2", "Asterix 10"], books.Content.Select(b => b.Name));
        Assert.Equal([1, 2, 3], books.Content.Select(b => b.Number));
        Assert.Equal(["1", "2", "3"], books.Content.Select(b => b.Metadata.Number));
        Assert.Equal([1f, 2f, 3f], books.Content.Select(b => b.Metadata.NumberSort));
        Assert.All(books.Content, b =>
        {
            Assert.Equal("READY", b.Media.Status);
            Assert.Equal(12, b.Media.PagesCount);
            Assert.Equal("DIVINA", b.Media.MediaProfile);
            Assert.Equal("Asterix", b.SeriesTitle);
        });
    }

    [Fact]
    public async Task Rescan_detects_changes_deletions_and_restores()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var first = await db.AddSeriesAsync(library, "S", 5, "1", "2", "3");
        var url = library.Root + "/S";
        var t = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        // unchanged rescan does nothing: not even a change log row or a new modification date
        var cursor = await db.Sync.CurrentCursorAsync(Ct);
        var before = await db.Series.GetAsync(first.SeriesId, "u", LibraryAccess.All, Ct);
        db.Clock.Now += TimeSpan.FromMinutes(5);
        var same = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(url, "S", t),
            [new($"{url}/1.cbz", "1", 1001, t), new($"{url}/2.cbz", "2", 1001, t), new($"{url}/3.cbz", "3", 1001, t)], Ct);
        Assert.Equal(cursor, await db.Sync.CurrentCursorAsync(Ct));
        Assert.Equal(before!.LastModified, (await db.Series.GetAsync(first.SeriesId, "u", LibraryAccess.All, Ct))!.LastModified);
        Assert.False(same.SeriesCreated);
        Assert.Empty(same.BooksAdded);
        Assert.Empty(same.BooksChanged);
        Assert.Empty(same.BooksDeleted);

        // book 2 changed, book 3 gone
        var changed = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(url, "S", t),
            [new($"{url}/1.cbz", "1", 1001, t), new($"{url}/2.cbz", "2", 9999, t)], Ct);
        var ids = first.BooksAdded;
        Assert.Single(changed.BooksChanged);
        Assert.Single(changed.BooksDeleted);
        var outdated = await db.Books.GetAsync(changed.BooksChanged[0], "u", LibraryAccess.All, Ct);
        Assert.Equal("OUTDATED", outdated!.Media.Status);
        Assert.Contains(changed.BooksChanged[0], await db.Scan.ListBooksToAnalyzeAsync(library.Id, cancellationToken: Ct));
        var deletedId = changed.BooksDeleted[0];
        var deleted = await db.Books.GetAsync(deletedId, "u", LibraryAccess.All, Ct);
        Assert.True(deleted!.Deleted);
        Assert.Equal(2, (await db.Series.GetAsync(first.SeriesId, "u", LibraryAccess.All, Ct))!.BooksCount);

        // it comes back: same id, restored
        var back = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(url, "S", t),
            [new($"{url}/1.cbz", "1", 1001, t), new($"{url}/2.cbz", "2", 9999, t), new($"{url}/3.cbz", "3", 1001, t)], Ct);
        Assert.Equal([deletedId], back.BooksRestored);
        Assert.Contains(deletedId, ids);
        Assert.False((await db.Books.GetAsync(deletedId, "u", LibraryAccess.All, Ct))!.Deleted);
        Assert.Equal(3, (await db.Series.GetAsync(first.SeriesId, "u", LibraryAccess.All, Ct))!.BooksCount);
    }

    [Fact]
    public async Task A_renamed_or_moved_file_keeps_its_book()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var first = await db.AddSeriesAsync(library, "S", 5, "1", "2");
        var ids = await db.BookIdsAsync(first.SeriesId);
        var url = library.Root + "/S";
        var t = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var gone = new HashSet<string>(StringComparer.Ordinal);
        bool FileGone(string path) => gone.Contains(path);

        // renamed in its folder: 1.cbz is now One.cbz (same size and time)
        gone.Add($"{url}/1.cbz");
        var renamed = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(url, "S", t),
            [new($"{url}/One.cbz", "One", 1001, t), new($"{url}/2.cbz", "2", 1001, t)], Ct, FileGone);
        Assert.Empty(renamed.BooksAdded);
        Assert.Empty(renamed.BooksDeleted);
        Assert.Equal([ids[0]], renamed.BooksMoved);
        var book = await db.Books.GetAsync(ids[0], "u", LibraryAccess.All, Ct);
        Assert.Equal(("One", $"{url}/One.cbz", "READY", false), (book!.Name, book.Url, book.Media.Status, book.Deleted));

        // moved to another series after its old folder was scanned (soft-deleted there): restored in the new one
        gone.Add($"{url}/2.cbz");
        var left = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(url, "S", t), [new($"{url}/One.cbz", "One", 1001, t)], Ct, FileGone);
        Assert.Equal([ids[1]], left.BooksDeleted);
        var other = library.Root + "/T";
        var moved = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(other, "T", t), [new($"{other}/2.cbz", "2", 1001, t)], Ct, FileGone);
        Assert.Empty(moved.BooksAdded);
        Assert.Equal([ids[1]], moved.BooksRestored);
        book = await db.Books.GetAsync(ids[1], "u", LibraryAccess.All, Ct);
        Assert.Equal((moved.SeriesId, $"{other}/2.cbz", false), (book!.SeriesId, book.Url, book.Deleted));
        Assert.Equal(1, (await db.Series.GetAsync(first.SeriesId, "u", LibraryAccess.All, Ct))!.BooksCount);

        // a copy (the original is still there) and a file of another size are new books
        var copied = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(other, "T", t),
            [new($"{other}/2.cbz", "2", 1001, t), new($"{other}/One copy.cbz", "One copy", 1001, t), new($"{other}/3.cbz", "3", 4242, t)], Ct, FileGone);
        Assert.Equal(2, copied.BooksAdded.Count);
        Assert.Empty(copied.BooksMoved!);

        // without the callback (the default) nothing is matched
        gone.Add($"{url}/One.cbz");
        var plain = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(url, "S", t), [new($"{url}/Uno.cbz", "Uno", 1001, t)], Ct);
        Assert.Single(plain.BooksAdded);
        Assert.Equal([ids[0]], plain.BooksDeleted);
    }

    private static readonly DateTime T0 = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static List<ScannedBook> Books(string url, params string[] names) =>
        names.Select(name => new ScannedBook($"{url}/{name}.cbz", name, 1000 + name.Length, T0)).ToList();

    private static async Task<IReadOnlyList<string>> LabelsAsync(TestDatabase db, string seriesId) =>
        (await db.Series.GetAsync(seriesId, "u", LibraryAccess.All, Ct))!.Metadata.SharingLabels;

    [Fact]
    public async Task A_renamed_series_folder_keeps_its_series_labels_and_collections()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var first = await db.AddSeriesAsync(library, "Asterix (ic) 1-3", 5, "1", "22", "333");
        await db.Scan.ApplySeriesMetadataAsync(first.SeriesId, new SeriesMetadataInput { SharingLabels = ["kids"] }, Ct);
        var collection = await db.Collections.CreateAsync(new CollectionCreation { Name = "Favourites", SeriesIds = [first.SeriesId] }, Ct);
        var oldUrl = library.Root + "/Asterix (ic) 1-3";
        var newUrl = library.Root + "/Asterix (c) 1-4";
        var gone = new HashSet<string>(Books(oldUrl, "1", "22", "333").Select(book => book.Url), StringComparer.Ordinal);

        // the new folder is scanned before the old one is noticed (the series still has live books with missing files)
        var renamed = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(newUrl, "Asterix (c) 1-4", T0), Books(newUrl, "1", "22", "333"), Ct,
            gone.Contains);
        Assert.Equal(first.SeriesId, renamed.SeriesId);
        Assert.False(renamed.SeriesCreated);
        Assert.Empty(renamed.BooksAdded);
        Assert.Equal(3, renamed.BooksMoved!.Count);
        var series = await db.Series.GetAsync(first.SeriesId, "u", LibraryAccess.All, Ct);
        Assert.Equal((newUrl, "Asterix (c) 1-4", false, 3), (series!.Url, series.Name, series.Deleted, series.BooksCount));
        Assert.Equal(["kids"], series.Metadata.SharingLabels);
        Assert.Equal([first.SeriesId], (await db.Collections.GetAsync(collection.Id, LibraryAccess.All, Ct))!.SeriesIds);
        // the old path is gone from the library: a full scan's diff does not delete the series
        Assert.Empty(await db.Scan.SoftDeleteMissingSeriesAsync(library.Id, [newUrl], Ct));
    }

    [Fact]
    public async Task A_series_moved_to_another_library_follows_its_books_when_that_library_is_mounted()
    {
        await using var db = await TestDatabase.CreateAsync();
        var from = await db.AddLibraryAsync("Neu");
        var to = await db.AddLibraryAsync("Deutsch");
        var first = await db.AddSeriesAsync(from, "Yakari", 5, "1", "22");
        await db.Scan.ApplySeriesMetadataAsync(first.SeriesId, new SeriesMetadataInput { SharingLabels = ["kids"] }, Ct);
        var ids = await db.BookIdsAsync(first.SeriesId);
        var user = await db.AddUserAsync();
        await db.Progress.UpdateAsync(user.Id, ids[0], new ReadProgressUpdate(3, null), LibraryAccess.All, Ct);
        await db.Scan.SoftDeleteMissingSeriesAsync(from.Id, [], Ct);
        var url = to.Root + "/Yakari";
        bool Gone(string path) => path.StartsWith(from.Root + "/", StringComparison.Ordinal);

        // the old library's root is not there (unmounted): its books are not taken
        var unmounted = await db.Scan.ScanSeriesAsync(to.Id, new ScannedSeries(url, "Yakari", T0), Books(url, "1", "22"), Ct, Gone, _ => false);
        Assert.True(unmounted.SeriesCreated);
        Assert.Equal(2, unmounted.BooksAdded.Count);
        await db.Scan.SoftDeleteSeriesAsync([unmounted.SeriesId], Ct);
        await db.Scan.EmptyTrashAsync(to.Id, Ct);

        var moved = await db.Scan.ScanSeriesAsync(to.Id, new ScannedSeries(url, "Yakari", T0), Books(url, "1", "22"), Ct, Gone, _ => true);
        Assert.Equal(first.SeriesId, moved.SeriesId);
        Assert.Empty(moved.BooksAdded);
        Assert.Equal(ids.Order(StringComparer.Ordinal), moved.BooksRestored.Order(StringComparer.Ordinal));
        var series = await db.Series.GetAsync(first.SeriesId, "u", LibraryAccess.All, Ct);
        Assert.Equal((to.Id, url, false, 2), (series!.LibraryId, series.Url, series.Deleted, series.BooksCount));
        Assert.Equal(["kids"], series.Metadata.SharingLabels);
        var book = await db.Books.GetAsync(ids[0], user.Id, LibraryAccess.All, Ct);
        Assert.Equal((to.Id, 3), (book!.LibraryId, book.ReadProgress!.Page));
        // emptying the old library's trash leaves the moved series alone
        await db.Scan.EmptyTrashAsync(from.Id, Ct);
        Assert.NotNull(await db.Series.GetAsync(first.SeriesId, "u", LibraryAccess.All, Ct));
    }

    [Fact]
    public async Task Labels_follow_books_into_splits_and_merges()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var whole = await db.AddSeriesAsync(library, "Spirou", 5, "1", "22", "333", "4444");
        await db.Scan.ApplySeriesMetadataAsync(whole.SeriesId, new SeriesMetadataInput { SharingLabels = ["kids"] }, Ct);
        var other = await db.AddSeriesAsync(library, "Fantasio", 5, "55555");
        await db.Scan.ApplySeriesMetadataAsync(other.SeriesId, new SeriesMetadataInput { SharingLabels = ["family"] }, Ct);
        // what a user marked goes the same way
        var user = (await db.AddUserAsync()).Id;
        await db.Marks.ApplyAsync(user, [new ReadingMarkChange(ReadingMarkKind.WantToRead, other.SeriesId, null, true, T0)], LibraryAccess.All, Ct);
        var url = library.Root + "/Spirou";
        var gone = new HashSet<string>(StringComparer.Ordinal);

        // split: 333 and 4444 go to a new folder, the old series keeps 1 and 22 and its id
        gone.UnionWith([$"{url}/333.cbz", $"{url}/4444.cbz"]);
        var split = library.Root + "/Spirou Spezial";
        var half = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(split, "Spirou Spezial", T0), Books(split, "333", "4444"), Ct, gone.Contains);
        Assert.True(half.SeriesCreated);
        Assert.Equal(["kids"], await LabelsAsync(db, half.SeriesId));
        await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(url, "Spirou", T0), Books(url, "1", "22"), Ct, gone.Contains);
        Assert.Equal(["kids"], await LabelsAsync(db, whole.SeriesId));

        // merge: Fantasio's only book goes into the split folder, Fantasio is left empty and hands its label over
        var fantasio = library.Root + "/Fantasio";
        gone.Add($"{fantasio}/55555.cbz");
        await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(split, "Spirou Spezial", T0), Books(split, "333", "4444", "55555"), Ct, gone.Contains);
        Assert.Contains(await db.Marks.ListAsync(user, LibraryAccess.All, Ct), mark => mark.SeriesId == half.SeriesId);
        Assert.Equal(["family", "kids"], (await LabelsAsync(db, half.SeriesId)).Order(StringComparer.Ordinal));

        // a new book among moved ones: a new series without labels, as before
        gone.Add($"{url}/1.cbz");
        var mixed = library.Root + "/Mixed";
        var fresh = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(mixed, "Mixed", T0),
            [.. Books(mixed, "1"), new ScannedBook($"{mixed}/new.cbz", "new", 7777, T0)], Ct, gone.Contains);
        Assert.True(fresh.SeriesCreated);
        Assert.Empty(await LabelsAsync(db, fresh.SeriesId));
    }

    [Fact]
    public async Task A_trashed_book_takes_over_a_new_copy_with_the_same_hash()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var old = await db.AddSeriesAsync(library, "Old", 5, "1");
        await db.Scan.ApplySeriesMetadataAsync(old.SeriesId, new SeriesMetadataInput { SharingLabels = ["kids"] }, Ct);
        var oldBook = old.BooksAdded[0];
        await db.Scan.ApplyFileHashAsync(oldBook, "abc", Ct);
        var user = await db.AddUserAsync();
        await db.Progress.UpdateAsync(user.Id, oldBook, new ReadProgressUpdate(4, null), LibraryAccess.All, Ct);

        // copied elsewhere with a new file time, then the original deleted
        var url = library.Root + "/New";
        var copy = await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(url, "New", T0), [new ScannedBook($"{url}/1.cbz", "1", 1001, T0.AddDays(3))], Ct);
        var newBook = copy.BooksAdded[0];
        await db.Scan.ApplyFileHashAsync(newBook, "abc", Ct);
        // the original still exists: nothing is taken over
        Assert.Null(await db.Scan.TakeOverTrashedTwinAsync(newBook, Ct));

        await db.Scan.SoftDeleteMissingSeriesAsync(library.Id, [url], Ct);
        var takeOver = await db.Scan.TakeOverTrashedTwinAsync(newBook, Ct);
        Assert.Equal(oldBook, takeOver!.KeptBookId);
        Assert.Null(await db.Books.GetAsync(newBook, user.Id, LibraryAccess.All, Ct));
        var book = await db.Books.GetAsync(oldBook, user.Id, LibraryAccess.All, Ct);
        Assert.Equal((copy.SeriesId, $"{url}/1.cbz", false, 4), (book!.SeriesId, book.Url, book.Deleted, book.ReadProgress!.Page));
        Assert.Equal(["kids"], await LabelsAsync(db, copy.SeriesId));
        Assert.Equal(1, (await db.Series.GetAsync(copy.SeriesId, "u", LibraryAccess.All, Ct))!.BooksCount);
    }

    [Fact]
    public async Task A_new_copy_with_state_of_its_own_is_not_taken_over()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var old = await db.AddSeriesAsync(library, "Old", 5, "1");
        await db.Scan.ApplyFileHashAsync(old.BooksAdded[0], "abc", Ct);
        var copy = await db.AddSeriesAsync(library, "New", 5, "2");
        await db.Scan.ApplyFileHashAsync(copy.BooksAdded[0], "abc", Ct);
        var user = await db.AddUserAsync();
        await db.Progress.UpdateAsync(user.Id, copy.BooksAdded[0], new ReadProgressUpdate(1, null), LibraryAccess.All, Ct);
        await db.Scan.SoftDeleteSeriesAsync([old.SeriesId], Ct);
        Assert.Null(await db.Scan.TakeOverTrashedTwinAsync(copy.BooksAdded[0], Ct));
    }

    [Fact]
    public async Task Missing_series_are_soft_deleted_and_trash_is_emptied()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var keep = await db.AddSeriesAsync(library, "Keep", 3, "1");
        var gone = await db.AddSeriesAsync(library, "Gone", 3, "1", "2");
        await db.Thumbnails.AddAsync(ThumbnailOwner.Book, gone.BooksAdded[0], new NewThumbnail(ThumbnailType.Generated, "t1.jpg", "image/jpeg", 10, 1, 1), cancellationToken: Ct);

        var deleted = await db.Scan.SoftDeleteMissingSeriesAsync(library.Id, [library.Root + "/Keep"], Ct);
        Assert.Equal([gone.SeriesId], deleted);
        var series = await db.Series.GetAsync(gone.SeriesId, "u", LibraryAccess.All, Ct);
        Assert.True(series!.Deleted);
        Assert.All(await db.Books.GetManyAsync(gone.BooksAdded, "u", LibraryAccess.All, Ct), b => Assert.True(b.Deleted));

        var files = await db.Scan.EmptyTrashAsync(library.Id, Ct);
        Assert.Equal(["t1.jpg"], files);
        Assert.Null(await db.Series.GetAsync(gone.SeriesId, "u", LibraryAccess.All, Ct));
        Assert.NotNull(await db.Series.GetAsync(keep.SeriesId, "u", LibraryAccess.All, Ct));
        Assert.Equal(0L, await db.Database.ReadAsync(s => s.Command("SELECT COUNT(*) FROM thumbnail").ScalarLong(), Ct));
    }

    [Fact]
    public async Task Imported_numbers_survive_renumbering_and_locks_are_honored()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var result = await db.AddSeriesAsync(library, "S", 5, "b", "c");
        var ids = await db.BookIdsAsync(result.SeriesId);
        Assert.True(await db.Scan.ApplyBookMetadataAsync(ids[1], new BookMetadataInput { Number = "7", NumberSort = 7, Title = "Seven" }, Ct));

        // a new book sorts first: positions shift, the imported number stays
        var url = library.Root + "/S";
        var t = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await db.Scan.ScanSeriesAsync(library.Id, new ScannedSeries(url, "S", t),
            [new($"{url}/a.cbz", "a", 1001, t), new($"{url}/b.cbz", "b", 1001, t), new($"{url}/c.cbz", "c", 1001, t)], Ct);
        var books = (await db.Books.OfSeriesAsync(result.SeriesId, null, "u", LibraryAccess.All, PageRequest.Of(0, 20, SortOrder.Asc("name")), Ct)).Content;
        Assert.Equal(["a", "b", "c"], books.Select(b => b.Name));
        Assert.Equal([1, 2, 3], books.Select(b => b.Number));
        Assert.Equal(["1", "2", "7"], books.Select(b => b.Metadata.Number));
        Assert.Equal("Seven", books[2].Metadata.Title);

        // a locked title is not overwritten by the file
        await db.Metadata.PatchBookAsync(ids[0], new BookMetadataUpdate { Title = "Manual", TitleLock = true }, LibraryAccess.All, Ct);
        await db.Scan.ApplyBookMetadataAsync(ids[0], new BookMetadataInput { Title = "From file" }, Ct);
        Assert.Equal("Manual", (await db.Books.GetAsync(ids[0], "u", LibraryAccess.All, Ct))!.Metadata.Title);

        // series metadata: applied unless locked
        await db.Scan.ApplySeriesMetadataAsync(result.SeriesId, new SeriesMetadataInput { Publisher = "Dargaud", Genres = ["Humor"], Status = SeriesStatus.Ended }, Ct);
        await db.Metadata.PatchSeriesAsync(result.SeriesId, new SeriesMetadataUpdate { Publisher = "Egmont", PublisherLock = true }, LibraryAccess.All, Ct);
        await db.Scan.ApplySeriesMetadataAsync(result.SeriesId, new SeriesMetadataInput { Publisher = "Other" }, Ct);
        var series = await db.Series.GetAsync(result.SeriesId, "u", LibraryAccess.All, Ct);
        Assert.Equal("Egmont", series!.Metadata.Publisher);
        Assert.Equal(["Humor"], series.Metadata.Genres);
        Assert.Equal("ENDED", series.Metadata.Status);
    }

    [Fact]
    public async Task Book_metadata_aggregates_into_the_series()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var result = await db.AddSeriesAsync(library, "S", 5, "1", "2");
        var ids = await db.BookIdsAsync(result.SeriesId);
        await db.Scan.ApplyBookMetadataAsync(ids[0], new BookMetadataInput
        {
            ReleaseDate = new DateOnly(2001, 3, 4),
            Authors = [new Author("Goscinny", "writer")],
            Tags = ["gaul"],
            Summary = "First",
        }, Ct);
        await db.Scan.ApplyBookMetadataAsync(ids[1], new BookMetadataInput
        {
            ReleaseDate = new DateOnly(2003, 1, 1),
            Authors = [new Author("Uderzo", "penciller"), new Author("Goscinny", "writer")],
            Tags = ["roman"],
        }, Ct);
        var series = await db.Series.GetAsync(result.SeriesId, "u", LibraryAccess.All, Ct);
        var aggregation = series!.BooksMetadata;
        Assert.Equal(new DateOnly(2001, 3, 4), aggregation.ReleaseDate);
        Assert.Equal(["gaul", "roman"], aggregation.Tags);
        Assert.Equal(2, aggregation.Authors.Count);
        Assert.Contains(new Author("Uderzo", "penciller"), aggregation.Authors);
        Assert.Equal("First", aggregation.Summary);
        Assert.Equal("1", aggregation.SummaryNumber);
    }
}
