using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.Komga.Search;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Data;
using StripWolf.Server.Data.Repositories;

namespace StripWolf.Server.Tests.Data;

/// <summary>Library sharing and content restrictions cannot be bypassed by asking for an id directly</summary>
public sealed class AccessTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    [Fact]
    public async Task Hidden_library_is_unreachable_by_id()
    {
        await using var db = await TestDatabase.CreateAsync();
        var open = await db.AddLibraryAsync("Open");
        var secret = await db.AddLibraryAsync("Secret");
        var visible = await db.AddSeriesAsync(open, "Visible", 4, "1");
        var hidden = await db.AddSeriesAsync(secret, "Hidden", 4, "1", "2");
        var user = await db.AddUserAsync(libraries: [open.Id]);
        var access = UserRepository.ToAccess(user);
        var hiddenBook = hidden.BooksAdded[0];

        Assert.Single(await db.Libraries.ListAsync(access, Ct));
        Assert.Null(await db.Libraries.GetAsync(secret.Id, access, Ct));
        Assert.Null(await db.Series.GetAsync(hidden.SeriesId, user.Id, access, Ct));
        Assert.Null(await db.Series.GetLibraryIdAsync(hidden.SeriesId, access, Ct));
        Assert.Empty(await db.Series.GetManyAsync([hidden.SeriesId, "x"], user.Id, access, Ct));
        Assert.Null(await db.Books.GetAsync(hiddenBook, user.Id, access, Ct));
        Assert.Empty(await db.Books.GetManyAsync([hiddenBook], user.Id, access, Ct));
        Assert.Null(await db.Books.GetFileInfoAsync(hiddenBook, access, Ct));
        Assert.Null(await db.Books.GetPagesAsync(hiddenBook, access, Ct));
        Assert.Null(await db.Books.GetPageInfosAsync(hiddenBook, access, Ct));
        Assert.Null(await db.Books.SiblingInSeriesAsync(hidden.BooksAdded[0], true, user.Id, access, Ct));
        Assert.Empty((await db.Books.OfSeriesAsync(hidden.SeriesId, null, user.Id, access, PageRequest.Of(0, 20), Ct)).Content);
        Assert.Null(await db.Thumbnails.GetBookCoverAsync(hiddenBook, access, Ct));
        Assert.Null(await db.Thumbnails.GetSeriesCoverAsync(hidden.SeriesId, user.Id, access, Ct));

        // explicitly asking for the hidden library in a search still yields nothing
        var search = new SearchRequest(new StringCondition(SearchField.LibraryId, SearchOperator.Is, secret.Id), null);
        Assert.Empty((await db.Series.SearchAsync(search, user.Id, access, PageRequest.Of(0, 20), Ct)).Content);
        Assert.Empty((await db.Books.SearchAsync(search, user.Id, access, PageRequest.Of(0, 20), Ct)).Content);
        Assert.Empty((await db.Books.OnDeckAsync(user.Id, access, PageRequest.Of(0, 20), [secret.Id], Ct)).Content);
        var all = await db.Series.SearchAsync(SearchRequest.Empty, user.Id, access, PageRequest.Of(0, 20), Ct);
        Assert.Equal([visible.SeriesId], all.Content.Select(s => s.Id));

        // writes are refused too
        Assert.Equal(ReadProgressOutcome.NotFound, (await db.Progress.UpdateAsync(user.Id, hiddenBook, new ReadProgressUpdate(1, null), access, Ct)).Outcome);
        Assert.False(await db.Progress.MarkSeriesReadAsync(user.Id, hidden.SeriesId, access, Ct));
        Assert.False(await db.Progress.DeleteAsync(user.Id, hiddenBook, access, Ct));
        Assert.False(await db.Metadata.PatchSeriesAsync(hidden.SeriesId, new SeriesMetadataUpdateDto { Title = "x" }, access, Ct));
        Assert.False(await db.Metadata.PatchBookAsync(hiddenBook, new BookMetadataUpdateDto { Title = "x" }, access, Ct));
        var batch = await db.Progress.ApplyBatchAsync(user.Id, [new ReadProgressBatchItemDto(hiddenBook, 1, null, DateTime.UtcNow)], access, Ct);
        Assert.Equal(ReadProgressBatchStatus.NotFound, batch.Results[0].Status);

        // referential data does not leak
        await db.Scan.ApplySeriesMetadataAsync(hidden.SeriesId, new SeriesMetadataInput { Genres = ["Secret genre"], Publisher = "Secret Press" }, Ct);
        Assert.DoesNotContain("Secret genre", await db.Referential.GenresAsync(ReferentialScope.None, access, Ct));
        Assert.DoesNotContain("Secret Press", await db.Referential.PublishersAsync(ReferentialScope.None, access, Ct));
        Assert.Contains("Secret genre", await db.Referential.GenresAsync(ReferentialScope.None, LibraryAccess.All, Ct));

        // an empty share list sees nothing
        var none = LibraryAccess.Only([]);
        Assert.Empty((await db.Series.SearchAsync(SearchRequest.Empty, user.Id, none, PageRequest.Of(0, 20), Ct)).Content);
        Assert.Empty(await db.Libraries.ListAsync(none, Ct));
    }

    [Fact]
    public async Task Narrowing_cannot_widen_access()
    {
        await using var db = await TestDatabase.CreateAsync();
        var a = await db.AddLibraryAsync("A");
        var b = await db.AddLibraryAsync("B");
        var access = LibraryAccess.Only([a.Id]);
        var narrowed = access.Narrow([b.Id]);
        Assert.False(narrowed.CanSeeLibrary(b.Id));
        Assert.False(narrowed.CanSeeLibrary(a.Id));
        Assert.True(LibraryAccess.All.Narrow([b.Id]).CanSeeLibrary(b.Id));
    }

    [Fact]
    public async Task Content_restrictions_follow_komga()
    {
        await using var db = await TestDatabase.CreateAsync();
        var library = await db.AddLibraryAsync();
        var kids = (await db.AddSeriesAsync(library, "Kids", 2, "1")).SeriesId;
        var teen = (await db.AddSeriesAsync(library, "Teen", 2, "1")).SeriesId;
        var adult = (await db.AddSeriesAsync(library, "Adult", 2, "1")).SeriesId;
        var unrated = (await db.AddSeriesAsync(library, "Unrated", 2, "1")).SeriesId;
        var labelled = (await db.AddSeriesAsync(library, "Labelled", 2, "1")).SeriesId;
        await db.Scan.ApplySeriesMetadataAsync(kids, new SeriesMetadataInput { AgeRating = 6 }, Ct);
        await db.Scan.ApplySeriesMetadataAsync(teen, new SeriesMetadataInput { AgeRating = 12 }, Ct);
        await db.Scan.ApplySeriesMetadataAsync(adult, new SeriesMetadataInput { AgeRating = 18, SharingLabels = ["mature"] }, Ct);
        await db.Scan.ApplySeriesMetadataAsync(labelled, new SeriesMetadataInput { SharingLabels = ["family"] }, Ct);

        async Task<List<string>> Visible(ContentRestrictions r)
        {
            var page = await db.Series.SearchAsync(SearchRequest.Empty, "u", LibraryAccess.AllRestricted(r), PageRequest.Of(0, 20, SortOrder.Asc("name")), Ct);
            return page.Content.Select(s => s.Name).ToList();
        }

        // ALLOW_ONLY 12: rated and at most 12
        Assert.Equal(["Kids", "Teen"], await Visible(new ContentRestrictions(12, true, [], [])));
        // EXCLUDE 12: unrated or below 12
        Assert.Equal(["Kids", "Labelled", "Unrated"], await Visible(new ContentRestrictions(12, false, [], [])));
        // ALLOW_ONLY 6 or labelled family
        Assert.Equal(["Kids", "Labelled"], await Visible(new ContentRestrictions(6, true, ["family"], [])));
        // label exclusion
        Assert.Equal(["Kids", "Labelled", "Teen", "Unrated"], await Visible(new ContentRestrictions(null, false, [], ["mature"])));
        // labels allow only
        Assert.Equal(["Labelled"], await Visible(new ContentRestrictions(null, false, ["family"], [])));

        // a restricted user cannot read the adult book by id
        var adultBook = (await db.BookIdsAsync(adult))[0];
        var restricted = LibraryAccess.AllRestricted(new ContentRestrictions(12, true, [], []));
        Assert.Null(await db.Books.GetAsync(adultBook, "u", restricted, Ct));
        Assert.Null(await db.Books.GetFileInfoAsync(adultBook, restricted, Ct));
        Assert.NotNull(await db.Books.GetFileInfoAsync(adultBook, LibraryAccess.All, Ct));
    }

    [Fact]
    public async Task Lists_hide_inaccessible_members_and_report_filtered()
    {
        await using var db = await TestDatabase.CreateAsync();
        var open = await db.AddLibraryAsync("Open");
        var secret = await db.AddLibraryAsync("Secret");
        var a = await db.AddSeriesAsync(open, "A", 2, "1");
        var b = await db.AddSeriesAsync(secret, "B", 2, "1");
        var collection = await db.Collections.CreateAsync(new CollectionCreationDto { Name = "Both", SeriesIds = [a.SeriesId, b.SeriesId] }, Ct);
        var onlySecret = await db.Collections.CreateAsync(new CollectionCreationDto { Name = "Secret only", SeriesIds = [b.SeriesId] }, Ct);
        var readList = await db.ReadLists.CreateAsync(new ReadListCreationDto { Name = "Both", BookIds = [a.BooksAdded[0], b.BooksAdded[0]] }, Ct);
        var access = LibraryAccess.Only([open.Id]);

        var seen = await db.Collections.GetAsync(collection.Id, access, Ct);
        Assert.NotNull(seen);
        Assert.Equal([a.SeriesId], seen.SeriesIds);
        Assert.True(seen.Filtered);
        Assert.False((await db.Collections.GetAsync(collection.Id, LibraryAccess.All, Ct))!.Filtered);
        Assert.Null(await db.Collections.GetAsync(onlySecret.Id, access, Ct));
        var list = await db.Collections.ListAsync(access, PageRequest.Of(0, 20), cancellationToken: Ct);
        Assert.Equal(["Both"], list.Content.Select(c => c.Name));

        var rl = await db.ReadLists.GetAsync(readList.Id, access, Ct);
        Assert.Equal([a.BooksAdded[0]], rl!.BookIds);
        Assert.True(rl.Filtered);
        Assert.Equal([a.BooksAdded[0]], (await db.Books.OfReadListAsync(readList.Id, null, "u", access, PageRequest.Of(0, 20), Ct)).Content.Select(x => x.Id));
        Assert.Null(await db.Books.SiblingInReadListAsync(readList.Id, a.BooksAdded[0], true, "u", access, Ct));
        Assert.NotNull(await db.Books.SiblingInReadListAsync(readList.Id, a.BooksAdded[0], true, "u", LibraryAccess.All, Ct));
    }
}
