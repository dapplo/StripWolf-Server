namespace StripWolf.Server.Domain;

/// <summary>The state of a book's conversion (<c>ConversionStatus.State</c>)</summary>
public static class ConversionStates
{
    /// <summary>Not converted, and nothing waits or runs</summary>
    public const string None = "none";
    public const string Queued = "queued";
    public const string Running = "running";

    /// <summary>The CBZ is there</summary>
    public const string Ready = "ready";

    /// <summary>Failed a short while ago</summary>
    public const string Failed = "failed";

    /// <summary>A book of this kind is not converted</summary>
    public const string Unsupported = "unsupported";
}

/// <summary>Kinds of conversion jobs (<see cref="ConversionJob.Kind"/>)</summary>
public static class ConversionKinds
{
    /// <summary>A reader or client asked for the CBZ (converted cache, least recently used go first)</summary>
    public const string OnDemand = "ON_DEMAND";

    /// <summary>Converted ahead of time after a scan (StripWolf:ConvertOnScan) into the converted cache, pinned within its budget</summary>
    public const string AheadOfTime = "AHEAD_OF_TIME";

    /// <summary>A library conversion (<c>convertToCbz</c>): the CBZ is stored in the library's write folder for the same book</summary>
    public const string Library = "LIBRARY";

    /// <summary>A smaller copy an admin asked for ("Make smaller"): its CBZ is stored like that of a library conversion</summary>
    public const string Smaller = "SMALLER";
}

/// <summary>What a conversion converts (<see cref="ConversionJob.Source"/>)</summary>
public static class ConversionSources
{
    /// <summary>A PDF (pages rendered or passed through as JPEG)</summary>
    public const string Pdf = "PDF";

    /// <summary>A comic EPUB (its page images copied)</summary>
    public const string Epub = "EPUB";

    /// <summary>A solid RAR archive (CBR; RAR4 or RAR5): its page images copied in one sequential pass</summary>
    public const string SolidRar = "SOLID_RAR";

    /// <summary>A solid 7z archive (CB7): its page images copied in one sequential pass</summary>
    public const string Solid7z = "SOLID_7Z";

    /// <summary>A RAR archive that is not solid (CBR): its page images copied</summary>
    public const string Rar = "RAR";

    /// <summary>A 7z archive that is not solid (CB7): its page images copied</summary>
    public const string SevenZip = "7Z";

    /// <summary>A TAR archive (CBT): its page images copied</summary>
    public const string Tar = "TAR";

    /// <summary>A standalone ACBF document: its embedded page images decoded in one sequential pass, its frames kept in <c>book.acbf</c></summary>
    public const string Acbf = "ACBF";

    /// <summary>An oversized book, of which a smaller copy is made: its JPEG pages written again at the same resolution</summary>
    public const string Smaller = "SMALLER";
}

/// <summary>A waiting or running conversion</summary>
/// <param name="BookId">The source book (PDF, EPUB or solid archive)</param>
/// <param name="Name">The book's name, or "" when it is gone</param>
/// <param name="LibraryId">The book's library</param>
/// <param name="Kind">One of <see cref="ConversionKinds"/></param>
/// <param name="Running">True for the job the worker is on</param>
/// <param name="PagesDone">Pages written so far</param>
/// <param name="PagesTotal">Pages of the book (0 until the job starts)</param>
/// <param name="Source">One of <see cref="ConversionSources"/>, "" when the book is gone</param>
public sealed record ConversionJob(string BookId, string Name, string LibraryId, string Kind, bool Running, int PagesDone, int PagesTotal, string Source = "");

/// <summary>A conversion that failed (kept in memory, the latest 200)</summary>
/// <param name="Reason">Why, in words</param>
/// <param name="Time">When it failed</param>
/// <param name="Source">One of <see cref="ConversionSources"/>, "" when the book is gone</param>
/// <param name="OverLimit">A PDF page was over a limit (image size, objects, render time): an admin may try it with raised limits</param>
/// <param name="RaisedLimits">It failed although it was tried with raised limits</param>
/// <param name="PageSize">The pages of the smaller copy it was</param>
public sealed record ConversionFailure(string BookId, string Name, string LibraryId, string Kind, string Reason, DateTime Time, string Source = "",
    bool OverLimit = false, bool RaisedLimits = false, SmallerPages PageSize = SmallerPages.Same);

/// <summary>
/// <c>GET /api/stripwolf/v1/conversions</c> (admins): the conversion worker at a glance.
/// </summary>
/// <param name="ConvertOnScan">The server option StripWolf:ConvertOnScan</param>
/// <param name="Waiting">Jobs waiting (not counting the running one)</param>
/// <param name="Current">The running job, or null</param>
/// <param name="Next">The next waiting jobs in order (at most 10)</param>
/// <param name="Failures">Recent failures, newest first</param>
/// <param name="NotPreConverted">Comic PDFs, EPUBs and solid archives that were not converted ahead of time because the converted cache's share for
/// them is full (they are converted when first read)</param>
/// <param name="CacheBytes">Bytes in the converted cache</param>
/// <param name="CacheMaxBytes">Its limit (StripWolf:ConvertedCacheMaxBytes)</param>
/// <param name="PinnedBytes">Bytes of CBZs converted ahead of time</param>
/// <param name="PinnedMaxBytes">The share of the cache they may use</param>
public sealed record ConversionOverview(
    bool ConvertOnScan,
    int Waiting,
    ConversionJob? Current,
    IReadOnlyList<ConversionJob> Next,
    IReadOnlyList<ConversionFailure> Failures,
    int NotPreConverted,
    long CacheBytes,
    long CacheMaxBytes,
    long PinnedBytes,
    long PinnedMaxBytes)
{
    /// <summary>
    /// Libraries with <c>convertToCbz</c> whose CBZs have no place any more (the write folder is missing, the library is unavailable,
    /// or it was made read-only without a write folder), so their books are converted into the cache instead
    /// </summary>
    public IReadOnlyList<ConversionTargetProblem> TargetProblems { get; init; } = [];

    /// <summary>Set while the conversions wait for free disk space (nothing fails meanwhile); null when they run</summary>
    public ConversionPause? Paused { get; init; }

    /// <summary>
    /// Set while an admin paused the scans, imports and conversions (<c>POST tasks/pause</c>): when they paused; only conversions
    /// someone asked for or reads run meanwhile. Null while they run.
    /// </summary>
    public DateTime? BackgroundPausedSince { get; init; }

    /// <summary>
    /// What the temperature guard does now (<c>level</c> <c>SLOW</c> or <c>PAUSED</c> while the server runs warm or hot, see
    /// <c>GET admin/server</c>); null in a setup without one
    /// </summary>
    public HeatState? Heat { get; init; }
}

/// <summary>
/// The conversions wait for free disk space (<see cref="ConversionOverview.Paused"/>): the next conversion would leave less than
/// StripWolf:ConversionReserveBytes free in <paramref name="Folder"/>, or a conversion ran out of space there. They go on by
/// themselves once there is room again (checked every minute).
/// </summary>
/// <param name="Folder">The folder whose volume is too full (the conversion temp folder, the converted cache or a write folder)</param>
/// <param name="FreeBytes">Free bytes on that volume when last checked</param>
/// <param name="NeededBytes">Free bytes the next conversion needs there: its expected CBZ size plus the reserve</param>
/// <param name="Since">When the conversions paused</param>
public sealed record ConversionPause(string Folder, long FreeBytes, long NeededBytes, DateTime Since);

/// <summary>A library that converts to CBZ but cannot store the CBZs as books (<see cref="ConversionOverview.TargetProblems"/>)</summary>
/// <param name="LibraryId">The library with <c>convertToCbz</c></param>
/// <param name="LibraryName">Its name</param>
/// <param name="Reason">What is wrong and what the server does instead, in words (English, as logged)</param>
/// <param name="Code">What is wrong, one of <see cref="ConversionTargetCodes"/> (the browser shows it in its language)</param>
/// <param name="Folder">The write folder that does not exist (<see cref="ConversionTargetCodes.WriteFolderMissing"/>)</param>
public sealed record ConversionTargetProblem(string LibraryId, string LibraryName, string Reason, string Code, string? Folder);

/// <summary>Why a library that converts to CBZ cannot store the CBZs as books (<see cref="ConversionTargetProblem.Code"/>)</summary>
public static class ConversionTargetCodes
{
    /// <summary>The library is read-only and has no write folder</summary>
    public const string ReadOnly = "READ_ONLY";

    /// <summary>The library is unavailable (its folder is gone)</summary>
    public const string Unavailable = "UNAVAILABLE";

    /// <summary>Its write folder does not exist</summary>
    public const string WriteFolderMissing = "WRITE_FOLDER_MISSING";
}

/// <summary>How large the pages of a smaller copy are (docs/architecture.md, "Smaller copies")</summary>
public enum SmallerPages
{
    /// <summary>Every page keeps its size</summary>
    Same,

    /// <summary>Pages far larger than an ordinary scan get its size</summary>
    Reduced,

    /// <summary>Pages fill the height of a 4K screen and no more: for the smallest file</summary>
    Smallest,
}
