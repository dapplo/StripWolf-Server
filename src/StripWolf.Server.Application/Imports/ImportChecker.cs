namespace StripWolf.Server.Application.Imports;

/// <summary>
/// Checks one file of an import folder like an upload, identifies it (<see cref="BookIdentifier"/>: ComicInfo.xml, EPUB metadata, file and
/// folder name, the barcode's ISBN and the online catalogues for it, when the library allows them), compares it with the library (the same file
/// or ISBN) and plans where it goes (<see cref="ImportPlanner"/>). A file the server is sure about is placed right away (mode
/// <see cref="ImportModes.WhenSure"/>, <see cref="ImportPlacer"/>); every other file waits for an admin. A file the library would convert
/// (a PDF, comic EPUB, solid RAR/7z or ACBF, <see cref="ConvertibleBooks.ConvertsBeforePlacing"/>) is converted to CBZ first
/// (<see cref="ImportWorkFiles"/>).
/// </summary>
public sealed class ImportChecker(
    IImportRepository repository,
    IComicFiles comicFiles,
    BookIdentifier identifier,
    BookPreparer preparer,
    ImportWorkFiles workFiles,
    ImportDuplicates duplicates,
    ImportPlacer placer,
    ILogger<ImportChecker> logger)
{
    /// <summary>Checks, identifies and plans one file, and places it when sure (the caller has the turn)</summary>
    internal async Task<ImportItem> CheckAsync(ImportFolder folder, Library library, ImportItem item, CancellationToken cancellationToken)
    {
        var path = ImportFiles.FullPath(folder, item.Path);
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget is not null)
        {
            await repository.DeleteItemsAsync([item.Id], cancellationToken);
            return item;
        }
        if (comicFiles.DetectFormat(path)?.Format is not { } format)
        {
            return await repository.UpdateItemAsync(item with
            {
                State = ImportStates.Failed,
                Reason = ImportReasons.NotABook,
                Detail = "Not a supported book format (CBZ, CBR, CB7, CBT, PDF, EPUB, ACBF)",
            }, cancellationToken);
        }
        var analysis = await preparer.AnalyzeAsync(path, cancellationToken);
        item = item with { Format = format.ToString().ToUpperInvariant(), Pages = analysis.Pages.Count };
        if (UploadService.Problem(analysis, format, info.Length) is { } problem)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.Failed, Reason = ImportReasons.Unreadable, Detail = problem }, cancellationToken);
        }
        var hash = await comicFiles.ComputeHashAsync(path, cancellationToken);
        item = item with { FileHash = hash };
        if (await repository.FindDuplicateAsync(library.Id, hash, null, cancellationToken) is { } same)
        {
            // the same file: not worth converting
            logger.LogInformation("Import {Item}: {Path} is in the library already ({Reason})", item.Id, item.Path, same.Reason);
            return await repository.UpdateItemAsync(item with { State = ImportStates.Duplicate, Reason = same.Reason, DuplicateBookId = same.BookId },
                cancellationToken);
        }

        // converted first (when the library converts it), so the barcode and OCR read the CBZ's pages, and the CBZ is placed
        IsbnScanFile? scanFile = null;
        if (LibraryRoots.WriteFolder(library) is not null)
        {
            scanFile = await workFiles.ConvertAsync(library, item, path, format, analysis, cancellationToken);
        }
        if (scanFile is null)
        {
            workFiles.Delete(item.Id);
        }
        item = item with { Converted = scanFile is not null };

        var rules = NamingRules.For(library.NamingLanguages);
        // a source that said nothing (a file name without series or number) is no clue
        var clues = (await identifier.CluesAsync(library, path, item.Path, format, analysis, rules, isbnSources: true, cancellationToken, scanFile))
            .Where(clue => !string.IsNullOrWhiteSpace(clue.Series) || clue.Number is not null || clue.Title is not null || clue.Isbn is not null)
            .ToList();
        var isbn = clues.Select(clue => clue.Isbn).FirstOrDefault(value => value is not null);
        item = item with { Clues = clues };

        var plan = await identifier.PlanAsync(library, clues, BookIdentifier.BaseName(item.Path), rules, cancellationToken);
        item = item with { Target = plan.Target };
        var source = scanFile?.Path ?? path;
        if (await repository.FindDuplicateAsync(library.Id, hash, isbn, cancellationToken) is { } duplicate)
        {
            logger.LogInformation("Import {Item}: {Path} is in the library already ({Reason})", item.Id, item.Path, duplicate.Reason);
            // the same ISBN is the same edition: a better copy replaces it
            return duplicate.Reason == ImportReasons.SameFile
                ? await repository.UpdateItemAsync(item with { State = ImportStates.Duplicate, Reason = duplicate.Reason, DuplicateBookId = duplicate.BookId }, cancellationToken)
                : await duplicates.HandleAsync(folder, library, item, duplicate.BookId, duplicate.Reason, null, sure: true, source, cancellationToken);
        }
        // a series a name points at has this number already: checked in every one of them, also when the names are ambiguous
        if (await duplicates.SameNumberAsync(plan, cancellationToken) is { } twin)
        {
            logger.LogInformation("Import {Item}: {Path} is in the library already (series {Series}, number {Number})", item.Id, item.Path,
                twin.Series.Title, plan.Target!.Number);
            // a better copy replaces it only when the server is sure about the series (it would place it, but for the number) and
            // the twin is in that series
            var sureOfSeries = plan.Sure || plan.Reason == ImportReasons.NumberTaken;
            return await duplicates.HandleAsync(folder, library, item, twin.BookId, ImportReasons.SameNumber, twin.Series.Title,
                sure: sureOfSeries && twin.Series.Id == plan.Target.SeriesId, source, cancellationToken);
        }
        if (!plan.Sure)
        {
            // the series the names point at, so the admin sees which ones
            var detail = plan.Reason == ImportReasons.SeveralSeries && plan.Matched.Count > 1
                ? string.Join(" · ", plan.Matched.Select(series => series.Folder is { } folder ? $"{series.Title} ({folder})" : series.Title))
                : null;
            return await repository.UpdateItemAsync(item with { State = ImportStates.NeedsDecision, Reason = plan.Reason, Detail = detail }, cancellationToken);
        }
        if (item.Held)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.NeedsDecision, Reason = ImportReasons.Held }, cancellationToken);
        }
        if (LibraryRoots.WriteFolder(library) is null)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.NeedsDecision, Reason = ImportReasons.NoWriteFolder }, cancellationToken);
        }
        if (folder.Mode == ImportModes.Ask)
        {
            return await repository.UpdateItemAsync(item with { State = ImportStates.Ready, Reason = ImportReasons.AskMode }, cancellationToken);
        }
        return await placer.PlaceAsync(folder, library, item, cancellationToken);
    }
}
