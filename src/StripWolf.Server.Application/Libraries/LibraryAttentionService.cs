using StripWolf.Server.Application.MissingBooks;

namespace StripWolf.Server.Application.Libraries;

/// <summary>
/// Counts what waits for an admin on the pages about the libraries (<see cref="LibraryAttention"/>): the numbers on the tabs of the
/// browser's Libraries page. Only counts: suggesting a series for every loose book, for one, takes far longer than a tab may.
/// </summary>
public sealed class LibraryAttentionService(
    ILibraryRepository libraries,
    IIgnoredFileRepository ignored,
    IDuplicateRepository duplicates,
    IPageHashRepository pageHashes,
    PageHashes.PageHashService pageHashService,
    ILooseBookRepository looseBooks,
    MissingBooksService missingBooks,
    ConversionQueue conversions,
    WriteFolderMoves writeFolders,
    IImportRepository imports,
    IRemoteImportRepository remoteImports,
    IRemoteSyncRepository remoteSync)
{
    /// <summary>The counts over the libraries that <paramref name="access"/> can see (repeated pages: over every library, as their list)</summary>
    public async Task<LibraryAttention> CountAsync(LibraryAccess access, CancellationToken cancellationToken)
    {
        var shown = await libraries.ListAsync(access, cancellationToken);
        var visible = shown.Select(library => library.Id).ToHashSet(StringComparer.Ordinal);
        LibraryTally Visible(IEnumerable<KeyValuePair<string, int>> counts) =>
            LibraryTally.Of(counts.Where(pair => pair.Value > 0 && visible.Contains(pair.Key)).ToDictionary(StringComparer.Ordinal));

        var files = await ignored.SummaryByLibraryAsync(access, cancellationToken);
        var missing = await missingBooks.ListAsync(null, access, cancellationToken);
        var importCounts = await imports.CountsAsync(cancellationToken);
        var picks = await remoteImports.CountsAsync(cancellationToken);
        var reviews = await remoteSync.CountReviewsAsync(cancellationToken);
        var syncing = (await remoteSync.ListRemotesAsync(cancellationToken)).Where(remote => remote.Sync);
        return new LibraryAttention(
            Visible(files.Select(pair => KeyValuePair.Create(pair.Key, pair.Value.NeedsALook + pair.Value.Failed))),
            await duplicates.CountUndecidedAsync(access, cancellationToken),
            await pageHashes.CountUnknownAsync(pageHashService.MinBooks, cancellationToken),
            Visible(await looseBooks.CountLooseAsync(cancellationToken)),
            Visible(missing.Series.Where(series => series.Books.Any(book => book.ImportState is null or RemoteImportStates.Failed))
                .CountBy(series => series.Series.LibraryId)),
            Visible(conversions.FailuresByLibrary()),
            Visible(importCounts.Select(pair => KeyValuePair.Create(pair.Key, ImportStates.ToDecide.Sum(state => pair.Value.States.GetValueOrDefault(state))))),
            Visible(picks.Select(pair => KeyValuePair.Create(pair.Key, RemoteImportStates.ToDecide.Sum(state => pair.Value.GetValueOrDefault(state))))),
            syncing.Sum(remote => reviews.GetValueOrDefault(remote.Id)),
            Visible(await writeFolders.CountAsync(shown, cancellationToken)));
    }
}
