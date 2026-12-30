using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Tests.Data;

/// <summary>"Gone from disk": labelled series deleted for good leave a record, and their files bring the labels back</summary>
public sealed class GoneSeriesTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    private static async Task<IReadOnlyList<string>> LabelsAsync(TestDatabase db, string seriesId) =>
        (await db.Series.GetAsync(seriesId, "u", LibraryAccess.All, Ct))!.Metadata.SharingLabels;

    [Fact]
    public async Task An_emptied_labelled_series_is_remembered_and_its_file_brings_the_labels_back()
    {
        await using var db = await TestDatabase.CreateAsync();
        var shelves = new ShelfRepository(db.Database);
        var library = await db.AddLibraryAsync();
        var kites = await db.AddSeriesAsync(library, "Kites", 3, "1", "2");
        var plain = await db.AddSeriesAsync(library, "Plain", 3, "1");
        await db.Scan.ApplySeriesMetadataAsync(kites.SeriesId, new SeriesMetadataInput { SharingLabels = ["bedtime", "mila"] }, Ct);
        await db.Scan.ApplyFileHashAsync(kites.BooksAdded[0], "h1", Ct);
        await db.Scan.ApplyFileHashAsync(kites.BooksAdded[1], "h2", Ct);
        await db.Scan.ApplyFileHashAsync(plain.BooksAdded[0], "h3", Ct);
        var bedtime = await shelves.CreateAsync(new ShelfCreation { Name = "Bedtime", LabelsAny = ["bedtime"] }, Ct);
        var scary = await shelves.CreateAsync(new ShelfCreation { Name = "Not mila", LabelsAny = ["bedtime"], LabelsNone = ["mila"] }, Ct);

        await db.Scan.SoftDeleteSeriesAsync([kites.SeriesId, plain.SeriesId], Ct);
        await db.Scan.EmptyTrashAsync(library.Id, Ct);

        // only the labelled series is remembered, on the shelves it was on
        var gone = Assert.Single((await shelves.ListGoneAsync(bedtime.Id, Ct))!);
        Assert.Equal(("Kites", "Comics", 2), (gone.Title, gone.LibraryName, gone.BookCount));
        Assert.Equal(["bedtime", "mila"], gone.Labels);
        Assert.Empty((await shelves.ListGoneAsync(scary.Id, Ct))!);
        Assert.Null(await shelves.ListGoneAsync("nope", Ct));

        // the second file turns up in another folder: its series gets the labels back and the record goes
        var back = await db.AddSeriesAsync(library, "Kites again", 3, "2b");
        Assert.Empty(await LabelsAsync(db, back.SeriesId));
        await db.Scan.ApplyFileHashAsync(back.BooksAdded[0], "h2", Ct);
        Assert.Equal(["bedtime", "mila"], await LabelsAsync(db, back.SeriesId));
        Assert.Empty((await shelves.ListGoneAsync(bedtime.Id, Ct))!);
        // a later book with the other hash finds no record any more and changes nothing
        var other = await db.AddSeriesAsync(library, "Other", 3, "1c");
        await db.Scan.ApplyFileHashAsync(other.BooksAdded[0], "h1", Ct);
        Assert.Empty(await LabelsAsync(db, other.SeriesId));
    }

    [Fact]
    public async Task A_removed_library_leaves_records_that_can_be_forgotten()
    {
        await using var db = await TestDatabase.CreateAsync();
        var shelves = new ShelfRepository(db.Database);
        var library = await db.AddLibraryAsync("Neu");
        var series = await db.AddSeriesAsync(library, "Kites", 3, "1");
        await db.Scan.ApplySeriesMetadataAsync(series.SeriesId, new SeriesMetadataInput { SharingLabels = ["kids"] }, Ct);
        var shelf = await shelves.CreateAsync(new ShelfCreation { Name = "Kids", LabelsAny = ["kids"] }, Ct);

        await db.Libraries.DeleteAsync(library.Id, Ct);

        var gone = Assert.Single((await shelves.ListGoneAsync(shelf.Id, Ct))!);
        Assert.Equal(("Kites", "Neu", 0), (gone.Title, gone.LibraryName, gone.BookCount));
        Assert.True(await shelves.DismissGoneAsync(gone.Id, Ct));
        Assert.False(await shelves.DismissGoneAsync(gone.Id, Ct));
        Assert.Empty((await shelves.ListGoneAsync(shelf.Id, Ct))!);
    }
}
