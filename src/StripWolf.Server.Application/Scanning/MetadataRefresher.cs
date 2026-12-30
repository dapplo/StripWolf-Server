namespace StripWolf.Server.Application.Scanning;

/// <summary>Reads the ComicInfo.xml of books again and fills in the details of the books, their series and collections</summary>
public sealed class MetadataRefresher(
    ILibraryRepository libraries,
    IScanRepository scans,
    ICollectionRepository collections,
    BookProcessor processor,
    LibraryArtwork artwork,
    BackgroundThreads background,
    ILogger<MetadataRefresher> logger)
{
    /// <summary>Re-reads ComicInfo.xml of every book (of the library, one series or one book) and refreshes the series (Komga's metadata refresh)</summary>
    public async Task RefreshAsync(string libraryId, CancellationToken cancellationToken, string? seriesId = null, string? bookId = null)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is null || library.Unavailable)
        {
            return;
        }
        var stored = (await scans.ListBookFilesAsync(libraryId, cancellationToken)).Where(book => !book.Deleted && ScannedFiles.Matches(book, seriesId, bookId)).ToList();
        logger.LogInformation("Refreshing metadata of {Count} books of library {Library}", stored.Count, library.Name);
        var patches = new Dictionary<string, SeriesPatch?>(StringComparer.Ordinal);
        foreach (var book in stored)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (LibraryRoots.ResolveBookPath(book.Url, library) is not { } path)
            {
                continue;
            }
            var comicInfo = await background.Run(() => processor.ReadComicInfo(path), cancellationToken);
            patches[book.Id] = comicInfo is null ? null : ComicInfoMapping.ToSeriesPatch(comicInfo, library.ImportComicInfoSeriesAppendVolume);
            if (comicInfo is not null)
            {
                await processor.ApplyBookMetadataAsync(book.Id, comicInfo, library, cancellationToken);
                if (book.MediaStatus == "READY")
                {
                    await processor.RefreshPagesAsync(book.Id, path, comicInfo, library, cancellationToken);
                }
            }
        }
        await RefreshSeriesAsync(library, stored.Select(book => book.SeriesId).ToHashSet(StringComparer.Ordinal), patches, cancellationToken);
        if (library.ImportLocalArtwork)
        {
            await artwork.RefreshAsync(library, stored, bookId is null, cancellationToken);
        }
    }

    /// <summary>
    /// Series metadata from the ComicInfo of all their books (Komga reads every book of the series), collections from SeriesGroup.
    /// Patches of books processed in this task are reused; the others are read from their files.
    /// </summary>
    public async Task RefreshSeriesAsync(Library library, IReadOnlySet<string> seriesIds, IReadOnlyDictionary<string, SeriesPatch?> known, CancellationToken cancellationToken)
    {
        if (!library.ImportComicInfoSeries && !library.ImportComicInfoCollection)
        {
            return;
        }
        var bySeries = (await scans.ListBookFilesAsync(library.Id, cancellationToken))
            .Where(book => !book.Deleted && seriesIds.Contains(book.SeriesId))
            .GroupBy(book => book.SeriesId, StringComparer.Ordinal);
        foreach (var group in bySeries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var patches = new List<SeriesPatch>();
            foreach (var book in group)
            {
                if (!known.TryGetValue(book.Id, out var patch))
                {
                    var path = LibraryRoots.ResolveBookPath(book.Url, library);
                    var comicInfo = path is null || book.MediaStatus != "READY" ? null : await background.Run(() => processor.ReadComicInfo(path), cancellationToken);
                    patch = comicInfo is null ? null : ComicInfoMapping.ToSeriesPatch(comicInfo, library.ImportComicInfoSeriesAppendVolume);
                }
                if (patch is not null)
                {
                    patches.Add(patch);
                }
            }
            if (patches.Count == 0)
            {
                continue;
            }
            if (library.ImportComicInfoSeries)
            {
                await scans.ApplySeriesMetadataAsync(group.Key, ComicInfoMapping.Aggregate(patches), cancellationToken);
            }
            if (library.ImportComicInfoCollection)
            {
                foreach (var name in patches.SelectMany(patch => patch.Collections).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    await collections.AddSeriesByNameAsync(name, group.Key, cancellationToken);
                }
            }
        }
    }
}
