namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// Whether a library stores the CBZs of its books in its write folder, and why not. A library without a write folder (read-only, or
/// its write folder is missing) stores nothing: its books are converted into the cache like those of a library without
/// <c>convertToCbz</c>. The reason is logged once and listed in <see cref="ConversionOverview.TargetProblems"/>.
/// </summary>
public sealed class ConversionTargets(ILibraryRepository libraries, StripWolfOptions options, ILogger<ConversionTargets> logger)
{
    private readonly Lock _lock = new();

    /// <summary>Libraries converting to CBZ without a write folder, with the reason last logged (logged once per reason)</summary>
    private readonly Dictionary<string, string> _problems = new(StringComparer.Ordinal);

    /// <summary>Whether the library can store its CBZs as books: it has a write folder and is available</summary>
    internal static bool StoresCbzs(Library library) => Problem(library) is null;

    /// <summary>
    /// True when a library conversion of the book would store a CBZ in its library's write folder: the library converts to CBZ, can
    /// store CBZs, and converts this kind of book (docs/panels.md: panels of other formats go into that CBZ)
    /// </summary>
    public async Task<bool> StoresCbzAsync(BookFileInfo info, CancellationToken cancellationToken)
    {
        if (!ConvertibleBooks.CanConvert(info) || await libraries.GetAsync(info.LibraryId, LibraryAccess.All, cancellationToken) is not { ConvertToCbz: true } library)
        {
            return false;
        }
        return (info.ContentKind != BookContentKinds.Text || (library.ConvertTextBooks && PdfPages.IsPdf(info)))
            && (!ConvertibleBooks.IsSolidArchive(info) || library.ConvertSolidArchives)
            && StoresCbzs(library);
    }

    /// <summary>Why a library cannot store its CBZs (a <see cref="ConversionTargetCodes"/> code, and the write folder that is missing), or null</summary>
    internal static (string Code, string? Folder)? Problem(Library library)
    {
        if (LibraryRoots.WriteFolder(library) is not { } folder)
        {
            return (ConversionTargetCodes.ReadOnly, null);
        }
        if (library.Unavailable)
        {
            return (ConversionTargetCodes.Unavailable, null);
        }
        return Directory.Exists(folder) ? null : (ConversionTargetCodes.WriteFolderMissing, folder);
    }

    /// <summary>
    /// Why a library with <c>convertToCbz</c> stores no CBZ, and what happens instead, in words for the log; null when it has a write
    /// folder or does not convert to CBZ
    /// </summary>
    internal string? ProblemText(Library library)
    {
        if (!library.ConvertToCbz || Problem(library) is not { } problem)
        {
            return null;
        }
        var reason = problem.Code switch
        {
            ConversionTargetCodes.ReadOnly => "it is read-only and has no write folder",
            ConversionTargetCodes.Unavailable => "it is unavailable",
            _ => $"its write folder {problem.Folder} does not exist",
        };
        return $"No CBZ is stored: {reason}. Its PDFs, EPUBs and solid archives are converted into the conversion cache "
            + (options.ConvertOnScan ? "after each scan" : "when they are first read")
            + " instead. Set a write folder in the library settings.";
    }

    /// <summary>Whether <see cref="NoteProblem"/> would log something for this problem: it is new, changed or solved</summary>
    internal bool IsNews(Library library, string? problem)
    {
        lock (_lock)
        {
            return _problems.GetValueOrDefault(library.Id) != problem;
        }
    }

    /// <summary>Logs a library's missing write folder once per reason, and forgets it when it is fine again</summary>
    internal void NoteProblem(Library library, string? problem)
    {
        lock (_lock)
        {
            if (problem is null)
            {
                if (_problems.Remove(library.Id))
                {
                    logger.LogInformation("Library {Library} stores its converted CBZs as books again", library.Name);
                }
                return;
            }
            if (_problems.TryGetValue(library.Id, out var logged) && logged == problem)
            {
                return;
            }
            _problems[library.Id] = problem;
        }
        logger.LogWarning("Library {Library} converts to CBZ: {Problem}", library.Name, problem);
    }
}
