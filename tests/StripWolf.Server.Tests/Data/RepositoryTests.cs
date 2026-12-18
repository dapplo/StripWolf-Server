using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Tests.Data;

/// <summary>Libraries, users and API keys, collections and read lists, metadata patches, referential data and thumbnails</summary>
public sealed class RepositoryTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    [Fact]
    public async Task Libraries_crud()
    {
        await using var db = await TestDatabase.CreateAsync();
        var created = await db.Libraries.CreateAsync(new LibraryCreation { Name = "Comics", Root = "/c", ScanInterval = ScanInterval.Daily, SeriesCover = SeriesCover.Last }, Ct);
        Assert.Equal(ScanInterval.Daily, created.ScanInterval);
        Assert.Equal(SeriesCover.Last, created.SeriesCover);
        Assert.False(created.Unavailable);

        var updated = await db.Libraries.UpdateAsync(created.Id, new LibraryUpdate
        {
            Name = "Renamed",
            ScanDirectoryExclusions = new Optional<IReadOnlyList<string>?>(["#recycle"]),
            OneshotsDirectory = "_oneshots",
        }, Ct);
        Assert.Equal("Renamed", updated!.Name);
        Assert.Equal(["#recycle"], updated.ScanDirectoryExclusions);
        Assert.Equal("_oneshots", updated.OneshotsDirectory);
        Assert.Equal(ScanInterval.Daily, updated.ScanInterval);

        // explicit null clears, absent keeps
        updated = await db.Libraries.UpdateAsync(created.Id, new LibraryUpdate { OneshotsDirectory = null }, Ct);
        Assert.Null(updated!.OneshotsDirectory);
        Assert.Equal(["#recycle"], updated.ScanDirectoryExclusions);

        Assert.True(await db.Libraries.SetUnavailableAsync(created.Id, true, Ct));
        Assert.True((await db.Libraries.GetAsync(created.Id, LibraryAccess.All, Ct))!.Unavailable);


        var series = await db.AddSeriesAsync(created, "S", 2, "1");
        await db.Thumbnails.AddAsync(ThumbnailOwner.Series, series.SeriesId, new NewThumbnail(ThumbnailType.UserUploaded, "s.jpg", "image/jpeg", 1, 1, 1), cancellationToken: Ct);
        var files = await db.Libraries.DeleteAsync(created.Id, Ct);
        Assert.Equal(["s.jpg"], files);
        Assert.Null(await db.Libraries.GetAsync(created.Id, LibraryAccess.All, Ct));
        Assert.Null(await db.Series.GetAsync(series.SeriesId, "u", LibraryAccess.All, Ct));
        Assert.Null(await db.Libraries.DeleteAsync(created.Id, Ct));
    }

    [Fact]
    public async Task Users_and_api_keys()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        Assert.Equal(0, await db.Users.CountAsync(Ct));
        var admin = await db.AddUserAsync("Admin@Example.com", admin: true);
        Assert.Contains(UserRoles.Admin, admin.Roles);
        Assert.True(admin.SharedAllLibraries);
        await Assert.ThrowsAsync<DataConflictException>(() => db.AddUserAsync("admin@example.com"));

        var found = await db.Users.FindByEmailAsync("ADMIN@example.com", Ct);
        Assert.NotNull(found);
        Assert.True(found.IsAdmin);
        Assert.Equal("pbkdf2-sha256$1$salt$hash", found.PasswordHash);

        var reader = await db.AddUserAsync("kid@example.com", libraries: [library.Id]);
        Assert.False(reader.SharedAllLibraries);
        Assert.Equal([library.Id], reader.SharedLibrariesIds);
        Assert.Null(reader.AgeRestriction);

        var updated = await db.Users.UpdateAsync(reader.Id, new UserUpdate
        {
            AgeRestriction = new AgeRestrictionUpdate(10, "ALLOW_ONLY"),
            LabelsExclude = new Optional<IReadOnlyList<string>?>(["mature"]),
        }, Ct);
        Assert.Equal(new AgeRestriction(10, "ALLOW_ONLY"), updated!.AgeRestriction);
        Assert.Equal(["mature"], updated.LabelsExclude);
        Assert.Equal([library.Id], updated.SharedLibrariesIds);
        var access = (await db.Users.GetAccessAsync(reader.Id, Ct))!;
        Assert.Equal(10, access.Restrictions.AgeRestriction);
        Assert.True(access.Restrictions.AgeAllowOnly);
        Assert.False(access.CanSeeLibrary("other"));

        updated = await db.Users.UpdateAsync(reader.Id, new UserUpdate { AgeRestriction = new Optional<AgeRestrictionUpdate?>(null) }, Ct);
        Assert.Null(updated!.AgeRestriction);
        var stampBefore = (await db.Users.GetRecordAsync(reader.Id, Ct))!.SecurityStamp;
        Assert.Equal(32, stampBefore.Length);
        Assert.True(await db.Users.UpdatePasswordAsync(reader.Id, "new-hash", Ct));
        var afterPassword = (await db.Users.GetRecordAsync(reader.Id, Ct))!;
        Assert.Equal("new-hash", afterPassword.PasswordHash);
        Assert.NotEqual(stampBefore, afterPassword.SecurityStamp);
        Assert.True(await db.Users.RotateSecurityStampAsync(reader.Id, Ct));
        Assert.NotEqual(afterPassword.SecurityStamp, (await db.Users.GetRecordAsync(reader.Id, Ct))!.SecurityStamp);
        Assert.False(await db.Users.RotateSecurityStampAsync("missing", Ct));

        // API keys: only the hash is stored, listing redacts, lookup by hash, per-user delete
        var key = await db.Users.CreateApiKeyAsync(reader.Id, "hash-1", "Tablet", Ct);
        Assert.Equal("", key.Key);
        await Assert.ThrowsAsync<DataConflictException>(() => db.Users.CreateApiKeyAsync(reader.Id, "hash-2", "Tablet", Ct));
        var keys = await db.Users.ListApiKeysAsync(reader.Id, Ct);
        Assert.Equal("******", Assert.Single(keys).Key);
        var match = await db.Users.FindByApiKeyHashAsync("hash-1", Ct);
        Assert.Equal((key.Id, reader.Id), (match!.KeyId, match.User.User.Id));
        Assert.Null(await db.Users.FindByApiKeyHashAsync("hash-x", Ct));
        await db.Users.TouchApiKeyAsync(key.Id, cancellationToken: Ct);
        Assert.False(await db.Users.DeleteApiKeyAsync(admin.Id, key.Id, Ct));
        Assert.True(await db.Users.DeleteApiKeyAsync(reader.Id, key.Id, Ct));
        Assert.Null(await db.Users.FindByApiKeyHashAsync("hash-1", Ct));

        // deleting a user removes their progress
        var series = await db.AddSeriesAsync(library, "S", 2, "1");
        await db.Progress.UpdateAsync(reader.Id, series.BooksAdded[0], new ReadProgressUpdate(1, null), LibraryAccess.All, Ct);
        Assert.True(await db.Users.DeleteAsync(reader.Id, Ct));
        Assert.Null(await db.Users.GetAsync(reader.Id, Ct));
        Assert.Equal(0L, await db.Database.ReadAsync(s => s.Command("SELECT COUNT(*) FROM read_progress").ScalarLong(), Ct));
        Assert.Single(await db.Users.ListAsync(Ct));
    }

    [Fact]
    public async Task Collections_and_read_lists()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var a = await db.AddSeriesAsync(library, "A", 2, "1", "2");
        var b = await db.AddSeriesAsync(library, "B", 2, "1");

        var collection = await db.Collections.CreateAsync(new CollectionCreation { Name = "Best", Ordered = true, SeriesIds = [b.SeriesId, a.SeriesId] }, Ct);
        Assert.Equal([b.SeriesId, a.SeriesId], collection.SeriesIds);
        await Assert.ThrowsAsync<DataConflictException>(() => db.Collections.CreateAsync(new CollectionCreation { Name = "best", SeriesIds = [a.SeriesId] }, Ct));
        Assert.True(await db.Collections.UpdateAsync(collection.Id, new CollectionUpdate("Better", null, [a.SeriesId]), Ct));
        var loaded = await db.Collections.GetAsync(collection.Id, LibraryAccess.All, Ct);
        Assert.Equal(("Better", true), (loaded!.Name, loaded.Ordered));
        Assert.Equal([a.SeriesId], loaded.SeriesIds);
        Assert.Single(await db.Collections.ListForSeriesAsync(a.SeriesId, LibraryAccess.All, Ct));
        Assert.Empty(await db.Collections.ListForSeriesAsync(b.SeriesId, LibraryAccess.All, Ct));
        var byName = await db.Collections.AddSeriesByNameAsync("Imported", b.SeriesId, Ct);
        Assert.Equal(byName, await db.Collections.AddSeriesByNameAsync("imported", a.SeriesId, Ct));
        Assert.Equal(2, (await db.Collections.GetAsync(byName, LibraryAccess.All, Ct))!.SeriesIds.Count);
        var search = await db.Collections.ListAsync(LibraryAccess.All, PageRequest.Of(0, 20), "bet", cancellationToken: Ct);
        Assert.Equal(["Better"], search.Content.Select(c => c.Name));
        Assert.NotNull(await db.Collections.DeleteAsync(collection.Id, Ct));
        Assert.Null(await db.Collections.GetAsync(collection.Id, LibraryAccess.All, Ct));

        var books = await db.BookIdsAsync(a.SeriesId);
        var list = await db.ReadLists.CreateAsync(new ReadListCreation { Name = "Arc", Summary = "s", BookIds = [books[1], books[0]] }, Ct);
        Assert.Equal([books[1], books[0]], list.BookIds);
        Assert.True(list.Ordered);
        Assert.True(await db.ReadLists.UpdateAsync(list.Id, new ReadListUpdate(null, null, null, false), Ct));
        Assert.False((await db.ReadLists.GetAsync(list.Id, LibraryAccess.All, Ct))!.Ordered);
        Assert.Single(await db.ReadLists.ListForBookAsync(books[0], LibraryAccess.All, Ct));
        var arc = await db.ReadLists.AddBookByNameAsync("Arc", b.BooksAdded[0], 1, Ct);
        Assert.Equal(list.Id, arc);
        Assert.Equal(3, (await db.ReadLists.GetAsync(list.Id, LibraryAccess.All, Ct))!.BookIds.Count);

        // a hard-deleted book leaves the list
        await db.Scan.SoftDeleteBooksAsync([books[0]], Ct);
        await db.Scan.EmptyTrashAsync(null, Ct);
        Assert.Equal(2, (await db.ReadLists.GetAsync(list.Id, LibraryAccess.All, Ct))!.BookIds.Count);
        Assert.NotNull(await db.ReadLists.DeleteAsync(list.Id, Ct));
        Assert.Null(await db.ReadLists.DeleteAsync(list.Id, Ct));
    }

    [Fact]
    public async Task Metadata_patches_follow_komga_semantics()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var series = await db.AddSeriesAsync(library, "S", 2, "1", "2");
        await db.Scan.ApplySeriesMetadataAsync(series.SeriesId, new SeriesMetadataInput { AgeRating = 12, Genres = ["A"], Language = "de" }, Ct);

        Assert.True(await db.Metadata.PatchSeriesAsync(series.SeriesId, new SeriesMetadataUpdate
        {
            Title = "New title",
            TitleSort = "Title, New",
            Status = SeriesStatus.Hiatus,
            ReadingDirection = ReadingDirection.Webtoon,
            Genres = new Optional<IReadOnlyList<string>?>(["B", "C"]),
            Links = new Optional<IReadOnlyList<WebLinkUpdate>?>([new WebLinkUpdate("Wiki", "https://example.com/s")]),
            AlternateTitles = new Optional<IReadOnlyList<AlternateTitleUpdate>?>([new AlternateTitleUpdate("en", "Other")]),
        }, LibraryAccess.All, Ct));
        var s = (await db.Series.GetAsync(series.SeriesId, "u", LibraryAccess.All, Ct))!.Metadata;
        Assert.Equal(("New title", "Title, New", "HIATUS", "WEBTOON"), (s.Title, s.TitleSort, s.Status, s.ReadingDirection));
        Assert.Equal(["B", "C"], s.Genres);
        Assert.Equal(12, s.AgeRating);
        Assert.Equal("de", s.Language);
        Assert.Equal([new WebLink("Wiki", "https://example.com/s")], s.Links);
        Assert.Equal([new AlternateTitle("en", "Other")], s.AlternateTitles);

        // explicit null clears nullable fields and lists, absent fields stay
        await db.Metadata.PatchSeriesAsync(series.SeriesId, new SeriesMetadataUpdate
        {
            AgeRating = new Optional<int?>(null),
            Genres = new Optional<IReadOnlyList<string>?>(null),
            ReadingDirection = new Optional<ReadingDirection?>(null),
        }, LibraryAccess.All, Ct);
        s = (await db.Series.GetAsync(series.SeriesId, "u", LibraryAccess.All, Ct))!.Metadata;
        Assert.Null(s.AgeRating);
        Assert.Empty(s.Genres);
        Assert.Equal("", s.ReadingDirection);
        Assert.Equal("New title", s.Title);

        await Assert.ThrowsAsync<ArgumentException>(() => db.Metadata.PatchSeriesAsync(series.SeriesId, new SeriesMetadataUpdate { Title = " " }, LibraryAccess.All, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => db.Metadata.PatchSeriesAsync(series.SeriesId, new SeriesMetadataUpdate { AgeRating = -1 }, LibraryAccess.All, Ct));
        Assert.False(await db.Metadata.PatchSeriesAsync("missing", new SeriesMetadataUpdate(), LibraryAccess.All, Ct));

        var book = (await db.BookIdsAsync(series.SeriesId))[0];
        Assert.True(await db.Metadata.PatchBookAsync(book, new BookMetadataUpdate
        {
            Title = "Book title",
            Number = "1a",
            NumberSort = 1.5f,
            ReleaseDate = (DateOnly?)new DateOnly(2020, 2, 29),
            Authors = new Optional<IReadOnlyList<AuthorUpdate>?>([new AuthorUpdate("Ann", "Writer")]),
            Tags = new Optional<IReadOnlyList<string>?>(["t"]),
            Isbn = "978-3-16-148410-0",
        }, LibraryAccess.All, Ct));
        var m = (await db.Books.GetAsync(book, "u", LibraryAccess.All, Ct))!.Metadata;
        Assert.Equal(("Book title", "1a", 1.5f), (m.Title, m.Number, m.NumberSort));
        Assert.Equal(new DateOnly(2020, 2, 29), m.ReleaseDate);
        Assert.Equal([new Author("Ann", "writer")], m.Authors);
        Assert.Equal("9783161484100", m.Isbn);
        // the patched number survives a renumbering
        await db.Scan.SortBooksAsync(series.SeriesId, Ct);
        Assert.Equal("1a", (await db.Books.GetAsync(book, "u", LibraryAccess.All, Ct))!.Metadata.Number);

        // a book's own reading direction: read from its file, edited and locked, cleared again
        Assert.Equal("", m.ReadingDirection);
        await db.Scan.ApplyBookMetadataAsync(book, new BookMetadataInput { ReadingDirection = ReadingDirection.RightToLeft }, Ct);
        Assert.Equal("RIGHT_TO_LEFT", (await db.Books.GetAsync(book, "u", LibraryAccess.All, Ct))!.Metadata.ReadingDirection);
        await db.Metadata.PatchBookAsync(book, new BookMetadataUpdate
        {
            ReadingDirection = new Optional<ReadingDirection?>(ReadingDirection.LeftToRight),
            ReadingDirectionLock = true,
        }, LibraryAccess.All, Ct);
        await db.Scan.ApplyBookMetadataAsync(book, new BookMetadataInput { ReadingDirection = ReadingDirection.RightToLeft }, Ct);
        m = (await db.Books.GetAsync(book, "u", LibraryAccess.All, Ct))!.Metadata;
        Assert.Equal(("LEFT_TO_RIGHT", true), (m.ReadingDirection, m.ReadingDirectionLock));
        await db.Metadata.PatchBookAsync(book, new BookMetadataUpdate { ReadingDirection = new Optional<ReadingDirection?>(null), ReadingDirectionLock = false }, LibraryAccess.All, Ct);
        m = (await db.Books.GetAsync(book, "u", LibraryAccess.All, Ct))!.Metadata;
        Assert.Equal(("", false), (m.ReadingDirection, m.ReadingDirectionLock));
        // an edit of other fields keeps it
        await db.Scan.ApplyBookMetadataAsync(book, new BookMetadataInput { ReadingDirection = ReadingDirection.Vertical }, Ct);
        await db.Metadata.PatchBookAsync(book, new BookMetadataUpdate { Title = "Book title" }, LibraryAccess.All, Ct);
        Assert.Equal("VERTICAL", (await db.Books.GetAsync(book, "u", LibraryAccess.All, Ct))!.Metadata.ReadingDirection);

        await Assert.ThrowsAsync<ArgumentException>(() => db.Metadata.PatchBookAsync(book, new BookMetadataUpdate { Isbn = "123" }, LibraryAccess.All, Ct));
        await db.Metadata.PatchBookAsync(book, new BookMetadataUpdate { ReleaseDate = new Optional<DateOnly?>(null) }, LibraryAccess.All, Ct);
        Assert.Null((await db.Books.GetAsync(book, "u", LibraryAccess.All, Ct))!.Metadata.ReleaseDate);
    }

    [Fact]
    public async Task Referential_data()
    {
        await using var db = await TestDatabase.CreateAsync();
        var comics = await db.AddLibraryAsync("Comics");
        var manga = await db.AddLibraryAsync("Manga");
        var a = await db.AddSeriesAsync(comics, "A", 2, "1");
        var b = await db.AddSeriesAsync(manga, "B", 2, "1");
        await db.Scan.ApplySeriesMetadataAsync(a.SeriesId, new SeriesMetadataInput { Genres = ["Humor", "Action"], Tags = ["t1"], Publisher = "P1", Language = "fr", AgeRating = 6, SharingLabels = ["kids"] }, Ct);
        await db.Scan.ApplySeriesMetadataAsync(b.SeriesId, new SeriesMetadataInput { Genres = ["Action"], Publisher = "P2", Language = "ja", AgeRating = 12 }, Ct);
        await db.Scan.ApplyBookMetadataAsync(a.BooksAdded[0], new BookMetadataInput { Tags = ["bt"], ReleaseDate = new DateOnly(1999, 1, 1), Authors = [new("Zed", "writer"), new("Amy", "colorist")] }, Ct);
        await db.Scan.ApplyBookMetadataAsync(b.BooksAdded[0], new BookMetadataInput { ReleaseDate = new DateOnly(2005, 1, 1), Authors = [new("Bob", "writer")] }, Ct);

        var none = ReferentialScope.None;
        var all = LibraryAccess.All;
        Assert.Equal(["Action", "Humor"], await db.Referential.GenresAsync(none, all, Ct));
        Assert.Equal(["Humor", "Action"], await db.Referential.GenresAsync(new ReferentialScope(LibraryId: comics.Id), all, Ct) is var g ? g.OrderDescending().ToList() : null);
        Assert.Equal(["kids"], await db.Referential.SharingLabelsAsync(none, all, Ct));
        Assert.Equal(["t1"], await db.Referential.SeriesTagsAsync(none, all, Ct));
        Assert.Equal(["bt"], await db.Referential.BookTagsAsync(none, all, Ct));
        Assert.Equal(["bt", "t1"], await db.Referential.TagsAsync(none, all, Ct));
        Assert.Equal(["P1", "P2"], await db.Referential.PublishersAsync(none, all, Ct));
        Assert.Equal(["fr", "ja"], await db.Referential.LanguagesAsync(none, all, Ct));
        Assert.Equal(["6", "12"], await db.Referential.AgeRatingsAsync(none, all, Ct));
        Assert.Equal(["2005", "1999"], await db.Referential.ReleaseYearsAsync(none, all, Ct));
        Assert.Equal(["Amy", "Bob", "Zed"], (await db.Referential.AuthorsAsync(null, null, none, all, Ct)).Select(x => x.Name));
        Assert.Equal(["Bob", "Zed"], (await db.Referential.AuthorsAsync(null, "writer", none, all, Ct)).Select(x => x.Name));
        Assert.Equal(["Zed"], (await db.Referential.AuthorsAsync("ze", null, none, all, Ct)).Select(x => x.Name));
        Assert.Equal(["Bob"], (await db.Referential.AuthorsAsync(null, null, new ReferentialScope(SeriesId: b.SeriesId), all, Ct)).Select(x => x.Name));
        Assert.Equal(["Amy", "Bob", "Zed"], await db.Referential.AuthorNamesAsync(null, all, Ct));
        Assert.Equal(["colorist", "writer"], await db.Referential.AuthorRolesAsync(all, Ct));
        Assert.Equal(["Action"], await db.Referential.GenresAsync(none, LibraryAccess.Only([manga.Id]), Ct));
    }

    [Fact]
    public async Task Thumbnails_and_series_covers()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var series = await db.AddSeriesAsync(library, "S", 2, "1", "2");
        var books = await db.BookIdsAsync(series.SeriesId);
        foreach (var (book, i) in books.Select((b, i) => (b, i)))
        {
            await db.Thumbnails.AddAsync(ThumbnailOwner.Book, book, new NewThumbnail(ThumbnailType.Generated, $"b{i}.jpg", "image/jpeg", 100, 300, 450), cancellationToken: Ct);
        }

        // regenerating replaces the old generated one
        var again = await db.Thumbnails.AddAsync(ThumbnailOwner.Book, books[0], new NewThumbnail(ThumbnailType.Generated, "b0-new.jpg", "image/jpeg", 100, 300, 450), cancellationToken: Ct);
        Assert.Equal(["b0.jpg"], again.RemovedFiles);
        var user = await db.Thumbnails.AddAsync(ThumbnailOwner.Book, books[0], new NewThumbnail(ThumbnailType.UserUploaded, "u.png", "image/png", 50, 10, 10), select: false, cancellationToken: Ct);
        Assert.False(user.Thumbnail.Selected);
        Assert.Equal(2, (await db.Thumbnails.ListAsync(ThumbnailOwner.Book, books[0], Ct)).Count);
        Assert.Equal("b0-new.jpg", (await db.Thumbnails.GetSelectedAsync(ThumbnailOwner.Book, books[0], Ct))!.FileName);
        Assert.True(await db.Thumbnails.SelectAsync(ThumbnailOwner.Book, books[0], user.Thumbnail.Id, Ct));
        Assert.Equal("u.png", (await db.Thumbnails.GetBookCoverAsync(books[0], LibraryAccess.All, Ct))!.FileName);
        // selecting another owner's thumbnail fails and keeps that owner's selection
        Assert.False(await db.Thumbnails.SelectAsync(ThumbnailOwner.Book, books[1], user.Thumbnail.Id, Ct));
        Assert.Equal("b1.jpg", (await db.Thumbnails.GetSelectedAsync(ThumbnailOwner.Book, books[1], Ct))!.FileName);
        Assert.Equal("u.png", await db.Thumbnails.DeleteAsync(ThumbnailOwner.Book, books[0], user.Thumbnail.Id, Ct));
        Assert.Equal("b0-new.jpg", (await db.Thumbnails.GetBookCoverAsync(books[0], LibraryAccess.All, Ct))!.FileName);

        // series cover: the first book by default, FIRST_UNREAD_OR_LAST follows the user's progress, an own thumbnail wins
        var reader = await db.AddUserAsync();
        Assert.Equal("b0-new.jpg", (await db.Thumbnails.GetSeriesCoverAsync(series.SeriesId, reader.Id, LibraryAccess.All, Ct))!.FileName);
        await db.Libraries.UpdateAsync(library.Id, new LibraryUpdate { SeriesCover = SeriesCover.FirstUnreadOrLast }, Ct);
        await db.Progress.UpdateAsync(reader.Id, books[0], new ReadProgressUpdate(null, true), LibraryAccess.All, Ct);
        Assert.Equal("b1.jpg", (await db.Thumbnails.GetSeriesCoverAsync(series.SeriesId, reader.Id, LibraryAccess.All, Ct))!.FileName);
        await db.Progress.MarkSeriesReadAsync(reader.Id, series.SeriesId, LibraryAccess.All, Ct);
        Assert.Equal("b1.jpg", (await db.Thumbnails.GetSeriesCoverAsync(series.SeriesId, reader.Id, LibraryAccess.All, Ct))!.FileName);
        await db.Libraries.UpdateAsync(library.Id, new LibraryUpdate { SeriesCover = SeriesCover.FirstUnreadOrFirst }, Ct);
        Assert.Equal("b0-new.jpg", (await db.Thumbnails.GetSeriesCoverAsync(series.SeriesId, reader.Id, LibraryAccess.All, Ct))!.FileName);
        await db.Thumbnails.AddAsync(ThumbnailOwner.Series, series.SeriesId, new NewThumbnail(ThumbnailType.UserUploaded, "series.png", "image/png", 1, 1, 1), cancellationToken: Ct);
        Assert.Equal("series.png", (await db.Thumbnails.GetSeriesCoverAsync(series.SeriesId, reader.Id, LibraryAccess.All, Ct))!.FileName);

        var covers = await db.Thumbnails.GetCoversAsync(ThumbnailOwner.Book, [books[0], books[1], "missing"], reader.Id, LibraryAccess.All, Ct);
        Assert.Equal(2, covers.Count);
        Assert.Equal("b1.jpg", covers[books[1]].FileName);
    }
}
