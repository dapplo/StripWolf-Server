
namespace StripWolf.Server.Application.Configuration;

/// <summary>
/// Settings of section <c>StripWolf</c> (environment variables <c>StripWolf__Name</c>). Bound once at startup with the
/// configuration binder source generator (no reflection) and registered as a singleton.
/// </summary>
public sealed class StripWolfOptions
{
    /// <summary>The configuration section name</summary>
    public const string Section = "StripWolf";

    /// <summary>
    /// Folder of <c>stripwolf.db</c>, <c>thumbnails/</c> and <c>secret.key</c>; created when missing. A relative path is relative to
    /// the content root (the executable's folder when published, see <c>Program.cs</c>)
    /// </summary>
    public string DataPath { get; set; } = "./data";

    /// <summary>Creates the first admin on an empty database (together with <see cref="AdminPassword"/>)</summary>
    public string? AdminEmail { get; set; }

    /// <summary>Password of the admin created from <see cref="AdminEmail"/></summary>
    public string? AdminPassword { get; set; }

    /// <summary>
    /// A lost admin password: with this set, a start writes a one-time code to the log and to <c>password-reset-code.txt</c> in the
    /// data folder, and the sign-in page's "Lost your password?" sets a new admin password with it. To be removed afterwards.
    /// </summary>
    public bool ResetAdminPassword { get; set; }

    /// <summary>
    /// While the server prepares its start (database check, restore, the copy before an upgrade, migrations), a small page on the
    /// same addresses says that it is starting and API calls get 503 with <c>Retry-After</c> (docs/backup.md, "Starting page")
    /// </summary>
    public bool StartingPage { get; set; } = true;

    /// <summary>Scan all libraries when the server starts</summary>
    public bool ScanOnStartup { get; set; } = true;

    /// <summary>Bounding box of generated covers (300 × 300 like Komga's default: the longest edge is 300 pixels)</summary>
    public int ThumbnailWidth { get; set; } = 300;

    /// <summary>Bounding box of generated covers; also the height of read list and collection mosaics</summary>
    public int ThumbnailHeight { get; set; } = 300;

    /// <summary>Larger images are refused for decoding (decompression-bomb guard)</summary>
    public long MaxImagePixels { get; set; } = 100_000_000;

    /// <summary>Concurrent image decode/encode operations</summary>
    public int ImageWorkers { get; set; } = 2;

    /// <summary>
    /// Books a scan analyzes at the same time (reading the file, hashing it, parsing ComicInfo; their cover thumbnails still share
    /// the <see cref="ImageWorkers"/> slots). 0: the number of processors, at most 4.
    /// </summary>
    public int ScanWorkers { get; set; }

    /// <summary>
    /// How much of the machine the barcode search and the OCR may use (<see cref="SearchSpeeds"/>):
    /// <c>QUIET</c> (the default) one book at a time, <c>BALANCED</c> as many books as half the processors, <c>FAST</c> all processors
    /// but one. The OCR reads fewer at the same time on a machine with little memory, and readers come first at every speed
    /// (<see cref="Identification.IdentificationWorkers"/>). Quiet by default since a Synology shut itself down at 95 °C after hours of
    /// balanced searching (2026-12-21): a small NAS cools a whole collection's first pass badly; the time slot gives the night more.
    /// </summary>
    public string IdentificationSpeed { get; set; } = SearchSpeeds.Quiet;

    /// <summary>
    /// The most of all processors the server uses, in percent (10 to 99), while background work runs: it rests when the server used more
    /// (<see cref="Infrastructure.CpuLimiter"/>). 100 (the default) or 0: no limit. Reading never waits for it.
    /// </summary>
    public int CpuLimitPercent { get; set; } = 100;

    /// <summary>
    /// The temperature guard (<see cref="Infrastructure.TemperatureGuard"/>): background work slows down from
    /// <see cref="HeatSlowCelsius"/> and pauses from <see cref="HeatPauseCelsius"/> on, and goes on by itself once the processor has
    /// cooled down. On by default; it does nothing where no temperature can be read.
    /// </summary>
    public bool HeatGuard { get; set; } = true;

    /// <summary>From this processor temperature on (°C) background work runs one book at a time with rests; 0: 20 °C below the limit (75 °C on a Synology)</summary>
    public int HeatSlowCelsius { get; set; }

    /// <summary>From this processor temperature on (°C) background work pauses; 0: 10 °C below the limit (85 °C on a Synology)</summary>
    public int HeatPauseCelsius { get; set; }

    /// <summary>Degrees the temperature must fall below a threshold before the guard steps back (so it does not switch every few seconds)</summary>
    public int HeatCoolDownCelsius { get; set; } = 5;

    /// <summary>
    /// The sensor the guard goes by, as the Server page lists it (<c>hwmon:coretemp/temp1</c>); empty: the hottest processor sensor
    /// </summary>
    public string? HeatSensor { get; set; }

    /// <summary>
    /// Where a Synology's fan profiles are mounted into the container (<c>/usr/syno/etc.defaults/scemd.xml</c>, read-only): the guard
    /// then keeps away from the temperature at which the Synology shuts itself down. Without it the guard assumes 95 °C (or the
    /// sensor's lower critical temperature).
    /// </summary>
    public string? HeatLimitsFile { get; set; } = "/synology/scemd.xml";

    /// <summary>
    /// A time slot of every day with a speed of its own (<see cref="IdentificationSlotSpeed"/>), written <c>HH:mm-HH:mm</c> in the
    /// server's time zone (the <c>TZ</c> variable of the container), over midnight when it ends before it starts
    /// (<c>23:00-07:00</c>); null or empty: none (<see cref="Identification.DailyTimeRange"/>)
    /// </summary>
    public string? IdentificationSlot { get; set; }

    /// <summary>The identification speed inside <see cref="IdentificationSlot"/> (<see cref="SearchSpeeds"/>)</summary>
    public string IdentificationSlotSpeed { get; set; } = SearchSpeeds.Fast;

    /// <summary>
    /// While the barcode search or the OCR searches a book, the operating system already reads the next one into its file cache
    /// (<see cref="Identification.BookReadAhead"/>; Linux only). Off by default: it reads whole files where the search needs a few
    /// pages, which helps on hard disks that seek for every page and costs time on disks that do not. The identification test
    /// measures it on the library's disks.
    /// </summary>
    public bool IdentificationReadAhead { get; set; }

    /// <summary>
    /// The server's own barcode and text searches rest while a helper (docs/helpers.md) has books: the server stays cool, the helper
    /// does the work alone. Off: they share it.
    /// </summary>
    public bool HelpersReplaceServer { get; set; }

    /// <summary>
    /// Books a scan reads from disk at the same time (the one sequential read per book that hashes it or reads it through), out of
    /// its <see cref="ScanWorkers"/>; the analysis and the covers still run <see cref="ScanWorkers"/> at a time. Spinning disks
    /// may stream one file each best (a two-disk mirror serves two reads at once, one per disk, and more make the disks seek between
    /// files), but on a disk that answers several requests at once a limit makes the scan slower: on the request-limited disk of
    /// docs/benchmarks.md a limit of 2 took 170 s instead of 45 s. 0 (the default): no limit, every scan worker reads when it wants to.
    /// </summary>
    public int ScanDiskReads { get; set; }

    /// <summary>
    /// Size in KiB of each read of a scan's whole-file read of a book (the read that hashes it or reads it through), 64 to 16,384.
    /// Larger reads mean fewer requests to the disk; 1,024 (the default) took a request-limited disk from 75 to 44 s per 1,000 books
    /// compared with 128 (docs/benchmarks.md). A library may set its own (<c>scanReadKilobytes</c>); a test run measures it
    /// (docs/scan-speed.md).
    /// </summary>
    public int ScanReadKilobytes { get; set; } = 1024;

    /// <summary>
    /// A page image counts as repeated (a scanner's credit page, a publisher's advert) when it is in at least this many different
    /// books (identical files count once) of the libraries with the option <c>hashPages</c>; only such pages are hashed and listed
    /// (docs/architecture.md, "Repeated pages"). Default 3, at least 2.
    /// </summary>
    public int RepeatedPageMinBooks { get; set; } = 3;

    /// <summary>
    /// Longest time the hashing and analysis of one book may take (a hang guard for a stalled network share: the book ends as ERROR
    /// and the scan goes on); 0 or less: no limit
    /// </summary>
    public int AnalysisTimeoutMinutes { get; set; } = 30;

    /// <summary>The effective number of <see cref="ScanWorkers"/></summary>
    public int EffectiveScanWorkers => ScanWorkersFor(Environment.ProcessorCount);

    /// <summary><see cref="ScanWorkers"/> on a machine with <paramref name="processors"/> processors (at most 16 when set)</summary>
    public int ScanWorkersFor(int processors) => ScanWorkers > 0 ? Math.Min(ScanWorkers, 16) : Math.Clamp(processors, 1, 4);

    /// <summary>
    /// When not empty, library roots must be inside one of these folders. When empty, any existing folder outside the data folder
    /// is allowed.
    /// </summary>
    public List<string> LibraryRoots { get; set; } = [];

    /// <summary>Maximum request body size in bytes (JSON bodies; poster uploads have their own limit)</summary>
    public long MaxRequestBodyBytes { get; set; } = 1024 * 1024;

    /// <summary>Maximum size of an uploaded poster image (<c>POST .../thumbnails</c>, admins only)</summary>
    public long ThumbnailUploadMaxBytes { get; set; } = 5 * 1024 * 1024;

    /// <summary>Archives kept open for page streaming</summary>
    public int OpenArchives { get; set; } = 4;

    /// <summary>An open archive unused for this many seconds is closed</summary>
    public int ArchiveIdleSeconds { get; set; } = 120;

    /// <summary>Lifetime of a browser session without "remember me" (hours)</summary>
    public int SessionHours { get; set; } = 12;

    /// <summary>Lifetime of a "remember me" browser session (days)</summary>
    public int RememberMeDays { get; set; } = 30;

    /// <summary>Minimum length of new passwords</summary>
    public int MinPasswordLength { get; set; } = 8;

    /// <summary>
    /// PBKDF2 iterations for new password hashes. Do not lower it in production: 600 000 is the OWASP recommendation for
    /// PBKDF2-HMAC-SHA256 (the integration tests lower it to stay fast). Existing hashes keep the count they were made with.
    /// </summary>
    public int PasswordIterations { get; set; } = 600_000;

    /// <summary>Largest uploaded book file (bytes)</summary>
    public long UploadMaxBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>Preferred and largest chunk of a resumable upload (<c>PATCH /api/stripwolf/v1/uploads/{id}</c>), bytes</summary>
    public int UploadChunkBytes { get; set; } = 8 * 1024 * 1024;

    /// <summary>Open upload sessions per user</summary>
    public int UploadSessionsPerUser { get; set; } = 3;

    /// <summary>Open upload sessions on the whole server</summary>
    public int UploadSessionsTotal { get; set; } = 20;

    /// <summary>An upload session that receives nothing for this many hours is deleted with its temp file</summary>
    public double UploadIdleHours { get; set; } = 24;

    /// <summary>Free space (bytes) that must stay on the data and library volumes after an upload; sessions and chunks are refused (507) below it</summary>
    public long UploadReserveBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>Uploads verified and stored at the same time (hashing and analyzing the file); more wait</summary>
    public int UploadWorkers { get; set; } = 2;

    /// <summary>Days the originals of placed imports are kept in the import folder's <c>.imported</c> folder (docs/imports.md); 0 deletes them right away</summary>
    public int ImportKeepOriginalsDays { get; set; } = 10;

    /// <summary>Seconds a file in an import folder must stay unchanged (size and time) before it is imported: a copy or download is done</summary>
    public int ImportSettleSeconds { get; set; } = 60;

    /// <summary>Long edge (pixels) of a rendered PDF page; capped by <see cref="MaxImagePixels"/></summary>
    public int PdfRenderLongEdge { get; set; } = 2000;

    /// <summary>JPEG quality of rendered PDF pages (1-100)</summary>
    public int PdfJpegQuality { get; set; } = 88;

    /// <summary>PDFs with more pages are not analyzed (ERROR)</summary>
    public int PdfMaxPages { get; set; } = 5000;

    /// <summary>A PDF page that takes longer to render for a reader or a cover is refused</summary>
    public int PdfRenderTimeoutSeconds { get; set; } = 30;

    /// <summary>A PDF page that takes longer to render for a conversion to CBZ (or barcode and OCR work) is refused</summary>
    public int PdfConversionRenderTimeoutSeconds { get; set; } = 120;

    /// <summary>Size limit of the rendered PDF page cache (<c>DataPath/cache/pages</c>), least recently used pages are deleted beyond it</summary>
    public long PageCacheMaxBytes { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>Size limit of the CBZ files made from PDFs and EPUBs (<c>DataPath/cache/converted</c>), least recently used deleted beyond it</summary>
    public long ConvertedCacheMaxBytes { get; set; } = 5L * 1024 * 1024 * 1024;

    /// <summary>Conversions requested by readers and clients waiting at most; more requests answer 503 (background conversions do not count)</summary>
    public int ConversionQueueMax { get; set; } = 100;

    /// <summary>
    /// Free space (bytes) that must stay on the volumes a conversion writes to (the conversion temp folder, the converted cache, the
    /// library's write folder) after its CBZ; below it the conversions pause instead of failing and go on once there is room again
    /// </summary>
    public long ConversionReserveBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>
    /// Convert every comic PDF and EPUB to CBZ right after a scan (one at a time, at the lowest priority): into the library's
    /// write folder when it has one (<c>convertToCbz</c>, the default for new libraries with a write folder or writable root), else ahead of
    /// time into the converted cache. False: only on demand, and new libraries do not convert to CBZ unless asked.
    /// </summary>
    public bool ConvertOnScan { get; set; } = true;

    /// <summary>
    /// The address apps should use to reach this server (e.g. <c>https://comics.example.org</c>): the default of pairing links and
    /// <c>publicUrl</c> of <c>capabilities</c>. Unset: the address the browser used.
    /// </summary>
    public string? PublicUrl { get; set; }

    /// <summary>How long a pairing code works (1 to 60 minutes)</summary>
    public int PairingMinutes { get; set; } = 5;

    /// <summary>How long a setup link works, with which a new user chooses their own password (1 to 30 days)</summary>
    public int SetupLinkDays { get; set; } = 7;

    /// <summary>The server's name shown to apps after pairing</summary>
    public string ServerName { get; set; } = "StripWolf Server";

    /// <summary>
    /// Seconds without any request or background work (scan, analysis, conversion) after which the server gives memory back to the
    /// operating system once: unused archives and database connections are closed, caches emptied, the managed heap compacted and
    /// the native heap trimmed (see <c>Infrastructure/IdleTrimmer.cs</c>). 0 turns it off.
    /// </summary>
    public int IdleTrimSeconds { get; set; } = 60;

    /// <summary>
    /// Whether the database and its write-ahead log stay in the operating system's file cache when the server gives memory back
    /// (idle trim and "Free memory now"). On (the default) the admin pages and searches stay fast; off, the container's memory figure
    /// drops by up to the database size, but the first pages after a trim read the database back from disk (on a slow NAS disk the
    /// library totals took 70 to 90 s). The kernel frees cached file pages by itself when memory runs short.
    /// </summary>
    public bool KeepDatabaseCached { get; set; } = true;

    /// <summary>
    /// Milliseconds after the last read request (GET, HEAD) during which background work makes way for people (see <c>Infrastructure/ServerActivity.cs</c>):
    /// a scan analyzes one book at a time instead of <see cref="ScanWorkers"/>. A read request in progress always counts. 0 turns it off.
    /// </summary>
    public int InteractiveQuietMilliseconds { get; set; } = 2000;

    /// <summary>Open event streams (<c>GET /sse/v1/events</c>) per user at most; more answer 429</summary>
    public int EventStreamsPerUser { get; set; } = 4;

    /// <summary>Open event streams in total at most; more answer 429</summary>
    public int EventStreamsTotal { get; set; } = 64;

    /// <summary>Reverse proxy support (<c>X-Forwarded-For</c>, <c>X-Forwarded-Proto</c>); off by default</summary>
    public ForwardedHeadersSettings ForwardedHeaders { get; set; } = new();

    /// <summary>The access log of requests without a signed-in user (docs/access-log.md)</summary>
    public AccessLogSettings AccessLog { get; set; } = new();

    /// <summary>Looking up book metadata by ISBN in online catalogues (library option <c>lookupIsbnMetadata</c>, docs/isbn-lookup.md)</summary>
    public IsbnLookupSettings IsbnLookup { get; set; } = new();

    /// <summary>Text recognition of imprint pages (library option importOcrIsbn, docs/ocr.md)</summary>
    public OcrSettings Ocr { get; set; } = new();

    /// <summary>Backups of the database (docs/backup.md)</summary>
    public BackupSettings Backup { get; set; } = new();

    /// <summary>The check for new versions and the self-update of the standalone downloads (docs/install.md, "Updating")</summary>
    public UpdateSettings Update { get; set; } = new();
}

/// <summary>Settings of the update check (section <c>StripWolf:Update</c>, docs/install.md, "Updating")</summary>
public sealed class UpdateSettings
{
    /// <summary>Ask GitHub every 12 hours (and on the Server page's "Check now") whether a newer version was released</summary>
    public bool Check { get; set; } = true;

    /// <summary>
    /// Offer pre-releases (every merge to main) too. A server that runs a pre-release is offered the newer pre-releases either way: it
    /// stays on the channel it came from until a stable release is installed.
    /// </summary>
    public bool PreReleases { get; set; }

    /// <summary>
    /// After installing an update, the standalone server starts the new version itself (in the same process on Linux and macOS, so a
    /// terminal, systemd or launchd keep it). false: it exits with <c>UpdateExitCode</c> and leaves the start to a service manager
    /// that restarts it, such as NSSM on Windows. Container-only.
    /// </summary>
    public bool Relaunch { get; set; } = true;

    /// <summary>The GitHub repository whose releases are the updates (<c>owner/name</c>). Container-only</summary>
    public string Repository { get; set; } = "dapplo/StripWolf-Server";

    /// <summary>The GitHub API the releases are read from (for tests and GitHub Enterprise). Container-only</summary>
    public string ApiUrl { get; set; } = "https://api.github.com";
}

/// <summary>Settings of the database backups (section <c>StripWolf:Backup</c>, docs/backup.md)</summary>
public sealed class BackupSettings
{
    /// <summary>
    /// Folder of the backups; empty: <c>backups</c> in the data folder. Best on another disk or share than the data folder (a backup
    /// on the same disk does not survive that disk). A relative path is relative to the data folder.
    /// </summary>
    public string? Path { get; set; }

    /// <summary>Back up on a schedule (backups before upgrades and on request are made either way)</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Hours between scheduled backups (1 to 24); a backup is skipped while nothing changed, but one is made at least once a day</summary>
    public int IntervalHours { get; set; } = 6;

    /// <summary>Every backup of the last this many hours is kept</summary>
    public int KeepHours { get; set; } = 24;

    /// <summary>Then the newest backup of each of the last this many days</summary>
    public int KeepDays { get; set; } = 7;

    /// <summary>Then the newest backup of each of the last this many weeks</summary>
    public int KeepWeeks { get; set; } = 5;

    /// <summary>Then the newest backup of each of the last this many months</summary>
    public int KeepMonths { get; set; } = 6;

    /// <summary>The backups made before upgrades (a new server version) are kept apart: this many of the newest</summary>
    public int KeepUpgrades { get; set; } = 3;

    /// <summary>
    /// Check the database file before the server opens it (<c>PRAGMA quick_check</c>) when the last stop did not close it cleanly (a
    /// write-ahead log was left: a crash, a kill, a power cut). After a clean stop only the daily check runs, in the background.
    /// </summary>
    public bool CheckOnStart { get; set; } = true;

    /// <summary>
    /// Restore without asking when the database is missing or damaged at start: <c>latest</c> (the newest good backup) or the file
    /// name of a backup. Empty (the default): the server waits on its recovery page for an admin to choose.
    /// </summary>
    public string? RestoreFrom { get; set; }
}

/// <summary><c>StripWolf:Ocr</c></summary>
public sealed class OcrSettings
{
    /// <summary>
    /// The folder with the models (<c>PP-OCRv6_det_small_int8.onnx</c> and <c>PP-OCRv6_rec_tiny.onnx</c>); empty: the <c>ocr</c>
    /// folder next to the server binary, where the build puts them
    /// </summary>
    public string? ModelPath { get; set; }

    /// <summary>
    /// The threads one page is read with. 1 (default): the work stays on one background thread of low priority; more threads read a
    /// page faster but run at normal priority (ONNX Runtime's own threads)
    /// </summary>
    public int Threads { get; set; } = 1;

    /// <summary>The most pages of text read per book before it gives up (each takes about a second, longer on a small NAS)</summary>
    public int MaxTextPages { get; set; } = 3;

    /// <summary>
    /// The long edge, in pixels, a page is scaled to for finding its lines (default 1280). Memory during a read grows with its
    /// square; small print may need more, a small NAS may want less (at least 320)
    /// </summary>
    public int DetectionSide { get; set; } = ITextReader.MaxDetectionSide;
}

/// <summary><c>StripWolf:IsbnLookup</c></summary>
public sealed class IsbnLookupSettings : ICatalogueSettings
{
    /// <summary>
    /// The catalogues to ask about an ISBN whose registration group has no list of its own (<see cref="SourcesByGroup"/>), in this
    /// order (a value from an earlier one wins): <c>DNB</c>, <c>BNF</c>, <c>KB</c>, <c>LOC</c>, <c>OPENLIBRARY</c>, <c>GOOGLEBOOKS</c>.
    /// Empty: <c>OPENLIBRARY</c>, <c>GOOGLEBOOKS</c>. Unknown names are logged and skipped.
    /// </summary>
    public List<string> Sources { get; set; } = [];

    /// <summary>
    /// The catalogues per ISBN prefix (registration group, "9783" or "978-3"), each replacing the built-in list of that prefix
    /// (978-3 DNB; 978-2 and 979-10 BnF; 978-90 and 978-94 KB; 978-0, 978-1 and 979-8 Library of Congress; each followed by Open Library and Google Books).
    /// The longest matching prefix wins. An empty list (or the value <c>NONE</c>) asks nobody for that group.
    /// </summary>
    public Dictionary<string, List<string>> SourcesByGroup { get; set; } = [];

    /// <summary>Optional Google Books API key (without one, Google's anonymous daily quota applies)</summary>
    public string? GoogleBooksApiKey { get; set; }

    /// <summary>Optional contact address sent in the User-Agent (Open Library asks for one and then allows more requests)</summary>
    public string? ContactEmail { get; set; }

    /// <summary>
    /// An API token of a (free) metron.cloud account (account page, "API tokens"): with it, books without an ISBN are looked up by the
    /// UPC of their barcode (docs/isbn-lookup.md, "UPC lookup"). Sent only to metron.cloud, over HTTPS, as <c>Authorization: Bearer</c>.
    /// Wins over <see cref="MetronUsername"/> and <see cref="MetronPassword"/>; without a token or both of those, Metron is never asked
    /// </summary>
    public string? MetronApiToken { get; set; }

    /// <summary>
    /// The user name of a metron.cloud account, the older way to sign in: used with <see cref="MetronPassword"/> only while no
    /// <see cref="MetronApiToken"/> is set (Metron's own client library dropped user name and password, so a token is preferred)
    /// </summary>
    public string? MetronUsername { get; set; }

    /// <summary>The password of the Metron account (sent only to metron.cloud, over HTTPS, as HTTP Basic authentication)</summary>
    public string? MetronPassword { get; set; }

    /// <summary>
    /// The user name of a (free) comics.org account, the Grand Comics Database, whose issue lists say which numbers of a series exist
    /// (docs/isbn-lookup.md, "Find in catalogue"). Without an account it allows 30 requests an hour, with one 2,000 a day, and only
    /// then the server looks for issue lists by itself (<see cref="FindIssueLists"/>)
    /// </summary>
    public string? GcdUsername { get; set; }

    /// <summary>The password of the comics.org account (sent only to www.comics.org, over HTTPS, as HTTP Basic authentication)</summary>
    public string? GcdPassword { get; set; }

    /// <summary>
    /// With a comics.org account: find the issue lists of numbered series there in the background, by the series' name
    /// (docs/missing-books.md, "Issue lists found by themselves"); false: only when an admin uses "Find in catalogue"
    /// </summary>
    public bool FindIssueLists { get; set; } = true;

    /// <summary>Least time between two requests to the same catalogue (Open Library allows one per second without a contact)</summary>
    public int RequestIntervalMilliseconds { get; set; } = 1100;

    /// <summary>Longest time one request may take</summary>
    public int TimeoutSeconds { get; set; } = 15;

    /// <summary>An ISBN no catalogue knew is asked again after this many days</summary>
    public int NotFoundRetryDays { get; set; } = 30;

    /// <summary>A lookup that failed (network, error answer, rate limit) is tried again after this many hours</summary>
    public int FailedRetryHours { get; set; } = 6;

    /// <summary>
    /// Least time between two background title searches in the same catalogue (library option <c>matchIsbnByTitle</c>,
    /// docs/isbn-lookup.md, "Matching by title"); it doubles after every refusal (up to 64 times) and halves again with every answer.
    /// The DNB refused title searches after a few at 20 s apart, so this stays slow: a person's "Fetch details" and the ISBN lookups
    /// share the catalogue's limits.
    /// </summary>
    public int TitleMatchIntervalSeconds { get; set; } = 60;

    /// <summary>A book whose title search found no sure match (or had nothing to search) is searched again after this many days</summary>
    public int TitleMatchRetryDays { get; set; } = 90;
}

/// <summary><c>StripWolf:AccessLog</c>: who uses the server without being signed in (docs/access-log.md)</summary>
public sealed class AccessLogSettings
{
    /// <summary>Note requests without a signed-in user (one row per address and day); false: note nothing</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Days the rows are kept (1 to 365)</summary>
    public int RetentionDays { get; set; } = 30;
}

/// <summary><c>StripWolf:ForwardedHeaders</c></summary>
public sealed class ForwardedHeadersSettings
{
    /// <summary>Honour <c>X-Forwarded-For</c>/<c>X-Forwarded-Proto</c> from the trusted proxies</summary>
    public bool Enabled { get; set; }

    /// <summary>Addresses of trusted proxies (e.g. <c>172.17.0.1</c>); loopback is always trusted</summary>
    public List<string> KnownProxies { get; set; } = [];

    /// <summary>Networks of trusted proxies in CIDR notation (e.g. <c>172.16.0.0/12</c>)</summary>
    public List<string> KnownNetworks { get; set; } = [];
}
