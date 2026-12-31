namespace StripWolf.Server.Domain;

/// <summary>Library scan interval (Komga's <c>ScanIntervalDto</c>)</summary>
public enum ScanInterval
{
    Disabled,
    Hourly,
    Every6H,
    Every12H,
    Daily,
    Weekly,
}

/// <summary>Which book's cover a series shows when it has no own cover (Komga's <c>SeriesCoverDto</c>)</summary>
public enum SeriesCover
{
    First,
    FirstUnreadOrFirst,
    FirstUnreadOrLast,
    Last,
}

/// <summary>Komga's <c>Library</c> (field order as Komga)</summary>
public sealed record Library
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>The root folder; Komga sends "" to non-admins</summary>
    public string Root { get; init; } = "";
    public bool ImportComicInfoBook { get; init; } = true;
    public bool ImportComicInfoSeries { get; init; } = true;
    public bool ImportComicInfoCollection { get; init; } = true;
    public bool ImportComicInfoReadList { get; init; } = true;
    public bool ImportComicInfoSeriesAppendVolume { get; init; } = true;
    public bool ImportEpubBook { get; init; } = true;
    public bool ImportEpubSeries { get; init; } = true;
    public bool ImportMylarSeries { get; init; } = true;
    public bool ImportLocalArtwork { get; init; } = true;
    public bool ImportBarcodeIsbn { get; init; } = true;
    public bool ScanForceModifiedTime { get; init; }
    public ScanInterval ScanInterval { get; init; } = ScanInterval.Every6H;
    public bool ScanOnStartup { get; init; }
    public bool ScanCbx { get; init; } = true;
    public bool ScanPdf { get; init; } = true;
    public bool ScanEpub { get; init; } = true;
    public IReadOnlyList<string> ScanDirectoryExclusions { get; init; } = [];
    public bool RepairExtensions { get; init; }
    public bool ConvertToCbz { get; init; }
    public bool EmptyTrashAfterScan { get; init; }
    public SeriesCover SeriesCover { get; init; } = SeriesCover.First;
    public bool HashFiles { get; init; } = true;
    public bool HashPages { get; init; }
    public bool HashKoreader { get; init; }
    public bool AnalyzeDimensions { get; init; } = true;
    public string? OneshotsDirectory { get; init; }
    public bool Unavailable { get; init; }

    /// <summary>
    /// StripWolf addition: a "write catalogue" that stores uploaded files. False (the default) is a read-only catalogue: the server
    /// never creates, changes, moves or deletes anything under its root.
    /// </summary>
    public bool Writable { get; init; }

    /// <summary>
    /// StripWolf addition: the library's write folder, an extension of the library outside its root (absolute path, null: none).
    /// Uploads into the library and the CBZs made by <see cref="ConvertToCbz"/> are stored there, so a read-only library can take
    /// them without the server ever writing under its root. Books uploaded there are books of this library (a folder there with the
    /// same path as a series folder of the root belongs to that series); converted CBZs stay hidden in its
    /// <c>.stripwolf-converted</c> folder and serve the book they were made from. Without a write folder a <see cref="Writable"/>
    /// library uses its root.
    /// </summary>
    public string? WritePath { get; init; }

    /// <summary>
    /// StripWolf addition used with <see cref="ConvertToCbz"/>: convert text PDFs too (text EPUBs never are). Only meaningful with
    /// <see cref="IncludeTextBooks"/>: text books that are not included are not in the catalogue, so they are never converted.
    /// </summary>
    public bool ConvertTextBooks { get; init; }

    /// <summary>
    /// StripWolf addition: list text books (text PDFs and EPUBs) like comics (labelled as text, download only). False (the default)
    /// keeps them out of the catalogue: they are on the admins' ignored files list instead.
    /// </summary>
    public bool IncludeTextBooks { get; init; }

    /// <summary>
    /// StripWolf addition: convert solid RAR and 7z archives (CBR/CB7 whose pages can only be decompressed in order, so reading page n
    /// decompresses every page before it) to CBZ like PDFs and comic EPUBs: stored as books with <see cref="ConvertToCbz"/> and a
    /// writable target, else ahead of time into the converted cache (StripWolf:ConvertOnScan). Default true.
    /// </summary>
    public bool ConvertSolidArchives { get; init; } = true;

    /// <summary>
    /// StripWolf addition: watch the root for changes (inotify on Linux) and scan only the changed folders once they have been quiet
    /// for <see cref="WatchSettleSeconds"/>; the scan interval keeps running as a fallback. Default true.
    /// </summary>
    public bool WatchForChanges { get; init; } = true;

    /// <summary>
    /// StripWolf addition used with <see cref="WatchForChanges"/>: how long (seconds, 2 to 3600) nothing may change under a path before
    /// its changes are imported, so files being copied, moved or renamed are not imported half-way. Default 60.
    /// </summary>
    public int WatchSettleSeconds { get; init; } = 60;

    /// <summary>
    /// StripWolf addition: the languages the library's file names are written in (ISO 639-1: de, en, fr, nl). They decide which words
    /// announce a book's number ("Band", "Tome", "Vol.") and whether "ue" matches "ü" when names are read from files without
    /// ComicInfo.xml. Empty (the default): "fits most", every language's rules together.
    /// </summary>
    public IReadOnlyList<string> NamingLanguages { get; init; } = [];

    /// <summary>
    /// StripWolf addition: books with an ISBN get their empty metadata (title, summary, number, release date, authors, the series'
    /// publisher and language) filled from online catalogues (the national library of the ISBN's country, Open Library, Google Books), in the
    /// background; values from ComicInfo.xml and edits always win (docs/isbn-lookup.md). Default false: it sends the ISBNs to
    /// these services.
    /// </summary>
    public bool LookupIsbnMetadata { get; init; }

    /// <summary>
    /// StripWolf addition: books still without an ISBN after the barcode search get the one printed on their imprint page, read by
    /// text recognition (OCR) of the first and last pages that hold only text, in the background at the lowest priority
    /// (docs/ocr.md). Default false: it costs processor time (seconds per text page) and about 150 MB of memory while it runs.
    /// </summary>
    public bool ImportOcrIsbn { get; init; }

    /// <summary>
    /// StripWolf addition: books of this library that a scan reads from disk at the same time (the one whole-file read per book that
    /// hashes it or reads it through; the analysis still runs on every scan worker). For spinning disks: a two-disk mirror may read
    /// fastest with 2 or 1. 0 (the default): the server setting <c>ScanDiskReads</c> (itself 0: no limit). At most 16.
    /// </summary>
    public int ScanDiskReads { get; init; }

    /// <summary>
    /// StripWolf addition: books of this library a scan analyzes at the same time (reading, hashing, ComicInfo, cover). 0 (the
    /// default): the server setting <c>ScanWorkers</c> (itself 0: the number of processors, at most 4). At most 16. A test run
    /// (docs/scan-speed.md) measures which value is fastest for the disks of the library.
    /// </summary>
    public int ScanWorkers { get; init; }

    /// <summary>
    /// StripWolf addition: the size in KiB of each read of a scan's whole-file read of a book (64 to 16,384). 0 (the default): the
    /// server setting <c>ScanReadKilobytes</c> (itself 1,024).
    /// </summary>
    public int ScanReadKilobytes { get; init; }

    /// <summary>
    /// StripWolf addition: the order of this library's background work against that of other libraries (file hashing, conversions to
    /// CBZ, barcode and OCR searches, repeated pages, panels): <see cref="LibraryPriority.High"/> first, <see cref="LibraryPriority.Low"/>
    /// last; libraries of the same priority keep the order their work was queued in. It never moves work across tiers (a scan still
    /// goes before any hashing) and does not touch what people ask for (reading, a requested conversion). Default 0 (normal).
    /// </summary>
    public int BackgroundPriority { get; init; }

    /// <summary>
    /// StripWolf addition: the server writes the details of the library's books and series into the books' files by itself
    /// (docs/comicinfo.md, "Writing details into the files"): the ComicInfo.xml of each CBZ it may change (the write folder, or a
    /// writable library), or of the CBZ it keeps of another format. Default false: it changes the comic files.
    /// </summary>
    public bool WriteDetailsToFiles { get; init; }

    /// <summary>
    /// StripWolf addition: books still without an ISBN or issue UPC after the barcode and OCR searches are searched by their title in
    /// the national library of their language (German DNB, French BnF, Dutch KB), slowly in the background; only a sure match (the
    /// first candidate with a score of at least 14: its title, and its series and number or publisher) becomes the
    /// book's ISBN, with the source <see cref="IsbnSources.Matched"/>, which a later barcode or OCR find replaces (docs/isbn-lookup.md,
    /// "Matching by title"). Default false: it sends the titles to these catalogues.
    /// </summary>
    public bool MatchIsbnByTitle { get; init; }

    /// <summary>
    /// StripWolf addition used with <see cref="ConvertToCbz"/>: convert the other RAR, 7z and TAR archives (CBR/CB7/CBT that are not solid)
    /// to CBZ too, their pages copied unchanged. They are read as fast as a CBZ, so only the stored CBZ is of use (it holds the book's details,
    /// and can replace the original): never into the converted cache. Default false: it needs the space of the library again.
    /// </summary>
    public bool ConvertArchives { get; init; }

    /// <summary>StripWolf addition: what the folders stand for (docs/folder-structure.md); changed with <see cref="LibraryUpdate.FolderRules"/></summary>
    public FolderRules FolderRules { get; init; } = FolderRules.Default;

    /// <summary>StripWolf addition: where new series get their folder (docs/folder-structure.md, "Arranging the files"); changed with <see cref="LibraryUpdate.FolderTarget"/></summary>
    public FolderTarget FolderTarget { get; init; }
}

/// <summary>Body of <c>POST /api/v1/libraries</c>; omitted fields take Komga's defaults</summary>
public sealed record LibraryCreation
{
    public string Name { get; init; } = "";
    public string Root { get; init; } = "";
    public bool ImportComicInfoBook { get; init; } = true;
    public bool ImportComicInfoSeries { get; init; } = true;
    public bool ImportComicInfoCollection { get; init; } = true;
    public bool ImportComicInfoReadList { get; init; } = true;
    public bool ImportComicInfoSeriesAppendVolume { get; init; } = true;
    public bool ImportEpubBook { get; init; } = true;
    public bool ImportEpubSeries { get; init; } = true;
    public bool ImportMylarSeries { get; init; } = true;
    public bool ImportLocalArtwork { get; init; } = true;
    public bool ImportBarcodeIsbn { get; init; } = true;
    public bool ScanForceModifiedTime { get; init; }
    public ScanInterval ScanInterval { get; init; } = ScanInterval.Every6H;
    public bool ScanOnStartup { get; init; }
    public bool ScanCbx { get; init; } = true;
    public bool ScanPdf { get; init; } = true;
    public bool ScanEpub { get; init; } = true;
    public IReadOnlyList<string> ScanDirectoryExclusions { get; init; } = [];
    public bool RepairExtensions { get; init; }
    /// <summary>
    /// Komga's flag (see <see cref="Library.ConvertToCbz"/>). Absent (null): true when the server converts on scan
    /// (StripWolf:ConvertOnScan) and a writable place for the CBZs exists (<see cref="WritePath"/> or
    /// <see cref="Writable"/>), else false.
    /// </summary>
    public bool? ConvertToCbz { get; init; }
    public bool EmptyTrashAfterScan { get; init; }
    public SeriesCover SeriesCover { get; init; } = SeriesCover.First;
    public bool HashFiles { get; init; } = true;
    public bool HashPages { get; init; }
    public bool HashKoreader { get; init; }
    public bool AnalyzeDimensions { get; init; } = true;
    public string? OneshotsDirectory { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.Writable"/> (default false)</summary>
    public bool Writable { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.WritePath"/></summary>
    public string? WritePath { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ConvertTextBooks"/> (default false)</summary>
    public bool ConvertTextBooks { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.IncludeTextBooks"/> (default false)</summary>
    public bool IncludeTextBooks { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ConvertSolidArchives"/> (default true)</summary>
    public bool ConvertSolidArchives { get; init; } = true;

    /// <summary>StripWolf addition: see <see cref="Library.WatchForChanges"/> (default true)</summary>
    public bool WatchForChanges { get; init; } = true;

    /// <summary>StripWolf addition: see <see cref="Library.WatchSettleSeconds"/> (default 60)</summary>
    public int WatchSettleSeconds { get; init; } = 60;

    /// <summary>StripWolf addition: see <see cref="Library.NamingLanguages"/> (default empty: "fits most")</summary>
    public IReadOnlyList<string> NamingLanguages { get; init; } = [];

    /// <summary>StripWolf addition: see <see cref="Library.LookupIsbnMetadata"/> (default false)</summary>
    public bool LookupIsbnMetadata { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ImportOcrIsbn"/> (default false)</summary>
    public bool ImportOcrIsbn { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ScanDiskReads"/> (default 0: the server setting)</summary>
    public int ScanDiskReads { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ScanWorkers"/> (default 0: the server setting)</summary>
    public int ScanWorkers { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ScanReadKilobytes"/> (default 0: the server setting)</summary>
    public int ScanReadKilobytes { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.BackgroundPriority"/> (default 0: normal)</summary>
    public int BackgroundPriority { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.WriteDetailsToFiles"/> (default false)</summary>
    public bool WriteDetailsToFiles { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.MatchIsbnByTitle"/> (default false)</summary>
    public bool MatchIsbnByTitle { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ConvertArchives"/> (default false)</summary>
    public bool ConvertArchives { get; init; }
}

/// <summary>
/// Body of <c>PATCH /api/v1/libraries/{id}</c>: null/absent fields are kept; <see cref="ScanDirectoryExclusions"/> and
/// <see cref="OneshotsDirectory"/> distinguish absent from an explicit null (which clears them), as in Komga.
/// </summary>
public sealed record LibraryUpdate
{
    public string? Name { get; init; }
    public string? Root { get; init; }
    public bool? ImportComicInfoBook { get; init; }
    public bool? ImportComicInfoSeries { get; init; }
    public bool? ImportComicInfoCollection { get; init; }
    public bool? ImportComicInfoReadList { get; init; }
    public bool? ImportComicInfoSeriesAppendVolume { get; init; }
    public bool? ImportEpubBook { get; init; }
    public bool? ImportEpubSeries { get; init; }
    public bool? ImportMylarSeries { get; init; }
    public bool? ImportLocalArtwork { get; init; }
    public bool? ImportBarcodeIsbn { get; init; }
    public bool? ScanForceModifiedTime { get; init; }
    public ScanInterval? ScanInterval { get; init; }
    public bool? ScanOnStartup { get; init; }
    public bool? ScanCbx { get; init; }
    public bool? ScanPdf { get; init; }
    public bool? ScanEpub { get; init; }
    public Optional<IReadOnlyList<string>?> ScanDirectoryExclusions { get; init; }

    public bool? RepairExtensions { get; init; }
    public bool? ConvertToCbz { get; init; }
    public bool? EmptyTrashAfterScan { get; init; }
    public SeriesCover? SeriesCover { get; init; }
    public bool? HashFiles { get; init; }
    public bool? HashPages { get; init; }
    public bool? HashKoreader { get; init; }
    public bool? AnalyzeDimensions { get; init; }
    public Optional<string?> OneshotsDirectory { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.Writable"/></summary>
    public bool? Writable { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.WritePath"/>; absent keeps it, null (or "") clears it</summary>
    public Optional<string?> WritePath { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ConvertTextBooks"/></summary>
    public bool? ConvertTextBooks { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.IncludeTextBooks"/></summary>
    public bool? IncludeTextBooks { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ConvertSolidArchives"/></summary>
    public bool? ConvertSolidArchives { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.WatchForChanges"/></summary>
    public bool? WatchForChanges { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.WatchSettleSeconds"/></summary>
    public int? WatchSettleSeconds { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.NamingLanguages"/>; absent or null keeps them, empty means "fits most"</summary>
    public IReadOnlyList<string>? NamingLanguages { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.LookupIsbnMetadata"/></summary>
    public bool? LookupIsbnMetadata { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ImportOcrIsbn"/></summary>
    public bool? ImportOcrIsbn { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ScanDiskReads"/></summary>
    public int? ScanDiskReads { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ScanWorkers"/></summary>
    public int? ScanWorkers { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ScanReadKilobytes"/></summary>
    public int? ScanReadKilobytes { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.BackgroundPriority"/></summary>
    public int? BackgroundPriority { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.WriteDetailsToFiles"/></summary>
    public bool? WriteDetailsToFiles { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.MatchIsbnByTitle"/></summary>
    public bool? MatchIsbnByTitle { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.ConvertArchives"/></summary>
    public bool? ConvertArchives { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.FolderRules"/></summary>
    public FolderRules? FolderRules { get; init; }

    /// <summary>StripWolf addition: see <see cref="Library.FolderTarget"/></summary>
    public FolderTarget? FolderTarget { get; init; }
}

/// <summary>The values of <see cref="Library.BackgroundPriority"/></summary>
public static class LibraryPriority
{
    /// <summary>The library's background work goes before that of normal and low libraries</summary>
    public const int High = 1;

    /// <summary>The default</summary>
    public const int Normal = 0;

    /// <summary>The library's background work waits for that of every other library</summary>
    public const int Low = -1;

    /// <summary>A valid value</summary>
    public static bool IsValid(int priority) => priority is >= Low and <= High;

    /// <summary>The error for an invalid value, null when it is valid</summary>
    public static string? Validate(int? priority) =>
        priority is null || IsValid(priority.Value) ? null : "backgroundPriority must be -1 (low), 0 (normal) or 1 (high)";
}
