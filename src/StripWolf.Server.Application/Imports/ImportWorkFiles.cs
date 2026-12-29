namespace StripWolf.Server.Application.Imports;

/// <summary>
/// The CBZs that files of the import folders are converted to before they are placed (<c>DataPath/imports</c>), one per item: the barcode and
/// the imprint pages are read there, and that CBZ goes into the library
/// </summary>
public sealed class ImportWorkFiles(IImportRepository repository, IComicFiles comicFiles, BookPreparer preparer, ServerPaths paths, ILogger<ImportWorkFiles> logger)
{
    /// <summary>The folder under the data path that holds the CBZs files are converted to before they are placed</summary>
    internal const string WorkFolderName = "imports";

    internal string PathOf(long id) => Path.Join(paths.DataPath, WorkFolderName, $"{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}.cbz");

    internal void Delete(long id) => preparer.Delete(PathOf(id));

    /// <summary>Converts a file of an import folder into its CBZ in <c>DataPath/imports</c> when the library converts it (<see cref="BookPreparer.ConvertAsync"/>)</summary>
    internal Task<IsbnScanFile?> ConvertAsync(Library library, ImportItem item, string path, BookFormat format, BookAnalysis analysis, CancellationToken cancellationToken) =>
        preparer.ConvertAsync(library, path, format, analysis, PathOf(item.Id), $"Import {item.Id} ({item.Path})", cancellationToken);

    /// <summary>The CBZ of a converted item, converted again when it is gone; null when that fails</summary>
    internal async Task<string?> GetAsync(Library library, ImportItem item, string original, CancellationToken cancellationToken)
    {
        var work = PathOf(item.Id);
        if (File.Exists(work))
        {
            return work;
        }
        if (comicFiles.DetectFormat(original)?.Format is not { } format)
        {
            return null;
        }
        var analysis = await preparer.AnalyzeAsync(original, cancellationToken);
        return (await ConvertAsync(library, item, original, format, analysis, cancellationToken))?.Path;
    }

    /// <summary>Deletes the converted files of items that no longer wait (a crash between placing and cleaning up)</summary>
    internal async Task DeleteStaleAsync(CancellationToken cancellationToken)
    {
        var folder = Path.Join(paths.DataPath, WorkFolderName);
        if (!Directory.Exists(folder))
        {
            return;
        }
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var name = Path.GetFileName(file);
            var stem = name.EndsWith(".cbz", StringComparison.Ordinal) ? name[..^4] : null;
            if (stem is not null && long.TryParse(stem, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id)
                && await repository.GetItemAsync(id, cancellationToken) is { Converted: true } item && ImportStates.Open.Contains(item.State))
            {
                continue;
            }
            try
            {
                File.Delete(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug("{File} could not be deleted: {Reason}", file, exception.Message);
            }
        }
    }
}
