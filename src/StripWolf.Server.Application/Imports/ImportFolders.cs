namespace StripWolf.Server.Application.Imports;

/// <summary>The import folder of each library: setting and removing it, and why it cannot be used</summary>
public sealed class ImportFolders(
    IImportRepository repository,
    ILibraryRepository libraries,
    LibraryRoots roots,
    ServerPaths paths,
    ImportTurns turns,
    ILogger<ImportFolders> logger)
{
    /// <summary>Every import folder with its library's name, its counts and what stops it</summary>
    public async Task<List<ImportFolderOverview>> ListAsync(CancellationToken cancellationToken)
    {
        var folders = await repository.ListFoldersAsync(cancellationToken);
        var counts = await repository.CountsAsync(cancellationToken);
        var all = await libraries.ListAsync(LibraryAccess.All, cancellationToken);
        var list = new List<ImportFolderOverview>();
        foreach (var folder in folders)
        {
            var library = all.FirstOrDefault(entry => entry.Id == folder.LibraryId);
            if (library is null)
            {
                continue;
            }
            list.Add(new ImportFolderOverview(folder, library.Name, counts.GetValueOrDefault(folder.LibraryId) ?? new ImportCounts(new Dictionary<string, int>(), 0, 0),
                Problem(folder, library, all, folders)));
        }
        return list.OrderBy(entry => entry.LibraryName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Sets the import folder of a library (validated like a write folder; it may not overlap another import folder)</summary>
    public async Task<ImportFolder> SaveAsync(string libraryId, string? path, string? mode, IReadOnlyList<string>? cleanUp, CancellationToken cancellationToken)
    {
        _ = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();
        mode = string.IsNullOrEmpty(mode) ? ImportModes.WhenSure : mode;
        if (!ImportModes.All.Contains(mode))
        {
            throw ServiceException.BadRequest("mode must be one of " + string.Join(", ", ImportModes.All));
        }
        var current = await repository.GetFolderAsync(libraryId, cancellationToken);
        IReadOnlyList<string> endings;
        try
        {
            endings = cleanUp is null ? current?.CleanUp ?? ImportCleanUp.Default : ImportCleanUp.Normalize(cleanUp);
        }
        catch (ArgumentException exception)
        {
            throw ServiceException.BadRequest(exception.Message);
        }
        var canonical = current is not null && path == current.Path ? current.Path : await roots.ValidateImportPathAsync(path, cancellationToken);
        foreach (var other in await repository.ListFoldersAsync(cancellationToken))
        {
            if (other.LibraryId != libraryId && (PathSafety.IsUnder(canonical, other.Path) || PathSafety.IsUnder(other.Path, canonical)))
            {
                throw ServiceException.BadRequest("The import folder overlaps the import folder of another library");
            }
        }
        if (PathSafety.IsUnder(canonical, paths.DataPath) || PathSafety.IsUnder(paths.DataPath, canonical))
        {
            throw ServiceException.BadRequest("The import folder must not overlap the data folder");
        }
        var saved = await repository.SaveFolderAsync(libraryId, canonical, mode, endings, cancellationToken);
        logger.LogInformation("Import folder of library {Library} set to {Path} ({Mode})", libraryId, canonical, mode);
        turns.Wake();
        return saved;
    }

    /// <summary>Removes the import folder of a library: its list and history are forgotten, its files stay where they are</summary>
    public async Task DeleteAsync(string libraryId, CancellationToken cancellationToken)
    {
        using var turn = await turns.EnterAsync(cancellationToken);
        if (!await repository.DeleteFolderAsync(libraryId, cancellationToken))
        {
            throw ServiceException.NotFound();
        }
    }

    /// <summary>What is wrong with the folder now, null when it works</summary>
    internal static ImportFolderProblem? Problem(ImportFolder folder, Library library, IReadOnlyList<Library> all, IReadOnlyList<ImportFolder> folders)
    {
        if (!Directory.Exists(folder.Path))
        {
            return new ImportFolderProblem(ImportFolderProblemCodes.Missing, "The import folder does not exist (or the server may not open it)");
        }
        foreach (var other in all)
        {
            if (Overlaps(folder.Path, other.Root) || (!string.IsNullOrEmpty(other.WritePath) && Overlaps(folder.Path, other.WritePath)))
            {
                return new ImportFolderProblem(ImportFolderProblemCodes.OverlapsLibrary, $"The import folder overlaps the library '{other.Name}'", other.Name);
            }
        }
        if (folders.Any(other => other.LibraryId != folder.LibraryId && Overlaps(folder.Path, other.Path)))
        {
            return new ImportFolderProblem(ImportFolderProblemCodes.OverlapsImportFolder, "The import folder overlaps the import folder of another library");
        }
        if (LibraryRoots.WriteFolder(library) is null)
        {
            return new ImportFolderProblem(ImportFolderProblemCodes.NoWriteFolder, "The library has no write folder: files are identified, but cannot be placed");
        }
        return library.Unavailable ? new ImportFolderProblem(ImportFolderProblemCodes.LibraryUnavailable, "The library's folder is unavailable") : null;
    }

    private static bool Overlaps(string canonical, string folder)
    {
        string other;
        try
        {
            other = PathSafety.GetCanonicalPath(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            other = folder;
        }
        return PathSafety.IsUnder(canonical, other) || PathSafety.IsUnder(other, canonical);
    }

    /// <summary>The import folder of a library and the library; 404 without one</summary>
    internal async Task<(ImportFolder Folder, Library Library)> ContextAsync(string libraryId, CancellationToken cancellationToken)
    {
        var folder = await repository.GetFolderAsync(libraryId, cancellationToken) ?? throw ServiceException.NotFound();
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken) ?? throw ServiceException.NotFound();
        return (folder, library);
    }
}
