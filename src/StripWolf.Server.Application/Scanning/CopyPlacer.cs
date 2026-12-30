namespace StripWolf.Server.Application.Scanning;

/// <summary>Lets the stored CBZ of a book take the place of its original once that is gone (docs/architecture.md, "Replacing the originals")</summary>
public sealed class CopyPlacer(OriginalReplacement replacement, SeriesScanner seriesScanner)
{
    /// <summary>
    /// The books whose original was deleted while they have a smaller copy (docs/architecture.md, "Replacing the originals"): the copy
    /// takes its place. After the comparison, which follows an original that was only moved. Nothing happens for a folder that could not be read,
    /// or when the root is empty (a share that is not mounted).
    /// </summary>
    public async Task PlaceCopiesAsync(Library library, LibraryScan walk, CancellationToken cancellationToken)
    {
        var orphans = await replacement.ListOrphansAsync(library, cancellationToken);
        if (orphans.Count == 0 || !Directory.EnumerateFileSystemEntries(library.Root).Any())
        {
            return;
        }
        var errorPaths = walk.Errors.Select(error => error.Path).ToList();
        foreach (var copy in orphans.Where(copy => !ScannedFiles.IsUnderAny(copy.Url, errorPaths)))
        {
            await PlaceCopyAsync(library, copy, cancellationToken);
        }
    }

    /// <summary>
    /// Lets the stored CBZ of a book whose original is gone take its place (<see cref="OriginalReplacement.TakePlaceAsync"/>) and moves the
    /// book there; it still has to be analyzed. False when that did not work: the next scan tries again.
    /// </summary>
    public async Task<bool> PlaceCopyAsync(Library library, ReplacingCopy copy, CancellationToken cancellationToken) =>
        await replacement.TakePlaceAsync(library, copy, cancellationToken) is { } path && await seriesScanner.ScanFileAsync(library, path, cancellationToken) is not null;
}
