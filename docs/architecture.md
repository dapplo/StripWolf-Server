# Architecture

StripWolf Server serves a comic collection to Komga clients (through a Komga-compatible REST API), to the StripWolf app and to
the browser (a Blazor WebAssembly reader), both through the StripWolf API. Goals, in this order: **secure, fast, small**.
To find the place for a change, start with the [developer guide](developer-guide.md).

## Projects

The server is a hexagon (ports and adapters), as in [dapplo/Lernkicker](https://github.com/dapplo/Lernkicker): the domain and
the use cases in the middle, everything that touches a database, a file, a library or HTTP in an adapter around them.
Dependencies point inwards only; `tests/StripWolf.Server.Tests/ArchitectureTests.cs` checks every project's references.

| Project | Role | May reference (of ours) |
|---|---|---|
| `StripWolf.Formats` | The comic file formats, shared with the StripWolf app as the NuGet package `Dapplo.StripWolf.Formats` ([packages.md](packages.md)): ComicInfo.xml (model, bounded parser, writer, page types), ACBF (parser with panel frames, model and ComicInfo mapping, page matching, rewriter, writer), the EPUB picture-book check and metadata (`Epub/`), natural page order (`Sorting/`), image types and sizes from file headers without ImageSharp (`Images/`), the archive types (`Archives/`: `IComicArchive`, `ComicArchiveEntry`, `ArchiveLimits`, the `ArchiveException`s, the bounded entry stream). A dependency-free kernel every server layer may use | nothing (BCL only) |
| `StripWolf.Archives` | The archive readers, shared with the StripWolf app as the NuGet package `Dapplo.StripWolf.Archives` ([packages.md](packages.md)): ZIP (System.IO.Compression), RAR, 7-Zip and TAR (SharpCompress), with the workarounds for damaged and old files (one broken entry costs that entry, cut-off RARs keep their complete entries, RAR 2.x main-header comments). Used only by the Files adapter | Formats (plus SharpCompress) |
| `StripWolf.Catalogues` | The HTTP client and parsers of the online book catalogues, shared with the StripWolf app as the NuGet package `Dapplo.StripWolf.Catalogues` ([packages.md](packages.md)): book details by ISBN or issue UPC, `docs/isbn-lookup.md`. Used only by the Catalogues adapter; the core sees it as `IBookCatalogues` (Formats) | Formats |
| `StripWolf.Barcodes` | The barcode reader, shared with the StripWolf app as the NuGet package `Dapplo.StripWolf.Barcodes` ([packages.md](packages.md)): `ComicBarcodes` finds the EAN-13 (with its add-on) on a page. Used only by the Imaging adapter | Formats |
| `StripWolf.Ocr` | The text recognition, shared with the StripWolf desktop app as the NuGet package `Dapplo.StripWolf.Ocr` ([packages.md](packages.md)): `PageTextReader` runs the PP-OCR models on ONNX Runtime (its managed part only; the native library comes from the application), `docs/ocr.md`. Used by the Ocr adapter and the self-check | Formats (plus Microsoft.ML.OnnxRuntime.Managed) |
| `StripWolf.Helpers` | A program as a helper of a server ([helpers.md](helpers.md)), shared with the StripWolf desktop app as the NuGet package `Dapplo.StripWolf.Helpers` ([packages.md](packages.md)): the conversation (`HelperProtocol`, `HelperServerClient`), `HelperWorker` and `HelperRunner`, and the searches of one book (`BarcodeSearch`, `TextSearch`), which the server's own runs use too. Its ports `ISearchTools` and `IHelperProgram` are what it needs of the program around it | Formats |
| `StripWolf.Server.Domain` | Read models, enums, constants and rules of the catalogue: books, series, libraries, users, lists, search conditions, file-name rules (`Naming/`), local artwork rules (`Artwork/`) | Formats (otherwise BCL only) |
| `StripWolf.Server.Application` | Use cases and policies: scanning and the task worker (`Scanning/`), conversion, barcodes, ISBN lookup, OCR orchestration, reading and the page and converted caches (`Reading/`), writing details and panels into book files (`FileDetails/`), security (API keys, sessions, pairing, passwords), uploads, configuration (`StripWolfOptions`), `ServiceException` (with `ServiceError`, the HTTP status codes the adapters answer with), `ServerVersion`. Also declares the ports (below). No ASP.NET Core, no SQLite, no third-party library | Domain, Helpers (plus `System.IO.Hashing`) |
| `StripWolf.Server.Persistence` | Driven adapter: SQLite through `Microsoft.Data.Sqlite`, migrations, hand-written SQL, the repositories, search conditions to SQL, ids | Application, Domain |
| `StripWolf.Server.Files` | Driven adapter: comic files. Archives (`Archives/BookArchive.cs` opens ZIP, RAR, 7z and TAR through `StripWolf.Archives`, a standalone ACBF itself), the CBZ repacker, the ACBF archive and rewrite around the Formats parsers, EPUB, PDF (`Pdf/`, PDFium), format detection (with ImageSharp's detectors behind the Formats signatures, `Images/PageSniffer.cs`), hashing, the library walker | Application, Domain (and the Archives package project) |
| `StripWolf.Server.Imaging` | Driven adapter: image decoding, conversion and thumbnails (ImageSharp), the back-cover barcode reader | Application, Domain |
| `StripWolf.Server.Ocr` | Driven adapter: the shared text recognition (`StripWolf.Ocr`) with the server's settings and ONNX Runtime's native library, `docs/ocr.md` | Application, Domain, Ocr (the package) |
| `StripWolf.Server.Catalogues` | Driven adapter: the shared catalogue client (`StripWolf.Catalogues`) with the server's settings, User-Agent and log, `docs/isbn-lookup.md` | Application, Catalogues (the package) |
| `StripWolf.Server.Remotes` | Driven adapter: the HTTP client of remote Komga and StripWolf Servers for the remote sync (`RemoteServerClient`, no redirects, bounded answers), `docs/remote-sync.md` | Application, Domain |
| `StripWolf.Server.Releases` | Driven adapter: the server's own releases from GitHub's REST API and their downloads (`GitHubReleaseFeed`, https only, bounded answers), for the update check and the self-update (docs/install.md, "Updating") | Application, Domain |
| `StripWolf.Server.Web` | HTTP plumbing both APIs share: the authentication handler and policies, the Komga/Spring error body (`Infrastructure/ApiErrors.cs`), security, cache and activity middleware, `PageService` (page and file responses), the multipart upload body, the event hub behind the server-sent events (`Events/`), the search request parser, request helpers | Application, Domain |
| `StripWolf.Server.KomgaApi` | Driving adapter: the Komga API (`/api/v1`, `/api/v2`, `/sse/v1/events`, `/api/logout`), strictly Komga's endpoints and fields (`docs/komga-compatibility.md`). Its own Komga DTOs (`Dtos/`) and JSON context (`Json/`), mapped from the domain by `Endpoints/KomgaMapper.cs` (Riok.Mapperly, source-generated) | Web, Application, Domain (not Contracts) |
| `StripWolf.Server.StripWolfApi` | Driving adapter: the StripWolf API, every route under `/api/stripwolf/v1` (`docs/stripwolf-api.md`): all of Komga's endpoints again plus the StripWolf extras; the server administration under `/api/stripwolf/v1/admin` (the admin API, `Api.AdminPrefix`). DTOs from Contracts and Contracts.Admin, mapped by `ContractMapper.cs` (Mapperly) | Web, Contracts, Contracts.Admin, Application, Domain |
| `StripWolf.Server.Contracts` | Wire DTOs of the StripWolf API (`Komga/`: Komga's DTOs with the StripWolf fields; `StripWolf/`: the extras), with their source-generated `JsonSerializerContext`; shared by the StripWolf API and the browser client, and published as the NuGet package `Dapplo.StripWolf.Server.Contracts` for the StripWolf app ([packages.md](packages.md)). Only what a client needs: no server administration | nothing |
| `StripWolf.Server.Contracts.Admin` | Wire DTOs of the admin API (`/api/stripwolf/v1/admin`: library settings, users, tasks, conversions, imports, syncs, server status and settings, ...) and of the sync source, with `AdminJsonContext`; used only by the StripWolf API and the browser's admin pages, not published, so they change with the server | Contracts |
| `StripWolf.Server.Client` | Blazor WebAssembly UI: browse, read, administer. Calls only `/api/stripwolf/v1` (the admin pages also `/api/stripwolf/v1/admin`); shares display rules with the app through Formats (`BookCovers`: back cover, thickness, wrap-around parts of the 3D book) | Contracts, Contracts.Admin, Formats |
| `StripWolf.Server` | Host and composition root (`Composition.cs`): wires the ports to their adapters, maps both APIs, serves the client, `--self-check`, and `HelperMode/` (this program as a helper of another server, chosen on the first page or started with `helper`, docs/helpers.md) | everything above, ServiceDefaults |
| `StripWolf.Server.ServiceDefaults` | Aspire defaults: OpenTelemetry (only when an OTLP endpoint is set), health checks | nothing |
| `StripWolf.Server.AppHost` | Aspire app host for local development (dashboard) | launches the server |

The two API adapters never reference each other, and no driven adapter references another adapter. File paths in this document
are relative to the folder of the project that holds them (`src/<project>/`).

### Ports

The use cases reach everything outside through interfaces declared in `StripWolf.Server.Application`:

| Port | Purpose | Implemented in |
|---|---|---|
| `I*Repository` (`Persistence/`: `ILibraryRepository`, `ISeriesRepository`, `IBookRepository`, `IReadProgressRepository`, `IUserRepository`, `IThumbnailRepository`, `ISyncRepository`, `IUploadRepository`, `IConversionRepository`, `IBarcodeRepository`, `IOcrRepository`, `IIsbnLookupRepository`, `IDuplicateRepository`, `IPairingRepository`, `IChangeFeedRepository`, `IRemoteSyncRepository`, `ISyncSourceRepository`, `IImportRepository`, `IFileWriteRepository`, ...) | storage | Persistence (`Repositories/`) |
| `IDatabaseMaintenance` | shrink memory, checkpoints, compaction (giving free pages back to the disk), sizes | Persistence (`Database`) |
| `IComicFiles` (with `IComicArchive`) | open, analyze, hash, repack and write comic files, walk library folders | Files (`ComicFiles`) |
| `IPdfRenderer` | PDF page count, page sizes, rendering | Files (`Pdf/PdfService.cs`, PDFium) |
| `IImageProcessor` | decode, convert, thumbnails, mosaics, luminance | Imaging (`ImageService`, ImageSharp) |
| `IBarcodeReader` | EAN-13 (with its add-on) on a cover or an indicia page | Imaging (`BarcodeReader`, `ComicBarcodes.cs`) |
| `ITextRecognition`, `ITextReader` | text lines of a page image | Ocr (`OcrEngine`; `PageTextReader` of the shared `StripWolf.Ocr`) |
| `IBookCatalogues` | book records by ISBN from online catalogues | Catalogues (`ServerCatalogues`, `CatalogueClient` of the package) |
| `IRemoteServers` | libraries, series, books and files of a remote Komga or StripWolf Server | Remotes (`RemoteServerClient`) |
| `ISearchTools` (of `StripWolf.Helpers`) | what the searches of a book need: decoding, the barcode reader, background threads | Application (`SearchTools`, over the ports above) |
| `IHelperServer`, `IHelperProgram`, `IHelperStore` (of `StripWolf.Helpers`) | the server a helper works for, the program it is part of, its settings (docs/helpers.md) | Helpers (`HelperServerClient`), host (`HelperMode/`) |
| `IReleaseFeed` | the server's releases and their files | Releases (`GitHubReleaseFeed`) |
| `IServerInstallation` | how the server was installed; unpacking and checking a new version next to it | host (`Updates/StandaloneInstallation.cs`) |
| `ILibraryEvents` | telling open pages and apps that a library was added, changed or deleted | Web (`Events/EventHub.cs`) |
| `IUploadBody` | the body of an upload request | Web (`Uploads/MultipartUpload.cs`, `HttpUploadBody`) |

Web declares one port of its own, `IStripWolfEventFormat` (the StripWolf-only server-sent events), which the StripWolf API
implements, so the event hub needs no reference to the Contracts.

### Composition

`StripWolf.Server/Composition.cs` is the only place that knows every project: it reads `StripWolfOptions`, opens the database and
registers each repository and port with its adapter, registers the use cases, the authentication scheme and the policies, and adds
both JSON contexts. The pipeline maps the health endpoints, then the Komga API (`KomgaApi.Api.MapKomgaApi`), then the StripWolf
API (`StripWolfApi.Api.MapStripWolfApi`), the client's static files, a JSON 404 for unknown `/api/...` paths and the client's
`index.html` for every other path.

### The two APIs

- The **Komga API** is for Komga clients and stays exactly Komga: no StripWolf field, role, search condition or event leaks into
  it (`tests/StripWolf.Server.Tests/Server/KomgaApiTests.cs`). What it does differently from Komga: `docs/komga-compatibility.md`.
  It has no endpoint for administrators: administration and editing are only in the StripWolf API.
- The **StripWolf API** is complete on its own: everything the StripWolf app and the browser client need, Komga's endpoints
  included, is under `/api/stripwolf/v1` with the StripWolf fields (`docs/stripwolf-api.md`). The browser client calls nothing
  else.
- The **StripWolf app** ([dapplo/StripWolf](https://github.com/dapplo/StripWolf)) uses the StripWolf API for every server whose
  `GET /api/stripwolf/v1/capabilities` answers 200, and the Komga API for real Komga servers.

The server is published with Native AOT into a chiseled `runtime-deps` image (no .NET runtime, no shell, non-root). See `CLAUDE.md` for the AOT rules.
The same native build is also packed as a standalone download per platform (win-x64, linux-x64, linux-arm64, osx-arm64, osx-x64)
by `build/package.sh` and `.github/workflows/release.yml`, see `docs/install.md`. The app host is for development only.

**Listening address**: without `urls`/`--urls`/`ASPNETCORE_URLS`, `ASPNETCORE_HTTP_PORTS` (set by the image) or a Kestrel endpoint,
the server listens on `http://*:25600` (`Configuration/ListenAddress.cs`), every interface as in the image and Komga, so the
StripWolf app on another device can connect; `--urls http://localhost:25600` restricts it to the machine.

## Configuration

Section `StripWolf` (environment: `StripWolf__Name`):

| Key | Default | Meaning |
|---|---|---|
| `DataPath` | `data` next to the published executable (relative paths are relative to the content root: the executable's folder when published, else the working directory); `/data` in the image | `stripwolf.db`, `thumbnails/`, `secret.key` (64 random bytes, mode 600: signs session cookies and keys the API-key HMAC; back it up with the database, losing it invalidates every API key and session) |
| `AdminEmail`, `AdminPassword` | unset | Creates the first admin on an empty database; otherwise the first visitor claims the server in the browser (like Komga) |
| `ResetAdminPassword` | `false` | A lost admin password: a start writes a one-time code to the log and to `password-reset-code.txt` in the data folder; "Lost your password?" on the sign-in page sets a new admin password with it (`docs/api-auth.md`, "A lost admin password"). Remove it afterwards |
| `StartingPage` | `true` | While the server prepares its start (database check, restore, the copy before an upgrade, migrations), a small page on the same addresses says that it is starting and which step it is in, and opens StripWolf once it is ready; API calls get 503 with `Retry-After` (docs/backup.md, "Starting page") |
| `ScanOnStartup` | `true` | Scan all libraries when the server starts |
| `ThumbnailWidth`, `ThumbnailHeight` | 300 × 300 | Bounding box of generated covers: the longest edge is 300 pixels, as Komga's default thumbnail size (JPEG, quality 85, never upscaled); the height is also that of read list and collection mosaics (212 × 300, as Komga). A change applies to covers generated from then on; stored covers are kept (see "Storage") |
| `MaxImagePixels` | 100 000 000 | Larger pages are not decoded whole (decompression-bomb guard); for a cover or a smaller copy they are read scaled down, up to 4 times the limit (see "Smaller copies") |
| `ImageWorkers` | 2 | Concurrent image decode/encode operations of background work (covers of a scan, conversions); requests may use one slot more and go first (see "Readers before background work") |
| `IdentificationSpeed` | `QUIET` | How many books the barcode search and the OCR search at the same time: `QUIET` one (the default since a Synology shut itself down at 95 °C after hours of balanced searching), `BALANCED` half the processors, `FAST` all processors but one (at least two when there are two); the OCR fewer when the server may use little memory (one book per 512 MB after the first GB); one book at a time while someone reads; changed in the browser it counts at the next book (see "Barcodes") |
| `IdentificationSlot` | (none) | A time slot of every day in which `IdentificationSlotSpeed` counts instead of `IdentificationSpeed`, written `HH:mm-HH:mm` (`23:00-07:00`: over midnight), in the server's time zone (the container's `TZ`; the image carries the time zone database); a running search changes over at its next book (`IdentificationWorkers.Speed`) |
| `IdentificationSlotSpeed` | `FAST` | The speed inside `IdentificationSlot`: `QUIET`, `BALANCED` or `FAST` |
| `HelpersReplaceServer` | `false` | While a helper has books to search ([helpers.md](helpers.md)), the server's own barcode and OCR search rests |
| `CpuLimitPercent` | `100` | The most of all processors the server uses while background work runs, in percent (10 to 99; 100: no limit): the work rests in between, reading does not (see "Processor limit") |
| `HeatGuard` | `true` | The temperature guard: background work slows down when the processor runs warm and pauses when it runs hot (see "Temperature guard") |
| `HeatSlowCelsius` | `0` | From this processor temperature on (°C) background work runs one book at a time with rests; 0: 20 °C below the limit (75 °C on a Synology) |
| `HeatPauseCelsius` | `0` | From this processor temperature on (°C) background work pauses; 0: 10 °C below the limit (85 °C on a Synology) |
| `HeatCoolDownCelsius` | `5` | Degrees the temperature must stay below a threshold (three readings, 30 s) before the guard steps back |
| `HeatSensor` | (none) | The sensor the guard goes by, as `GET admin/server` lists it (`hwmon:coretemp/temp1`); empty: the hottest processor sensor |
| `HeatLimitsFile` | `/synology/scemd.xml` | Where a Synology's `/usr/syno/etc.defaults/scemd.xml` is mounted (read-only), so the guard knows the model's shutdown temperature; container only |
| `IdentificationReadAhead` | false | The next book of each barcode or OCR worker is read into the file cache ahead (`BookReadAhead`, `posix_fadvise(WILLNEED)`, Linux); measured by the identification test (docs/scan-speed.md) |
| `ScanWorkers` | 0 | Books a scan analyzes at the same time (0: the number of processors, at most 4); their covers still share the `ImageWorkers` slots; one book at a time while someone uses the server; a library's own `scanWorkers` wins over it (docs/scan-speed.md) |
| `ScanDiskReads` | 0 | Of those, books read from disk at the same time (the whole-file read that hashes a book or reads it through); 0: no limit; a library's own `scanDiskReads` (library editor: "Books read from disk at once") wins over it. For spinning disks to try: 1 per disk of a mirror (a limit made the scan much slower on a disk that answers requests in parallel, see benchmarks.md); a scan test measures it (docs/scan-speed.md) |
| `ScanReadKilobytes` | 1024 | Size of each read of a scan's whole-file read of a book (64 to 16384 KiB); a library's own `scanReadKilobytes` wins over it (docs/scan-speed.md) |
| `InteractiveQuietMilliseconds` | 2000 | How long after the last read request (GET, HEAD) background work stays slowed down (see "Readers before background work"); 0 turns that off |
| `LibraryRoots` | empty | When set (`StripWolf__LibraryRoots__0=/comics`), library roots must be inside one of these folders |
| `OpenArchives`, `ArchiveIdleSeconds` | 4, 120 | Archives kept open for page streaming, and when an unused one is closed |
| `SessionHours`, `RememberMeDays` | 12, 30 | Lifetime of a browser session cookie without / with "remember me" |
| `MinPasswordLength` | 8 | Minimum length of new passwords |
| `PasswordIterations` | 600 000 | PBKDF2 iterations for new hashes (existing hashes keep theirs) |
| `MaxRequestBodyBytes` | 1 MiB | Request body limit (JSON bodies) |
| `ThumbnailUploadMaxBytes` | 5 MiB | Size limit of an uploaded poster (`POST .../thumbnails`, admins); the body limit is raised for that endpoint only |
| `UploadMaxBytes` | 2 GiB | Largest uploaded book file |
| `UploadChunkBytes` | 8 MiB | Preferred and largest chunk of a resumable upload (64 KiB to 64 MiB); the body limit is raised to it for `PATCH uploads/{id}` only |
| `UploadSessionsPerUser`, `UploadSessionsTotal` | 3, 20 | Open upload sessions per user and in total (429 beyond) |
| `UploadIdleHours` | 24 | An upload session without a new chunk expires; its bytes are deleted |
| `UploadReserveBytes` | 1 GiB | Free disk space an upload must leave on the volume of `DataPath/uploads` and of the target library (507) |
| `UploadWorkers` | 2 | Uploads verified and stored at the same time (hash, format sniffing, archive check) |
| `PdfRenderLongEdge`, `PdfJpegQuality` | 2000, 88 | Long edge in pixels of a rendered PDF page (capped by `MaxImagePixels`) and its JPEG quality |
| `PdfMaxPages` | 5 000 | PDFs with more pages are not read (status ERROR) |
| `PdfRenderTimeoutSeconds` | 30 | A page that takes longer to render for a reader or a cover is refused (404 for that page) |
| `PdfConversionRenderTimeoutSeconds` | 120 | The same for conversions to CBZ and barcode/OCR work, which nobody waits for |
| `AnalysisTimeoutMinutes` | 30 | Longest hashing plus analysis of one book (a stalled network share); then the book is ERROR and the scan goes on; 0: no limit |
| `PageCacheMaxBytes` | 2 GiB | On-disk cache of rendered PDF pages (`DataPath/cache/pages`, least recently used go first) |
| `ConvertedCacheMaxBytes` | 5 GiB | On-disk cache of CBZs made from PDFs, EPUBs and solid archives (`DataPath/cache/converted`); at most 80 % of it holds CBZs converted ahead of time |
| `ConversionQueueMax` | 100 | Conversions requested by readers and clients waiting at most (503 beyond); background conversions do not count |
| `ConversionReserveBytes` | 1 GiB | Free disk space a conversion must leave, after its expected CBZ, on the volumes it writes to (conversion temp folder, converted cache, the library's write folder); below it the conversions pause instead of failing and go on by themselves once there is room |
| `ConvertOnScan` | `true` | Convert every comic PDF and EPUB, and every solid RAR/7z archive of a library with `convertSolidArchives`, to CBZ right after a scan (see "PDF and EPUB", "Solid archives"); `false`: only on demand, and new libraries do not default to `convertToCbz` |
| `PublicUrl` | unset | The address apps use to reach the server (`https://comics.example.org`): the default of pairing links and `publicUrl` of `capabilities`; unset: the address the browser used. Absolute http(s), no user info, query or fragment (an invalid value is logged and ignored) |
| `PairingMinutes` | 5 | How long a pairing code works (1 to 60) |
| `SetupLinkDays` | 7 | How long a setup link works, with which a user chooses their own password (1 to 30; `docs/api-auth.md`, "Setup links") |
| `ServerName` | `StripWolf Server` | The name an app shows after pairing |
| `EventStreamsPerUser`, `EventStreamsTotal` | 4, 64 | Open event streams (`GET /api/stripwolf/v1/events` and Komga's `GET /sse/v1/events`) per user and in total (429 beyond); see "Live updates" |
| `IdleTrimSeconds` | 60 | Seconds without requests and background work after which the server gives memory back once (see "Memory"); 0 turns it off |
| `KeepDatabaseCached` | true | Keep the database and its WAL in the operating system's file cache when the server gives memory back (idle trim, "Free memory now"); off drops them too, so the container's memory figure falls by up to the database size, but the next admin pages read the database from disk again (see "Memory") |
| `IsbnLookup:Sources`, `GoogleBooksApiKey`, `ContactEmail`, `MetronApiToken`, `MetronUsername`, `MetronPassword`, `GcdUsername`, `GcdPassword`, `FindIssueLists`, `RequestIntervalMilliseconds`, `TimeoutSeconds`, `NotFoundRetryDays`, `FailedRetryHours`, `TitleMatchIntervalSeconds`, `TitleMatchRetryDays` | DNB, Open Library, Google Books; unset; unset; unset; unset; unset; unset; unset; true; 1100; 15; 30; 6; 60; 90 | The online catalogues of the ISBN and UPC lookup (library option `lookupIsbnMetadata`) and their limits, and the background title search (library option `matchIsbnByTitle`), see `docs/isbn-lookup.md` |
| `ForwardedHeaders:Enabled`, `KnownProxies`, `KnownNetworks` | off | Honour `X-Forwarded-For`/`-Proto` from these proxies (loopback is always trusted), for HTTPS termination in a reverse proxy. Behind a reverse proxy without it, every client has the proxy's address, so failed sign-ins of one client delay the sign-ins (not the API keys) of all |
| `AccessLog:Enabled`, `AccessLog:RetentionDays` | `true`, 30 | Note requests without a signed-in user, one row per address and day, and how many days to keep them (docs/access-log.md) |
| `IsbnLookup:SourcesByGroup:<prefix>` | per registration group (978-3 DNB, 978-2 BnF, 978-90/94 KB, 978-0/1 LoC, ...) | The catalogues asked for the ISBNs of one group, in order, see `docs/isbn-lookup.md` |
| `Update:Check`, `PreReleases`, `Relaunch`, `Repository`, `ApiUrl` | `true`, `false`, `true`, `dapplo/StripWolf-Server`, `https://api.github.com` | The update check (GitHub releases every 12 hours) and the self-update of the standalone downloads, see docs/install.md, "Updating" |
| `Ocr:ModelPath`, `Threads`, `MaxTextPages`, `DetectionSide` | `ocr` next to the binary; 1; 3; 1280 | The text recognition of imprint pages (library option `importOcrIsbn`), see `docs/ocr.md` |

### Settings in the browser

Admins can change many of these settings on the page **Settings** (`/admin/settings`, API `GET`/`PUT admin/settings` of
`docs/stripwolf-api.md`). The container's configuration stays the base; a value saved there is stored in the database (table `meta`,
key `setting:option:<key>`) and wins over the container's until an admin resets it ("Use the container's value"). The list is
`ServerSettingDefinitions` (Application): scanning workers and limits, conversions, reading and PDF limits, uploads, session lifetimes
and the shortest password, `SetupLinkDays`, `PublicUrl`, `ServerName`, `PairingMinutes`, `IdleTrimSeconds`, `KeepDatabaseCached`, the ISBN lookup (catalogue lists, Google
Books API key, contact address, intervals), OCR, the backup schedule and retention, and the update check (`Update:Check`, `Update:PreReleases`). Deliberately **container-only**: `DataPath`,
`Backup:Path`, `Backup:CheckOnStart` and `Backup:RestoreFrom` (they act before the database with the stored settings is open), `AdminEmail`/`AdminPassword`,
`ResetAdminPassword` (it must take access to the server itself, not an admin session),
`LibraryRoots` (which folders a library may use is a decision of whoever runs the container), `PasswordIterations`,
`MaxRequestBodyBytes`, `ThumbnailUploadMaxBytes`, `UploadChunkBytes`, `MaxImagePixels`, `ThumbnailWidth`/`Height`,
`EventStreams*`, `ForwardedHeaders`, `Ocr:ModelPath`, `Update:Repository`/`ApiUrl` (where program files come from)/`Relaunch`, and the listening address, ports and HTTPS (Kestrel): security guards and what
the server needs before it can read its database.

`ServerSettings.LoadAsync` writes the saved values into the one `StripWolfOptions` instance first thing in `InitializeStripWolfAsync`,
before any other service is made, so the rest of the server sees them as if the container had set them. A change of a **live** setting
is written into the options at once: the services read those values every time (the catalogue client notices a replaced catalogue list
by its reference). A change of a **restart** setting (one that sizes something made once: worker pools, caches, the idle timer, the
OCR engine, the PDF renderer) is only saved, and the page says it waits for a restart; it is never half applied. A saved number that a
newer server no longer accepts is moved to the nearest allowed one, any other value it does not accept is left out; both are logged. The Google Books API key is never sent back, only whether one is set.

Nobody has to know which number means "off". A definition has a range (`Min` to `Max`) for a value that is switched on, the reason for it
(`Why`), and where it applies the value that switches it off or leaves it to the server (`Off`: `0`, `100` for `CpuLimitPercent`, empty for
`IdentificationSlot`) with the value to propose (`Suggested`). The page shows such a setting as a checkbox with the number behind it
(`NumberField`, also used for a library's scan speed and the sync speed limits), in GB and seconds instead of bytes and milliseconds, and
checks it while it is typed (`SettingEdit`): the message says what is allowed and why. `Needs` names a setting that must be on for this one
to count (its field is disabled until then), `NotAbove` one whose number it must not exceed (slowing down from a higher temperature than
pausing). The server checks the same and answers with the same reason in English; a test keeps the two texts equal. The container's own
values are taken as they are. A new number setting needs a range, a `Why` and its translations `SettingWhy_*` (and `SettingOff_*`).

Libraries are created through the API/UI (a name and a root folder inside the container, e.g. `/comics`), as in Komga.

### Read-only libraries, write folders and writable roots

Every library is **read-only** unless an admin gives it a place to write. The server never creates, changes, renames or deletes
anything under a read-only root; that is the right mode for a collection managed elsewhere. A library can write in two places:

- its **write folder** (`writePath` of the StripWolf API's `LibraryDto`, default none): an extension of the library outside its root. Uploads and imports of a read-only
  library (replacements included) and the CBZs of `convertToCbz` are stored there, so a read-only root stays untouched. The scanner
  walks it as part of the library: a folder there with the same relative path as a folder of the root is **the same series** (its
  series url is the root's path, its books keep their real paths; a series only in the write folder has a url whose folder does not
  exist under the root), files directly in it are one-shots. Its hidden `.stripwolf-converted` folder holds the converted CBZs
  (see "PDF and EPUB"); the scanner never enters dot folders, so they never become books. The file watcher watches the root only:
  a change scan of a root folder also reads its half in the write folder, and files put into the write folder by hand are found by
  the next full scan. A missing write folder (an unmounted share) counts as an unreadable folder: its books are kept, never deleted.
- its **root**, when the library is **writable** (`writable`, StripWolf API, default `false`): uploads and imports go into the root itself, with or without
  a write folder (`LibraryRoots.BooksFolder`), and files there may be deleted (the Duplicates page). Converted CBZs wait in the write folder until they replace their originals;
  without one, they go into the root too (`LibraryRoots.WriteFolder`).

Recommended Docker layout:

| Mount | Mode | Library |
|---|---|---|
| `/comics` | bind mount, `:ro` | read-only library: your existing collection |
| `/library` | named volume (owned by uid 1654 in the image) or a bind mount writable by uid 1654 | the write folder of `/comics` (uploads, converted CBZs) |
| `/data` | named volume | database, thumbnails, `uploads/` (upload temp files), `cache/` (rendered PDF pages, converted CBZs), `secret.key` |

A writable root or write folder may not be inside `DataPath` (nor contain it), like every root; a write folder may not overlap
its own root or any other library's root or write folder. Setting one (or switching a library to writable) checks that the server
can create and delete a file there; a missing folder is created when its parent exists and is an allowed root (`LibraryRoots`).
A folder that exists but that the server may not read (or behind a folder it may not open) is refused with a message naming the
permission problem, not as missing (`FolderBrowser.Probe`: `File.GetAttributes` fails with "access denied" rather than "not
found", and opening the folder shows a missing read permission).

**Folder picker.** The library editor's "Browse" buttons use `POST /api/stripwolf/v1/admin/filesystem`
(admins only; `Application/Scanning/FolderBrowser.cs`). It lists only folders a root could be: inside `LibraryRoots` when set
(they are then the top level, and every path, links resolved, must stay inside them), never the data folder or anything in it (a
link to it is left out), no dot folders or `@eaDir`, at most 2,000 entries. Folders the server may not read are listed with
`readable: false` instead of being hidden, so a permission problem is visible where the folder is picked. Picking only fills the
field: the library is validated as before when it is saved.
All writes go through one guard (`Uploads/LibraryFiles.cs`): it writes and deletes only in the write folder
and under a writable root, takes sanitized path components, refuses symbolic links and any path whose
canonical form leaves that folder, writes to a hidden temporary file in the target folder and renames it into place (mode 644),
and never overwrites a book file (the exceptions: the CBZ conversion re-converting a changed source overwrites its own earlier
CBZ, and `LibraryFiles.Replace` writes a CBZ with new panels over itself where it may delete it, `docs/panels.md`). The scanner skips dot files, so a temporary file is never seen as a book.

**No empty folders are left behind** (`Infrastructure/FolderLease.cs`). A folder for a new file is opened as a lease, which removes the
folders it created again when nothing was stored in them (a failed conversion, upload, import or download); deleting a file removes
the folders this leaves empty. What is left otherwise (a series renamed in the root, files moved away by hand, folders of older
versions) is swept once an hour by `ImportCleaner`: the empty folders of the import folders and the write folders, `.stripwolf-converted`
included, that have not changed for an hour. Of a writable root only `.stripwolf-converted` is swept: its other folders are the admin's own.
Never touched: the write or import folder itself, a read-only root, links, other hidden folders, NAS system folders (`@eaDir`), a
folder in use, and any folder with something in it. Nothing is swept while background work is paused.

### Uploads and the scanner

Uploads (`docs/stripwolf-api.md`, "Uploads") are received into `DataPath/uploads/` (mode 700, files mode 600), checked (size,
optional XXH128, format by content, the archive is listed and must have pages, be unencrypted and not unpack to more than 20 times
its size plus 64 MiB), then moved into the library and registered with a scan of that one folder; analysis and hashing are queued.
Rescans treat uploaded files like any other file: a full scan finds them where they were stored, a file removed by hand
soft-deletes its book as usual. An upload into an existing series of the library (by its folder name) is stored at that series'
relative path in the library's root when that is writable, else in the write folder, so it joins the series even when the series lies in a sub-folder of the root. While a scan
walks a library that takes files, a book stored by an upload during the walk is kept (its file exists) instead of being
soft-deleted as "not seen".

**Replacing a book never overwrites or deletes a file; it hides the original.** Any book, in a read-only or a writable library,
can be **superseded** by a better copy from an import folder (`docs/imports.md`, "Better copies") or by an upload into a library that takes files (`replacesBookId`, only for users with the `BOOK_REPLACE` role and
admins; the book is picked by id, never matched by file name): the upload is stored as a new file and book (by default in the
original's library when it has a write folder or a writable root, in the original's series, under a free name when the name is taken), and
`book.supersedes_book_id` links it to the original. The original stays on disk and in the database, but is hidden from lists,
search, read lists, on-deck, siblings and sync for each user who can see the replacement; the series' book count excludes
superseded books. The replacement takes the original's place: number and sort number, user-edited (locked) metadata, read progress
(clamped to its page count) and read list memberships (`UploadRepository.CarryOver`). Replacing a replacement builds a chain (A
hidden by B, hidden by C). When a replacement disappears (deleted through the API, or soft-deleted by a scan because its file is
gone), the book it replaced comes back; deleting a hidden book in the middle of a chain links its replacement to the book before
it. A rescan does not undo the supersede.

The library option `convertToCbz` does **not** make new books: the CBZ made from a PDF, comic EPUB or solid archive is stored
through `LibraryFiles` in the write folder's `.stripwolf-converted` folder, at the original's relative path, with `.cbz` for the
original's extension (`Saga/Saga 1.pdf` → `.stripwolf-converted/Saga/Saga 1.cbz`), and recorded on the original's
book (`book.converted_file`, with the file state it was made from in `converted_source_stamp`). The book keeps its id, series,
metadata, read progress, collections and read lists; its pages and downloads come from the CBZ, and its `BookDto` presents it as the
CBZ (with the original described in `original`, `converted_file_size` keeps the CBZ's size for that), so the default download and the
media type always agree; `?rendition=original` still sends the original. See "PDF and EPUB".

When another book's CBZ already has that name (`Saga 1.epub` beside `Saga 1.pdf`), the CBZ is named after the original's whole file
name (`Saga 1.epub.cbz`), and numbered when that is taken too (a file of the same name in the root and in the write folder). So the
name alone does not say which file a CBZ came from: the original's file name is noted in the CBZ's ZIP comment
(`StripWolf-Original: Saga 1.pdf`, `CbzOriginalMark`). The database decides first; the note is read for a CBZ no book has on record,
to delete it when its original is gone and to give it back to its book after the database was lost. CBZs of older versions are all
named after the whole file name and have no note: their name is read as the original's. The conversion pass after a scan (and once
after the update) gives them the plain name when it is free, without converting: note the original, rename, record, so a server
that is killed in between finishes it the next time. Meanwhile the library's progress shows the catch-up task `PLAIN_NAMES`. One that cannot be renamed stays in use as it is.

### Smaller copies

Some books take several times the bytes anyone can see: scans saved at JPEG quality 98 (1 GB for 260 pages), or digital manga of
3840 × 5513 pixels a page, which also cost a browser 85 MB of memory per page. "Make smaller" on the book page (`SmallerCopyService`,
`docs/stripwolf-api.md`, "GET, POST and DELETE admin/books/{id}/smaller") makes a CBZ whose pages are written again
(`IImageProcessor.WriteSmaller`). The admin picks between up to three copies, never a file format:

- **Lighter pages** (`REDUCED`): a page far larger than an ordinary scan is scaled down to a height of 3072 pixels, but not below a
  width of 1920 (long strips are read at their width), and only when it keeps at most 72 % of its width (`SmallerPageSize`).
- **Full resolution** (`SAME`): every page keeps its size.
- **Smallest file** (`SMALLEST`): a page is scaled down to a height of 2160 pixels (a 4K screen), but not below a width of 1280, and only
  when it keeps at most 85 % of its width. So ordinary scans get smaller too: colour scans of 2013 x 3081 pixels to about a third of
  their bytes. Below this height, screentones blur visibly. Never the recommendation next to another choice.

**The format is decided page by page** (`SmallerPageWriter`), so a colour cover stays in colour in front of black and white pages:

| Page | Written as |
|---|---|
| Colour | JPEG, quality 90, 4:2:0 |
| No colour, with soft shading (a part of the page runs through 20 or more greys without hard edges) | grey JPEG, quality 90 |
| No colour, line art and screentones | PNG with 16 greys (or the grey JPEG when that is smaller) |

On such line art a JPEG is larger than the original PNG, while 16 greys keep the edges smooth; soft shades would show steps in 16
greys. A page is copied unchanged when the new one is not smaller (at full resolution: not below 80 % of it), and when it is
transparent, neither JPEG nor PNG, or cannot be decoded. A book with an ACBF document keeps its resolution: the panel frames are in
pixels. The ComicInfo.xml and the other entries a conversion keeps are copied.

**Very large pages** (above `MaxImagePixels`, such as scans of 8300 x 12700 pixels) are never decoded whole: 146 megapixels would take
440 MB. `Imaging/ReducedImages.cs` reads them at 1/2, 1/4 or 1/8 of their size while decoding: a JPEG with the scaled IDCT, a PNG row by
row (`ReducedPng.cs`, the mean of each square of pixels). Lighter pages are read at twice their new size or more where that fits, so the
last step is Lanczos. Page thumbnails and covers are made the same way. Up to 4 times the limit; a progressive JPEG and an interlaced or
transparent PNG need the whole picture in memory, so they stay refused above it, as does such a page at full resolution (copied unchanged).

A page in **printing inks** (CMYK or YCCK JPEG) becomes a colour JPEG. Without a colour profile it gets the colours browsers show it in
(on 8 pages of 4 such books an area differed by at most 3 of 255 levels in Chromium); with one, those of the profile, converted like the
print PDFs' pictures (`Imaging/PrintPictures.cs`; a JPEG that class does not understand is copied unchanged). The inks cannot be had back
from the screen colours, so a trial that met such a page says so (`screenColours`) before the copy is made.

- **Offered** for comic archives and standalone ACBF (no PDFs or EPUBs) in a library with a write folder or a writable root, when the
  file is larger than 300 MB, its pages take more than 2 MB on average, and the analysed page sizes promise that a copy is worth it.
  Every other book shows nothing.
- **Tried out** (`SmallerCopyTrials`): the page sizes alone do not say what a page looks like, so on request 6 pages spread over the
  book are written in each way in the background. Their share of the bytes gives the expected size of each copy. One of them is
  shown beside its original on the book page, and all of them in the comparison (`docs/client.md`, "Comparing two books"). A copy is a choice when it saves at least 20 MB and takes at most 80 % of the original: that is
  less strict than the offer (60 % expected at full resolution), as whoever asked sees the size and decides. Lighter pages are the recommendation where they are one. The last 3 trials are kept, their page images in
  `DataPath/cache/tmp`, which is emptied at startup.
- **Made** only on an admin's press, in the conversion worker, ahead of all background work.
- **Stored** like the CBZ of a library conversion, in `.stripwolf-converted` and on the book (`converted_file`, `converted_source_stamp`),
  with `book.converted_smaller` = 1. So pages and downloads come from it, `?rendition=original` still sends the original (a page's too, to compare them), and the
  original is never touched. A copy above 90 % of the original (with less resolution: 100 %) is thrown away and reported as failed. A page may have another ending than in
  the original (`ConvertedPages`); the page list describes the original's pages until the copy takes its place (`pages?rendition=cbz` the copy's). It stays when `convertToCbz`
  is off, and replaces an ordinary stored CBZ of the same book.
- **Back to the original** deletes the copy and forgets it.
- **The original goes**, by "Delete the original" where the server may write, or by hand in a library it only reads: then the copy
  takes its place (next section). A scan does this for an original deleted by hand, after it compared the files, never while the
  library's root is away or a folder could not be read.

A waiting copy lives in memory: after a restart it has to be asked for again. One that is being made cannot be cancelled.

### Replacing the originals

A library that is read-only at first keeps its converted CBZs and smaller copies in the write folder, beside the originals. Once an
admin makes it writable, "Replace originals" (Libraries, Clean up, Files on disk; `OriginalsService`, `docs/stripwolf-api.md`, "GET admin/conversions/originals")
deletes the originals of all its converted books and puts the CBZs in their place. The server never does this by itself.

- **Which books**: READY, with a CBZ made from the file as the last scan saw it, whose original lies in a writable root or in the
  write folder. Not ignored books, and not those hidden by an upload that replaces them.
- **Checks per book**: the original still has the size and time of the last scan, and the CBZ has an entry for every page and can be
  read to the end with the right checksums. Otherwise the original stays and the reason is logged.
- **The order**: note on the book that the CBZ replaces the original (`book.converted_replaces`), so the clean-up of stored CBZs never
  takes it for a leftover; delete the original; copy the CBZ under a hidden name to the original's folder and rename it
  (`OriginalReplacement`; the write folder is often another volume) and take its checksum on the way, so the CBZ is not read again for
  it (what the check read before is still in the system's cache, so the disk mostly reads each CBZ once); record it; delete the stored CBZ. Whatever step a killed server
  stopped at, the next scan finishes it, and recognises a file that has its place already by the original's name in its ZIP comment.
- **Where**: the original's folder in the root of a writable library (also for an original that still lay in the write folder), else the same folder in the write folder.
- **The book** keeps its row: id, `fileHash` (the original's; the new file's is kept beside it, as is every earlier one: `docs/data-layer.md`, "Checksums of a book"), series, read progress, details, lists, page types and panels; it is analysed again. What the barcode search and the OCR found stays valid: the pages are the same (`FileWriteRepository`). The book search finds these books (`originalReplaced`, `docs/book-search.md`).

It runs as `ReplaceOriginalsTask` on the quick lane, but not beside a scan of the library, and waits while the background work is
paused. It is not saved at a stop: what is left has to be asked for again.

### Moving books into the root

Uploads and imports of a read-only library lie in its write folder, and stay there when an admin makes the library writable. "Move into the library"
(Libraries, Clean up, Files on disk; `WriteFolderMoves`, `docs/stripwolf-api.md`, "GET admin/libraries/write-folder") moves the books in the write folder
of a writable library to the same folder under its root. The server never does this by itself.

- **Which books**: every book whose file lies in the write folder and still has the size and time of the last scan, except one that is being converted. When the
  root has a file of that name already, both stay and the reason is logged. The converted CBZs in `.stripwolf-converted` stay where they are:
  they are found by the book, and "Replace originals" is what moves them.
- **The order**: note the move (`write_folder_move`); copy the file under a hidden name to the root's folder (the write folder is often another volume), flushed to
  disk, with the modification time of the source, and rename it; check that the source did not change meanwhile; delete the source (and the folders
  this leaves empty); let everything that knows the file by its path follow (books put in another series, ignored files, the import's undo); compare the series with its
  files, which recognises the book by size and time, so it keeps its row: id, read progress, details, lists, and nothing is analysed again; forget the note.
- **A killed server**: before a scan compares files, `WriteFolderMoves.FinishAsync` goes through the notes. A copy with the size and time of its source
  is complete (it only gets its name then), so the source goes and the move is finished; without a copy the book just stays in the write folder.
- **Space**: it stops when the root's volume would keep less than `ConversionReserveBytes`.

It runs as `MoveIntoLibraryTask`, like `ReplaceOriginalsTask`.

### Arranging files into folders

An admin can have the series folders of a writable library moved into one structure (`FolderArrangement`, `docs/folder-structure.md`, "Arranging the
files"). It is the third thing besides these two that moves files of a library, and only does what the admin approved. `FolderPlanner` in the domain works out the moves
from the catalogue. A series is noted with all its files before the first rename, `IFolderArrangementRepository.FollowAsync` changes in one
transaction every row that knows a file or folder by its path, and a scan of both series folders checks the result. `LibraryScanner` calls `FinishAsync`
before it compares files, as with `WriteFolderMoves`. It runs as `ArrangeFilesTask`.

## Identity and access

- **Users** have an email, a password and roles: `ADMIN`, `FILE_DOWNLOAD`, `PAGE_STREAMING` (Komga's role names; `USER` is implicit; Komga's `KOBO_SYNC` and `KOREADER_SYNC` are stored but have no effect) and `UPLOAD` (StripWolf: upload and delete book files in writable libraries; admins have it implicitly) and `BOOK_REPLACE` (StripWolf: with `UPLOAD`, upload a file that replaces a book, which is then hidden, never changed or deleted; never granted by default, admins have it implicitly). A user sees all libraries or a chosen subset; every repository query takes the caller's `LibraryAccess` so restricted users can never reach other libraries by id.
- **Passwords**: PBKDF2-HMAC-SHA256, 600 000 iterations, per-user random salt, stored as `pbkdf2-sha256$iterations$salt$hash`. Compared in constant time.
- **API keys** (what StripWolf uses): 32 random bytes as 64 hex characters, shown once; only an HMAC-SHA256 of the key (keyed with a value derived from `secret.key`) is stored. Sent as `X-API-Key`.
- **Authentication schemes**, all resolved by one handler:
  1. `X-API-Key` header.
  2. `Authorization: Basic` (Komga clients). Verified credentials are cached for a few minutes, keyed by an HMAC of the header with a per-process random key, so PBKDF2 does not run on every request.
  3. Session cookie `stripwolf_session` for the browser (`HttpOnly`, `SameSite=Strict`, `Secure` when the request is HTTPS), issued when a Basic-authenticated request to `GET /api/stripwolf/v1/users/me` (or Komga's `GET /api/v2/users/me`) asks for it, removed by `POST /api/stripwolf/v1/logout` (or Komga's `POST /api/logout`). The value is a token signed with HMAC-SHA256 (no server-side session store) and bound to the user's security stamp and password hash, so a password change or `POST /api/stripwolf/v1/users/me/logout-everywhere` ends every session. Details and request examples: `docs/api-auth.md`.
- **Helpers** (`docs/helpers.md`) have a scheme and a policy of their own (`HelperAuthenticationHandler`, `Policies.Helper`): `Authorization: Bearer` with a helper's key opens `/api/stripwolf/v1/helper/...` and nothing else, and no user's credentials open those.
- **Pairing** (connecting the StripWolf app with a QR code, `docs/stripwolf-api.md`, "Pairing"): a signed-in user creates a
  one-time pairing (5 minutes, at most 3 unused per user); its long code (256 random bits) goes into the QR code, its short code
  (8 characters, 40 bits) can be typed. Only HMACs of both are stored, keyed with a key derived from `secret.key`. Redeeming it
  (anonymous) creates an ordinary API key of that user, returned once. A pairing is bound to the user's security stamp, so a
  password change or "log out everywhere" ends every unused one; it works only once. Wrong codes count like failed logins per
  address; wrong short codes are also limited server-wide (20 per 10 minutes, then only the QR code works). The QR code holds no
  long-lived secret. The address in it is the request's choice (validated), else `PublicUrl`, else the browser's origin (Host
  header and the scheme after forwarded-headers handling); Host is used for nothing else.
  The same codes **sign in a browser on another device** (a tablet without the app): a pairing made with `purpose: "browser"`
  holds the link `<address>/code#<code>` (the code in the fragment, which browsers never send, so it is in no server or proxy
  log), and `POST pairing/sign-in` redeems it for an ordinary session cookie of the user instead of an API key, with the same
  attempt limits. Browser codes are hashed under another HMAC label than app codes, so neither endpoint ever accepts the other's
  codes (no schema change). `sign-in` also needs `X-Requested-With: XMLHttpRequest` (no login CSRF). The session ends like any
  other: sign-out on that device, "Sign out everywhere" on the account page, or a password change.
- **Home address** (`docs/api-auth.md`, "Home address"): the plain HTTP addresses answer TLS too (`HomeTls` in the host looks at the
  first byte of a connection), with a self-signed certificate whose key is derived from `secret.key` (`HomeCertificate`). The app
  compares the key with `homeKeyHash` of `capabilities`, read over the public address, before it sends its API key to a home address.
- **Setup links** (`docs/api-auth.md`, "Setup links"): an admin may add a user without a password and give them a one-time link
  (`<address>/welcome#<code>`, 256 random bits, only an HMAC stored, `SetupLinkDays` days, at most one per user, bound to the
  user's security stamp) with which they choose it themselves and are signed in; the same link replaces a forgotten password. A
  user without a password has an empty stored hash, which `PasswordHasher` refuses after the same work as a wrong password.
  `AccountSetup` (Application), `AccountSetupRepository`, table `account_setup`.
- **OIDC** will be added later as a fourth scheme; nothing else should assume passwords exist.
- **Brute force**: failed logins are rate limited per client address (IPv6 per /64) and per account, in memory and bounded: 5 free attempts, then an exponential delay (at most 15 minutes per address, 1 minute per account). A blocked client gets 429 with `Retry-After` and its credentials are not checked. Unknown emails cost the same PBKDF2 work as wrong passwords.
- **Access log**: requests without a signed-in user (sign-in page, wrong passwords and API keys, scanners) are noted per address and day by `AccessLogMiddleware` right after the authentication, counted in memory and written once a minute, bounded in rows, paths and days; signed-in requests only mark their address. Admin page **Access attempts**, off with `AccessLog:Enabled=false` (docs/access-log.md).
- **CSRF**: cookie-authenticated unsafe methods must carry the header `X-Requested-With: XMLHttpRequest`; API-key and Basic requests are not affected.
- **Public endpoints** (everything else needs an authenticated user): `/health`, `/alive`, the static client files, `GET` and `POST /api/stripwolf/v1/claim` (`POST` only while no user exists), `POST /api/stripwolf/v1/pairing/redeem` and `POST /api/stripwolf/v1/pairing/sign-in` (a one-time pairing code; rate limited, see "Pairing" above), `POST /api/stripwolf/v1/helper/pair` (a one-time code for a helper; limited the same way), `GET` and `POST /api/stripwolf/v1/helper-mode` (`GET` only says whether a new server may become a helper; `POST` makes it one, only on the server's own computer and while no user exists, docs/helpers.md), `POST /api/stripwolf/v1/account-setup/check` and `POST /api/stripwolf/v1/account-setup` (a one-time setup link with which a user chooses their own password; rate limited, see "Setup links" below), and `GET` and `POST /api/stripwolf/v1/password-reset` (`GET` only says whether a reset is possible; `POST` answers 404 unless `ResetAdminPassword` made a code at this start, needs that code and is rate limited). While the database is
  missing or damaged at start, a separate recovery server runs instead (docs/backup.md, "Recovery page"): its page and
  `GET /api/stripwolf/v1/recovery/status` are public, its other calls need the recovery code or the container's admin, every other API
  path answers 503. While the server prepares its start, a separate starting page runs (docs/backup.md, "Starting page"): its page and
  `GET /api/stripwolf/v1/starting` are public and read nothing from the database, every other API path answers 503.
- **Headers**: `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `X-Frame-Options: DENY`, `Cross-Origin-Opener-Policy: same-origin` (only over HTTPS or to localhost/loopback, where browsers honour it), and a Content-Security-Policy that allows only same-origin scripts (plus `wasm-unsafe-eval` for Blazor), images from `self`/`blob:`/`data:`.
- **Untrusted input**: library roots are canonicalized; a book path must stay under its library root; archive entry names are never used as file-system paths; entry counts, entry sizes and image dimensions are bounded. Uploaded file and series names are reduced to one sanitized path component (`Domain/Naming/FileNameSanitizer.cs`); the stored extension comes from the detected content, never from the client.

## Storage

SQLite in WAL mode, `synchronous=NORMAL`, `foreign_keys=ON`, one writer connection guarded by a lock and pooled read connections. Ids are 13-character time-sortable TSIDs (Crockford base32), like Komga's.

Tables (see `StripWolf.Server.Persistence/Migrations`): `library` (with `writable`, `write_path`, `convert_text_books`, `include_text_books`, `convert_solid_archives`, `convert_archives`, `watch_for_changes`, `watch_settle_seconds`, `lookup_isbn_metadata`, `folder_rules`, `last_scan_date`), `series` (with `ignored`, `folder`, `folder_author`), `series_metadata` (+ `series_genre`, `series_tag`, `series_sharing_label`, `series_link`, `series_alternate_title`), `book` (with `uploaded_by`, `uploaded_date`, `supersedes_book_id`, `converted_file`, `converted_source_stamp`, `ignored_reason`), `file_override` (an admin's include/ignore decision per library and relative path), `book_metadata` (with `isbn_source`: `COMICINFO`, `BARCODE`, `USER` or empty; + `book_author`, `book_tag`, `book_link`), `book_barcode` (the back-cover barcode search per book, see "Barcodes"), `isbn_lookup` + `book_isbn_lookup` (online catalogue answers per ISBN and the lookup per book, see "ISBN lookup"), `book_pdf_metadata` (the book fields a PDF's document information filled, see "PDF and EPUB"), `duplicate_choice` (the copy an admin keeps per group of duplicates, see "Duplicates"), `book_gtin` (non-ISBN barcode numbers as duplicate keys, see "Duplicates"), `book_isbn` (every ISBN a source found for a book, the primary one among them, see `docs/isbn-lookup.md` "Several ISBNs"), `book_comicinfo` (+ `book_character`, `book_team`, `book_location`: the ComicInfo values Komga does not keep, see `docs/comicinfo.md`), `media` (status, media type, page count, comment, content kind of PDFs and EPUBs, solid flag of RAR/7z archives), `media_page` (number, media type, width, height, size, CRC-32, ComicInfo page type, double page, bookmark; see "Page rows"), `user`, `user_library`, `api_key`, `pairing` (one-time codes connecting an app: HMACs of the codes, address, expiry, the security stamp it is bound to, the API key it created), `account_setup` (a user's setup link: HMAC of the code, the security stamp it is bound to, expiry, who made it), `read_progress` (user, book, page, completed, read date, device), `collection` + `collection_series`, `readlist` + `readlist_book`, `thumbnail` (owner type and id, kind, selected, file name, size, dimensions; for local artwork the library file's path, size and time), `search_fts` (FTS5 over series and book titles), `change_log` (monotonic sequence of changed entities, feeding the StripWolf sync endpoint), `upload` (resumable upload sessions: owner, target library, sanitized series and file name, size, optional XXH128, replaced book, bytes received), `pending_task` (background tasks saved at shutdown and queued again at the next start, see "Stopping and starting again"), `import_folder` + `import_item` + `import_operation` (the import folders, the files found in them and the journal of every file operation, so a placement can be undone; `ImportService`, `docs/imports.md`), `loose_book_join` (book files an admin put in another series than the one of their folder, loose books in the root or one-shots folder among them; the scanner shows them there, the file stays where it is; `docs/loose-books.md`), `series_catalogue_match` + `book_catalogue_match` (the catalogue volume an admin matched a series to and each book's issue, with its state; `docs/isbn-lookup.md` "Find in catalogue"), `series_catalogue_list` + `series_catalogue_issue` (the issues of such a volume, so the series page can name the missing ones; `docs/missing-books.md`), `missing_choice` + `missing_remote_check` + `missing_remote_book` (series an admin marked complete and numbers they ignore, when a series was looked up on a remote server, and the missing books it has; `docs/missing-books.md`), `recent_seen` (up to when a user marked the recently added and updated lists as seen; `RecentLists`), `page_bookmark` (a user's own bookmarks on pages with their notes; removed ones stay as `deleted` rows so that older offline changes lose; `docs/stripwolf-api.md` "Page bookmarks"), `reading_mark_series` and `reading_mark_book` (what a user wants to read and the series they set aside, taken-away marks kept the same way) and `reading_history` (what they read and when; same document).

Thumbnails are files under `DataPath/thumbnails/` (served with `ETag`/`If-None-Match`), not blobs, so SQLite stays small and responses can stream from disk.

Sizes: generated book covers (and with them series covers) fit `ThumbnailWidth` × `ThumbnailHeight` (300 × 300, Komga's default);
read list and collection mosaics are 212 × 300 (Komga's ratio) and are cached under a name that includes their size; page thumbnails
(`GET .../pages/{n}/thumbnail`) are made on request with their longest edge at 300 pixels, as Komga's (not cached on the server; the
reader's strip shows them at 54 × 76 CSS pixels, so 300 is enough for screens up to 3x); uploaded posters are stored and served as
uploaded; local artwork is stored as a cover made at the cover box (see "Local artwork"). **The cover box applies to covers generated from then on** (new or changed books, a deep scan, or "Analyze" of a
library, series or book: `POST /api/stripwolf/v1/{libraries,series,books}/{id}/analyze`, or the same under `/api/v1`); stored covers are never remade on their own, so covers
of different sizes coexist. Nothing assumes a stored cover has the configured size: covers are served as stored with their own ETag,
mosaics scale every tile into its cell, and clients only get width and height as layout hints.

Timestamps are stored as UTC ISO-8601 text and serialized exactly as Komga does: `yyyy-MM-dd'T'HH:mm:ss'Z'`.

**Daily maintenance** (`MaintenanceTask`, queued by the `Scheduler`): prunes the change log (rows older than 30 days, at most a
million, and rows older than a day superseded by a later row of the same entity), `PRAGMA optimize`, and gives free database pages
back (`CompactAsync`). The day counts from the last run, which the database keeps (`meta` key `last_maintenance`): a server
restarted more often than once a day (an update with every pre-release) still runs it. The work itself is `DatabaseCleanup`, which
also remembers the last run for the Settings page. An admin can start it at once (Settings > Database and backups > "Clean up now",
`POST admin/server/database/cleanup`): that queues `MaintenanceTask(Manual: true)` on the quick lane (`Immediate`, also while the
background work is paused), and it gives back every free page instead of waiting for a quarter of the file.

### Page rows

`media_page` has a row for every page of every book (millions), by far the largest table, so a row holds only what the server cannot
get elsewhere (`Sql/PageSql.cs`):

- **Book**: `book_key`, a small number (`book.book_key`, unique, given when the book is added), not the 13-character id. Queries that
  start from a book id look the key up (`PageSql.BookKey`); joins use `p.book_key = b.book_key`.
- **Media type**: a code (the index in `PageSql.MediaTypes`, append only); a rarer type is stored as its text.
- **Entry name**: not stored when the page's CRC-32 and size say which archive entry it is. Whoever opens the archive finds the entry by
  them in its entry list (`Reading/PageEntryFinder.cs`), whatever the page order comes from (names, an EPUB's spine, an ACBF document).
  `file_name` is kept for the pages this cannot tell apart: formats without a CRC-32 (TAR, standalone ACBF, some RAR5 files) and pages
  of one book with the same CRC-32 and size. When the file was replaced and not scanned yet, no entry has the checksum: the entry at
  the page's place in natural order is served as long as the number of pages is the same.
- **Checksums** have no index: only the repeated pages compare them across books.

The APIs' `fileName` of a page is therefore read from the book's file (`PageReader.EntryNamesAsync`): always in the Komga API, in the
StripWolf API only when asked for (`fileNames=true`), as neither the browser reader nor the app needs it. A database from before is
rewritten once at the first start (`M0001Initial.SlimMediaPages`); the daily cleanup then gives the freed space back to the disk.

## Scanning

As in Komga: each folder under a library root that directly contains book files is a **series** (named after the folder; its
default title, and its books' titles and numbers, are read from the names: `docs/file-names.md`); each `.cbz/.zip/.cbr/.rar/.cb7/.7z/.cbt/.tar/.pdf/.epub` file is a **book**. Files directly in the root are one-shot series. An admin can say that a folder with everything below it is one series, or that it is named after an author: `docs/folder-structure.md`.

1. **Scan** (cheap): walk the tree, compare path + size + modification time with the database, add/update/soft-delete series and books. An unchanged folder costs one indexed lookup per file and writes nothing (no renumbering, no aggregates, no change log rows); no file is opened. Every file is compared, so a folder whose time did not change is still checked (Komga's `scanForceModifiedTime` only dates the series by its newest file). A path the library does not know yet whose file has the size and modification time of a book whose file is gone (soft-deleted, or not yet noticed) is that book, moved or renamed: it keeps its id, read progress, metadata, thumbnails and list memberships and is not analyzed again (`ScanRepository.ScanSeriesAsync`, one lookup on the index `(file_size, file_last_modified)` per new path; a rename or move within one file system keeps size and time, a copy whose original still exists is a new book). Books of other libraries are candidates too, but only from an available library whose root exists (an unmounted share never hands its books over); the book takes the new library. A series folder the library does not know whose books are all such known books is the series that held most of them when that series has no other live book: it takes the new path, library and name and keeps its id (labels, collections, edits, covers). Labels follow books into splits (a new series made only of moved books gets their series' labels) and merges (a series left without books hands its labels on); a scan never removes labels. A change scan reads the series list again after the comparison, so a series that followed its books is not taken for gone. After hashing, `ScanRepository.TakeOverTrashedTwinAsync` lets a book in the trash take over a new book with the same file hash (no other live copy, the new book without progress, read lists, edits, upload or replacement): the trashed row gets the new path and is restored, the new row is deleted. Which of Komga's library options have an effect: `docs/komga-compatibility.md`, "Library options".
2. **Analyze** (per new or changed book, `ScanWorkers` books at a time): hash the file (XXH128, as Komga; one sequential read that leaves the file in the page cache, so analysis and cover do not read it from disk again), detect the real format by magic bytes, list the image entries in natural order, record page media types, whether a RAR/7z archive is solid, and dimensions (read by `StripWolf.Formats/Images/ImageHeaders.cs` from the first 16 KiB of each JPEG, PNG, GIF, WebP, BMP or QOI page without ImageSharp and without exceptions; a JPEG whose frame header lies behind large EXIF, ICC or Photoshop segments has those skipped in the stream, not buffered; other formats such as TIFF, and headers the parser calls malformed, go to ImageSharp with the whole entry), read `ComicInfo.xml`, generate the cover thumbnail (a JPEG is decoded with the scaled IDCT at 1/2, 1/4 or 1/8 of its size and then resized). The series aggregates are refreshed once per series after the books are done.
3. **Metadata**: ComicInfo fields fill book metadata (title, number, summary, release date, authors by role, tags, links, ISBN/GTIN) and series metadata (series title, publisher, age rating, language, genres, reading direction from `Manga`, total book count from `Count`), unless that field is locked by a manual edit. `SeriesGroup` feeds collections, `StoryArc`/`StoryArcNumber` and `AlternateSeries` feed read lists (as Komga). Every other ComicInfo element is kept too (read-only `metadata.comicInfo` in the StripWolf API), and the `Pages` list gives each page its types, double-page flag and bookmark; the cover is the first `FrontCover` page. The mapping of every element: `docs/comicinfo.md`.

### Covers

A book's generated cover is made from its cover page by `BookProcessor`: the first page typed `FrontCover`, else the first page readers
show, so not a scanner's page in front of the cover that is skipped as a repeated page or typed `Deleted` or `Advertisement`
(`ComicInfoPages.CoverPage` in Formats, `CoverPageSql` in SQL; page 1 when there is no such page). **Wrap-around
scans** (back cover, spine and front cover side by side on page 1) show only their front cover: `StripWolf.Formats.Images.CoverCrop.Automatic`
crops a page that is at least 1.2 times wider than high when the book's other pages are upright (their median width/height at most
0.9): it keeps a strip at the right edge (left for a series read right to left, or a ComicInfo `Manga` of `YesAndRightToLeft`) as wide
as a median page would be at the cover page's height, so the spine and the back stay out wherever the middle is. Covers are often
wider than the inner pages (trimmed or scanned without margins), so while the cover is made the strip's inner edge moves to the
**fold** between spine and front cover found in the pixels (`CoverCrop.AlignToFold`, in `ImageService` on the brightness of the
page as decoded for the cover): the column between the middle of the page and 2 % past the size rule's edge that the most rows
change brightness across (more than 20 of 255), used when that is at least 40 % of the rows and 1.5 times a typical column in the
middle; else the size rule's edge stays. It was right on all 27 wrap-arounds of one long German series (moved the edge on one, a cover
wider than its pages). The moved crop is kept with the cover page it was found on (table `book_cover_fold`) and answered by
`GET books/{id}/cover` while that page is still the cover page and nobody chose a crop, so the 3D book's spine is the gap the fold
leaves. Covers cropped before this are made again once by the start-up catch-up task (`CropWideCoversTask`: also books
without a `book_cover_fold` row). Landscape albums
(every page wide) and pages of unknown size stay whole. The crop is applied after EXIF orientation; the page is decoded large enough
(the cover box grown by the crop's share, at most 8 times) that the part still fills the cover box. Readers always get the whole page.

A person (admin) can choose instead (`Covers/CoverService.cs`, `docs/stripwolf-api.md` "Covers", the browser's "Change cover"):

- **a book's page**: it gets the page type `FrontCover` as a person's page type (table `page_edit`, the same as the panel editor; it
  wins over ComicInfo's, also after a new analysis), other pages lose `FrontCover`, and the generated cover is made again and selected;
- **a part of that page** (table `book_cover`: the crop as fractions; all NULL = the whole page; no row = the automatic choice). A
  new analysis or a `ComicInfo` refresh uses the chosen crop;
- **a series' book** (table `series_cover_book`): the series shows that book's selected cover. The series cover is, in order: the
  series' own selected thumbnail (an upload or an artwork file), the chosen book's cover (while it is a live book of the series),
  the book the library's `seriesCover` rule picks (`ThumbnailSql.SeriesCoverIdExpression`). Choosing a book unselects the series'
  own posters (they stay offered), and an artwork file found later does not take the selection; selecting or uploading a series
  poster drops the chosen book. Going back to automatic unselects uploads: an artwork file shows if there is one, else the library's rule.

Many books at once go back to the automatic choice with `POST covers/automatic` (the browser's multi-select): an `AutomaticCoversTask`
per library (immediate, beside the background work, not kept over a restart) sets each book's cover page to `AUTOMATIC`, as the dialog does.

`thumbnail.page` keeps the page a generated cover was made from. When another page becomes the cover page, because an admin marks or
unmarks a repeated page or the option `hashPages` changes, `RemakeCoversTask` makes exactly those covers again
(`ThumbnailRepository.ListOutdatedCoversAsync`; covers made before the column existed count as made from the first `FrontCover`, else
page 1). An admin's decision queues it at once beside the background work; after the hashing of repeated pages, after a scan and at start it runs with low priority as
the catch-up task `OUTDATED_COVERS`. A book with a chosen part of a page (`book_cover`) keeps its cover: choosing one also types the
page `FrontCover`. Uploaded posters and artwork files stay selected.

Covers made before the automatic crop existed are fixed by `CropWideCoversTask` (low priority, queued for every library at start):
it lists books without a chosen crop whose cover page is wide and whose generated cover is still wider than high
(`ThumbnailRepository.ListWideCoversAsync`), and makes the cover again where the automatic choice crops. Once a cover is cropped it
is upright and drops out of the list. A cover that stays whole (a landscape album) is remembered with its thumbnail id and cover page
(table `book_cover_checked`), so the task is not queued for it again until the cover is made again (a changed file, a new analysis) or
another page becomes the cover page; a cover that could not be made is tried again on the next start. It shows on the
library's progress as the catch-up task `WIDE_COVERS` with the books left (`CountWideCoversAsync`), and when it gives way it goes on
after the last book it looked at (see "Background priority of a library").

### Local artwork

With the library option `importLocalArtwork` (default `true`, as Komga) image files next to the books become `SIDECAR` thumbnails,
by Komga's rules (`LocalArtworkProvider`, here `Domain/Artwork/LocalArtworkFiles.cs`): extensions `png jpeg jpg tbn webp gif`; in a
series folder `cover`, `default`, `folder`, `poster` and `series` belong to the series (not for one-shots: root files and the
oneshots folder); a file whose name without extension is a book's name without extension, optionally followed by `-digits`
(ignoring case), belongs to that book. The walker lists the candidates with size and time while it enumerates the folder anyway
(same rules as books: no dot files, links only inside the root) and opens none of them.

`Scanning/LocalArtwork.cs` diffs them after the series are scanned: one query lists the library's `SIDECAR` rows (`thumbnail.source_path`,
`source_size`, `source_modified`), ids come from the lists read before the walk, and a file is read only when it is new or its size
or time differ, so an unchanged rescan neither writes nor opens an image. A new or changed file must resolve inside the root, be at
most 32 MiB, be JPEG, PNG, WebP or GIF by its magic bytes and pass `MaxImagePixels`; refused files are remembered (bounded, in memory)
by size and time so they are not opened again. It is stored like a generated cover: **a JPEG made at the cover box in
`DataPath/thumbnails/`** (`as-…`/`ab-…`), so list views get a small cover with its own ETag and the original is neither copied nor
served. Komga keeps only the file's URL and serves the original bytes (and reports its size and dimensions); here `fileSize`,
`width` and `height` are those of the stored cover. Selection follows Komga: an owner's first file (natural order) is selected when
the owner has no selected thumbnail or a generated one (`IF_NONE_OR_GENERATED`), so an uploaded poster the admin chose stays; a
regenerated cover never takes the selection from artwork. A changed file replaces its row (new id, so new ETag; selected if the old
one was); a file that is gone (or now refused) removes its row, and when it was selected the owner's next artwork, else the generated
cover, else the newest upload is selected (Komga does this lazily when the cover is next requested). Every change goes through
`ThumbnailRepository`, which logs the book and its series (or the series) in the change log. A metadata refresh (library, series
or book) imports the artwork of its books (and series folders) again regardless of size and time, as Komga's. Artwork of uploads
is picked up by the next full scan; local artwork cannot be deleted through the API (400, as Komga). With the option off, scans neither import nor
check artwork, and covers imported earlier stay (as in Komga; an admin can select another thumbnail).

**No book stays unanalyzed** ("Not analyzed yet", media status UNKNOWN): every scan, full or of changed folders, analyzes every
book of the library that is UNKNOWN or OUTDATED after its comparison, whether or not its file changed, so the books a scan registered
but did not get to (the server stopped, the task was cancelled) are analyzed by the next one; there is no limit on their number.
At startup a library that is not scanned then (`ScanOnStartup` off and the library's own option off) gets the same analysis of its
pending books without a walk (`AnalyzePendingTask`). Uploads and imports queue the same task for the books they store: one per
library however many books wait, with the books left in the background work list; a book stored while it runs queues the next one.
It is not added to the scan history (a slow import runs it for a book or two at a time).
Analysis never leaves a book UNKNOWN: the analyzer turns unreadable files into
ERROR or UNSUPPORTED with Komga's comment; any other failure while processing one book (a database error, a bug) is logged and
stored as ERROR (`ERR_1005`) unless its analysis was stored already, and the scan goes on with the next book (before, it ended the
scan, and the next scan stopped at the same book again). Hashing and analysis of one book may take at most `AnalysisTimeoutMinutes`
(30; a stalled network share): then the book is ERROR and the scan continues. A failure while comparing one folder or importing local
artwork is logged and counted as a scan error; the folder is kept as it was and the rest of the scan, analysis included, goes on.
Cover generation failures leave the book READY without a cover (logged).

One background worker processes tasks from a bounded channel (a scan analyzes up to `ScanWorkers` books in parallel within its task); image work is limited by `ImageWorkers`, database writes go through the single writer. A scan runs at startup, on demand (`POST /api/stripwolf/v1/admin/libraries/{id}/scan`), on each library's interval, and for the changed folders when the file watcher saw changes (see "Watching libraries").

### Stopping and starting again

The server stops on Ctrl+C, on `docker stop` (SIGTERM) and when a service manager stops it. It then
stops taking requests, cancels the running background work and waits at most 20 seconds (`HostOptions.ShutdownTimeout`) for it to
end. Nothing is lost when it is killed earlier: every database change is one SQLite transaction (WAL), files are written to a
temporary file and renamed into place, and everything unfinished is picked up at the next start:

- **Queued and running tasks** that nothing else would queue again (scans, deep scans, analyses of a library, series or book,
  metadata refreshes, emptying the trash, the files left of a "Check all again") are saved in `pending_task` before the running task is cancelled
  (`Scanning/PendingTasks.cs`, `TaskWorker.StopAsync`) and queued again first, in their order, at the next start (`Scheduler`).
  A scan of watched changes, and changes the file watcher saw but had not scanned yet, become a scan of the library (the paths are
  kept in memory only). A task that still finished in the moment between saving and cancelling runs once more, which is harmless.
- **Rebuilt from the database** at every start instead: books not analyzed yet (by the startup scan, or `AnalyzePendingTask`),
  files without a hash (`HashLibraryTask` of each library that hashes files), conversions to CBZ (books with a current CBZ are
  skipped), the crop of wide covers, the barcode, repeated page, ACBF panel and OCR searches, ISBN lookups and details to write
  into files (state per book), and uploads (sessions are stored, the client resumes its chunks). Each of these passes starts with
  a quick query for what is left. The start does not queue every pass of every library just in case (a list of tasks that would
  mostly end at once): after the startup scans one `FindUnfinishedWorkTask` asks the passes' own queries and queues only the
  passes with work (`Scanning/UnfinishedWork.cs`). A scan asks the same for its library when it ends (a library whose scan waits
  is left to it), an analysis outside a scan for the barcode, OCR and lookup passes, and the scheduler's periodic checks for the
  lookups due again and the details to write. A pass that waits already is not asked again; a pass that finds something still
  queues the next one itself (the barcode search queues the OCR and the lookup).
- **Cleaned up** at start: half-written conversion and thumbnail temp files, upload temp files without a session.

`docker stop` waits 10 seconds before it kills a container; give the server more with `--stop-timeout 30` or
`stop_grace_period: 30s` in compose (`docs/features.md`, "Running it").

### Watching libraries

A library with `watchForChanges` (StripWolf addition, default on) has a `FileSystemWatcher` on its canonical root
(`Scanning/LibraryWatcher.cs`; inotify on Linux, one watch per folder, set up by .NET when the watcher starts): created, changed
(written), deleted and renamed files and folders, no attribute or access events, the largest event buffer (64 KiB).

- **Filter** (`Scanning/WatchFilter.cs`, on the event's thread): the walker's rules (no dot names, no excluded folder names,
  built-in or the library's) plus temporary names of copy tools, browsers and office programs (`.part`, `.partial`, `.crdownload`,
  `.download`, `.tmp`, `.temp`, `.!qB`, `.filepart`, `.swp`, `.bak`, `~` at the end, `~$` at the start, `Thumbs.db`,
  `desktop.ini`); an existing file that is neither a book nor artwork is dropped (one `stat`). Uploads and conversions write
  hidden temporary files, so only their final rename is seen (and the scan finds them registered already: no writes).
- **Settling** (`Scanning/ChangeSettler.cs`, pure logic with explicit times, unit tested with a manual clock): each kept path is
  recorded with its first and last change time. A path is ready when nothing changed for the settle period (`watchSettleSeconds`,
  default 60 s, 2 to 3600) at the path itself, below it (a folder still being copied or moved in), in the same folder (the scan
  lists that folder), or at a folder above it that changed itself. Quiet folders are handed over while another folder is still
  busy; a path that never settles is taken after an hour (a later change re-analyzes it). Before a ready path is taken its book
  files (the file itself, or a folder's own book files, at most 1 000) are checked outside the lock: modified within the settle
  period, or not openable for reading (a writer holding a lock, as on a Windows/SMB share): the path waits another period. This
  catches writers whose events do not arrive and copy tools that set the time only at the end. 60 s is the default because
  copying a book over Wi-Fi or a slow share writes continuously (each write is an event), so the period only has to bridge the
  pauses between files of one copy and the steps of a manual rename or move in a file manager; shorter makes half-done batches
  likelier, longer only delays the import.
- **Bounds**: at most 4 096 pending paths per library; one more, or an event buffer overflow, drops them and marks the library for
  one **full scan** that runs once nothing at all changed for the settle period. Settled paths wait in a set for the task worker
  (also bounded, overflow: full scan). Nothing else is kept per path, and the sets are trimmed when they empty.
- **No polling**: one timer for all libraries, armed only while something is pending, for the next deadline (a ready path blocked
  by a busy one waits for that one's deadline, so the timer never spins). The scheduler's existing one-minute tick checks the
  watchers: libraries created, changed (root, exclusions, settle period: restart) or deleted, the option switched, a root that
  disappeared (watching stops, the library is not touched) or came back (watching restarts and a full scan catches up), failed
  watchers retried.
- **Incremental scan** (`ScanChangesTask`, normal priority, de-duplicated per library; it takes the settled paths when it runs, so
  changes that settle while it waits join it): `Scanning/ChangeScopes.cs` turns the paths into folders: the folder of every path
  (its own files only) and every path that is a folder or is gone (walked with its sub-folders: a folder moved in, or moved away
  or deleted with its series); scopes inside a walked tree are dropped, more than 1 000 scopes or the root itself mean a full
  scan. `LibraryWalker.ScanFolder` walks each scope with the full walk's rules (links only inside the root, depth counted from
  the root, books in the root are one-shots), and `LibraryScanner.ScanChangesAsync` runs the same comparison as the full scan on
  the result: series and books by path (moves and renames included), soft-deletion of the series inside the scopes that are gone
  (nothing outside them, nothing below unreadable folders), local artwork of the walked folders, then analysis of new and changed
  books, hashing and conversion as after a full scan. It does not empty the trash (`emptyTrashAfterScan` applies to full scans):
  when the destination folder of a move is still busy, the source folder is handed over first, and its book must still be in the
  trash when the destination follows, to be recognised as moved. It is tracked like a scan (`kind` `CHANGES`, live progress and
  events) and is a background task like any other: same threads, priorities and throttling while someone reads. It does not
  update the library's last scan time (interval scans keep their schedule).
- **Failures**: the inotify limits (`fs.inotify.max_user_watches`, one per folder, and `max_user_instances`; .NET shares one
  inotify instance among all watchers of the process, so the server needs one instance; .NET reports both as an `IOException`
  naming inotify) are logged with the `sysctl` to raise on the host (the container
  shares the host kernel's limits); the library is then scanned in full every hour, which is also when watching is retried. A
  root that is deleted, moved or unmounted is reported by the watcher at once (and found by the minute check otherwise): watching
  stops and nothing is scanned or deleted until it is back. Any other watcher error stops the watcher and queues a full scan; it
  is restarted at the next minute. A missing root never deletes anything (the incremental scan marks the library unavailable, as
  the full scan).
- **Not seen**: changes made by other machines on a network file system mounted into the container (SMB/CIFS, NFS: inotify only
  reports changes made through this kernel), changes inside folders reached through a symbolic link (the walker follows links
  that stay in the root; the watcher does not), and changes made while the server was stopped. Changes made on the NAS itself,
  including through its own file shares and other containers on bind mounts, are seen. The library's scan interval and
  `ScanOnStartup` cover the rest; keep a daily interval as a safety net.
- **Cost**: the kernel memory of the watches (about 1 KiB per folder, on the host's account), .NET's map of watched folders
  (a path string per folder), one 64 KiB event buffer per library and one reader thread for all of them, and no work while
  nothing changes. Measured on the end-to-end data (five libraries, 18 folders, published server, RSS after the idle trim, two to
  four runs each): 57.0 MB without watching, 57.3 to 61.1 MB (median 57.9) with all five watched, one thread more; the difference
  is within the run-to-run noise. Synology
  creates an `@eaDir` in every folder; the watcher cannot skip those, so they count against the limit as well (their events are
  dropped by the filter).

### Readers before background work

A scan or conversion must not make reading slow, also on a NAS with one or two cores (measured in `docs/benchmarks.md`,
"Reading while a scan runs"). Four parts, none of them tuned to one machine:

- **Background computing runs on its own threads, not the thread pool** (`Infrastructure/BackgroundThreads.cs`): a scan's book
  analysis (opening the archive, reading every page header, ComicInfo), file hashing (synchronous sequential reads), reading the cover
  page, cover and conversion image decoding and encoding, the library walk and solid archive repacking. Requests run on the pool,
  which starts with one thread per core and adds more only about every half second when all are busy; before this, two scan workers
  on a two-core machine held the pool and a page request waited for a new thread (p95 200 to 500 ms). The threads exist while
  there is work (at most `ScanWorkers` + `ImageWorkers` + 1, ended after a minute without work). The work does not see them as
  `TaskScheduler.Current` (`HideScheduler`): ImageSharp's row-parallel `Parallel.For` goes to the pool as before instead of queueing
  behind other background work while its caller waits (that cost an unattended scan 17 % on two cores).
- **Lower CPU priority**: these threads run at nice 10 on Linux (`setpriority` per thread; .NET's `Thread.Priority` alone does
  nothing there) and `BelowNormal` on Windows, so when the processor is busy the kernel runs requests first. Their I/O is in the lowest
  best-effort class (`ioprio_set`; only the BFQ I/O scheduler honours it). PDFium's thread keeps its own priority queue (readers
  first).
- **Image slots with priority** (`Application/Threading/PriorityGate.cs`): background image work may hold at most `ImageWorkers` slots
  (as many as books are searched for barcodes at the same time when that is more, see `IdentificationSpeed`),
  requests (page thumbnails, converted pages, rendered PDF pages, mosaics) may use one more, and a waiting request gets the next free
  slot before any waiting cover or conversion. So a page thumbnail waits for at most one running image operation, never for a queue
  of covers.
- **Fewer scan workers while someone uses the server** (`Infrastructure/ServerActivity.cs`, `BackgroundThrottle.cs`): every
  read request by a signed-in user (GET and HEAD, except the health probes `/health` and `/alive`) counts as interactive while it runs and for
  `InteractiveQuietMilliseconds` (2 s) after it; meanwhile a scan analyzes one book at a time instead of `ScanWorkers` (each worker
  takes a turn per book). Writes (read progress, starting a scan, creating a library) are activity but not interactive: nobody
  waits for something to show, and a scan started by a request does not begin slowed down. Neither are the monitoring reads that
  pages poll while background work runs (`ActivityMiddleware.IsMonitoring`: `tasks/progress`, `libraries/stats`, `conversions`, a
  book's `conversion`, a pairing's state, the remote sync pages under `remotes/`, the other servers' reads of `sync-source/` and the import folders under `imports/`), so watching a scan never slows it down. Nor is anything the browser's admin pages ask for: the client adds `X-StripWolf-Refresh: admin` to every request while the page is under `admin/`, and `?refresh=admin` to the images they show (images carry no headers; the query counts only on `/api/stripwolf/v1` paths, the Komga API keeps its own parameters), so working in the admin section never slows a scan down. Only a signed-in user's read counts (`ReaderActivityMiddleware`, right after the authentication): uptime checkers, internet scanners and the login page are not readers. Each interactive request notes who made it (`ServerActivity.NoteInteractive`: how it signed in, the user's e-mail, the first `User-Agent` product unless a browser's, method and path, IP address); while a scan is slowed down, its progress names the latest one (`throttledBy*`), so an admin can tell another tab, the StripWolf app or a Komga app. One worker always continues, so a client
  that polls without pause keeps a scan at one worker (a reader reading without pause made a scan with conversions on four cores
  take 2.6 times as long, see `docs/benchmarks.md`) but never stops it; `InteractiveQuietMilliseconds: 0` turns this part off.
  The same counter feeds the idle trimmer (see "Memory").

The settings (section `StripWolf`, see "Configuration"): `InteractiveQuietMilliseconds` (2000; 0 turns the throttling off),
`ImageWorkers` (2 background image slots, plus one for requests) and `ScanWorkers` (0: the number of processors, at most 4). The
priority of the background threads is fixed. In the browser the reader adds its part: the first page is requested at high fetch
priority together with the pages list, and the thumbnail strip and the preloads wait until it is on screen (at most 2 s;
`Reader.razor`, `reader.js`).

An admin can also stop the background work altogether for a while (`Infrastructure/BackgroundPause.cs`, the "Pause scans and
conversions" button on the Libraries page and a library's Conversions tab, `POST admin/tasks/pause` in `docs/stripwolf-api.md`): the task worker takes no
task, `BackgroundThrottle` gives no turn (a running scan stops before its next book), hashing stops before its next file, the
lowest tasks give way as if other work were queued (`TaskQueue.HasWaitingAbove`), and the conversion worker runs only conversions a
person asked for or reads. Nothing is cancelled; the pause is kept in the `meta` table (`setting:background_paused_since`) across restarts until an admin resumes.

### Processor limit

`CpuLimitPercent` (100: no limit) keeps the server at a share of all processors while background work runs, for a NAS that should stay cool and
quiet or has other things to do (`Infrastructure/CpuLimiter.cs`). It is a budget of processor time that fills up at the allowed rate (80 %
of four processors: 3.2 seconds per second) and from which everything the process uses is taken (`Environment.CpuUsage`). While it is
overdrawn, a background thread rests before its next piece of work, and so does the PDFium thread before a `PdfPriority.Bulk` item.

- **The process is measured, not the threads**: ImageSharp and the OCR spread their work over other threads, and so the background work
  makes room for what readers use. Other programs on the machine are not counted.
- **Only background work waits**: requests do not run on those threads and a reader's PDF page goes first. Neither does what a person asked for
  directly on one book or series (the quick lane, and a conversion someone asked for or reads; `BackgroundPause.ExemptsThisFlow`).
- **It is an average**: a piece of work (a page, a file) runs through and is paid for after it, so the usage goes above the limit for moments. A
  debt costs at most 30 s of rest, and no piece waits longer than that, so readers never stop the background work for good; a very long
  piece (a large solid archive) with a very low limit therefore ends up above it.
- **With the temperature guard** both hold: the guard still slows the work down or pauses it when the server gets warm.

Unlike Docker's `cpus`, which also slows reading down and needs a kernel with CPU quotas (many Synology kernels have none), it works
everywhere, and a change on the Settings page counts at once.

### Temperature guard

A small NAS cools a long stretch of full load badly: a Synology shut itself down at 95 °C after hours of barcode and OCR searching
on half its processors (2026-12-21). A NAS slows its processor and spins its fans up by itself, but that did not help there, and other
setups (quiet fan profiles, a warm cupboard, dust) fare no better. So the server watches the processor temperature itself
(`Infrastructure/TemperatureGuard.cs`) and takes its own load away before the machine has to:

- **Reading**: every 10 s, through the port `ITemperatureSensors` (`SysfsTemperatureSensors`): Linux's `/sys/class/hwmon` (`coretemp`,
  `k10temp`; the DSM 7 kernels have them) and `/sys/class/thermal` (ARM boards, ACPI), which Docker shows a container read-only by
  default. The guard goes by the hottest processor sensor, or the one `HeatSensor` names; disks are listed but not guarded (their
  limits are far lower, and the processor's heat is what the background work makes). Without a readable sensor (Windows, many virtual
  machines) it does nothing and says so on the Server page.
- **The limit** is the lowest of: the processor temperature at which a Synology shuts down (its fan profiles in
  `/usr/syno/etc.defaults/scemd.xml`, a `cpu_temperature` with `action="SHUTDOWN"`, 95 °C on the models we know; a container sees the
  file only when it is mounted at `HeatLimitsFile`), the critical temperature the sensor reports (Intel says 100 or 105 °C, which is
  above a Synology's shutdown), and 95 °C. The thresholds default to 20 °C (slow) and 10 °C (pause) below it, so 75 and 85 °C on a
  Synology; `HeatSlowCelsius` and `HeatPauseCelsius` set them directly.
- **Slow** (`HeatLevels.Slow`): `BackgroundPause.SlowedForHeat`. Scans analyze one book at a time (`BackgroundThrottle.Allowed`), the
  barcode and OCR searches read one book at a time (`IdentificationWorkers.Books`; a running search starts over with one worker at its
  next book), and the `BackgroundThreads`, where every kind of background work computes (analysis, hashing, covers, conversions,
  barcodes, OCR), run one piece at a time and rest after it as long as it took (at most 30 s): the processor works about half the
  time. The PDFium thread rests in the same way after each page it draws for background work (`PdfPriority.Bulk`: conversions, barcodes,
  OCR). Requests do not run on those threads and a reader's PDF page does not wait for that rest, so reading is not slowed down.
- **Pause** (`HeatLevels.Paused`): `BackgroundPause.SetHeat` holds the work exactly like an admin's pause (`IsPaused`, `WaitAsync`), but
  it is not saved, an admin's resume does not end it, and it ends by itself. A running conversion of a PDF or EPUB waits between two
  pages (`ConversionQueue.HoldWhilePausedAsync`); a solid archive, repacked in one pass, is finished first. What a person asks for on one book still runs.
- **Stepping back**: up at the first reading above a threshold, down only after three readings in a row (30 s) at least
  `HeatCoolDownCelsius` (5 °C) below it, so it does not switch back and forth; from the pause to the slow level while it is still warm.
  The state says how long that takes (`stepBackSeconds`) and, while it is cool enough, how much of it is left (`stepsBackInSeconds`);
  the notices show it.
- **Shown**: `GET admin/server` (`temperature`: every sensor, the limit and where it comes from, the guard's state) on the Server page;
  `heat` on `GET admin/tasks/progress` and `GET admin/conversions`, a notice on the Libraries page and a library's Conversions tab. Level changes are
  logged as warnings.

Database: SQLite in WAL mode lets the pooled read connections read while the scan writes (readers never wait for the writer); each
scan write is one short transaction per book step, so a request write (read progress) waits for at most one of them (p99 below
10 ms during a scan on two cores), and the writer needs no priority of its own. The WAL is checkpointed automatically (SQLite's
default of 1000 pages) and passively after a scan.

**Admin quick actions do not queue behind background work.** The task worker runs one background task at a time (scans,
analysis, hashing, conversions queueing, barcode and OCR searches, maintenance), but a task marked `Immediate` waits
in a queue of its own and runs at once on a second lane of the same worker (`TaskWorker.RunLaneAsync`), also while the background
work is paused. It waits only for a scan of its own library (`ServerTask.ExclusiveLibrary`, one lock per library), which restores,
moves and soft-deletes that library's books. Emptying the trash deletes in small transactions (50 trashed series with their books,
then 500 books of live series at a time, `ScanRepository.EmptyTrashAsync`), so a trash of thousands of books never holds the write
lock for long. `Immediate` is what a person asks for on one library, series or comic (what a user starts on
a comic or a series is done as soon as possible, ahead of the background work): Empty
trash, "Read again" of a book's OCR (`ReadBookIsbnTextTask`, one book read with its own buffer, no library lock), Analyze and
Refresh metadata of a series or book from its page or "Check again" of one ignored file (`Asked: true` on `AnalyzeSeriesTask` and
`RefreshSeriesMetadataTask`; the same tasks queued by a scan stay background work), and writing a
series' details into its files. They ignore a pause like Empty trash, because a person asked for them directly: the quick lane
names its task to `BackgroundPause.Track` as exempt, so no pause wait in its flow holds it, also the ones deep inside a series
analysis or a details write; the background work such a task queues afterwards waits for the resume as usual. Asking for a task
that already waits in the background moves it to the quick lane (`TaskQueue.Promote`) instead of queueing it twice. While someone reads, file hashing pauses after each file for as long as that file took (at most 5 s): a whole-file
read competes with page reads on the same disks, and the low I/O priority helps only under the BFQ scheduler.

**"Check all again" is one task** per library (`CheckFilesAgainTask`), however many files it covers: `Scanning/FileRechecks.cs` holds
the files, the task takes them one by one with the scan's workers, and the library's progress shows the catch-up task `CHECK_AGAIN`
with the files left and the time left. It is background work with the priority of an analysis (a pause and the heat guard hold it, a
library with a higher priority goes first between two files). Files asked for meanwhile join the list; a file pressed alone leaves it
and runs at once on the quick lane. At a stop the files left are saved in `pending_task`, a row per file.

### Background priority of a library

Each library has a `backgroundPriority` (admin API, library editor "Background priority"): 1 high, 0 normal (default), -1 low. An
admin with a library they hardly read (say the German comics) sets it low, so the other libraries get their file hashing,
conversions, barcode and OCR searches, repeated pages and panels first.

- **Within a tier, never across**: the queue keeps its tiers (scans, analyses and metadata; then hashing, conversion queueing and
  maintenance; then the lowest tier). In the first two tiers the task of the library with the highest priority goes first, else
  the order they were queued in. In the lowest tier the
  library's priority comes first, then `LowestOrder` (barcodes, repeated pages and panels, OCR). So a low library's scan still runs before a
  high library's hashing: scans make new books visible and are short next to the background work.
- **Decided when a task is taken** (`TaskQueue.TakeFirst`), so a changed priority counts for tasks already queued. A running
  lowest-tier search, and the wide-cover crop of the low-priority tier, give way between books to a waiting task that ranks before
  them (`HasWaitingAhead`): one of a higher tier, or of the same tier for a library with a higher priority (in the lowest tier also a
  smaller `LowestOrder`). A task of another library with the same or a lower priority is never ahead, so the libraries do not take
  turns: a library's work is finished before the next one starts. A task that gave way is queued again with `TaskQueue.GiveWay`,
  ahead of the waiting tasks of its tier and rank, so it goes on as soon as what it gave way to is done (the crop of wide covers
  carries the book it stopped after, `CropWideCoversTask.AfterBookId`, and does not look at the landscape albums again; the other
  searches keep what they did in the database). Hashing does not stop half-way for a higher library; the next task taken follows the priority.
- **Conversions**: the conversion worker orders library and ahead-of-time conversions by the library's priority after their kind
  (`ConversionPriority`), so a requested conversion or one for a reader never waits for it.
- **In memory**: `LibraryPriorities` (Application) holds every library's value; the library repository sets it on every list,
  create and update and forgets deleted libraries; `LibraryPrioritiesLoader` lists the libraries before any background service starts.
  Column `library.background_priority` (added to older databases by `M0001Initial`).

### Stall watchdog

A server that stops answering logs nothing by itself. `Infrastructure/StallWatchdog.cs` (host project) runs on a thread of its own,
so it runs when the thread pool does not, and checks every second whether the pool runs a work item within 2 s, how long the
write lock has been held and by what (`Database.CurrentWrite`, named `Repository.Method` from the caller), whether all read
connections have been busy for 10 s (`Database.ActiveReads`), and which requests have waited 10 s for their answer to start
(`Web/Infrastructure/RequestTracker.cs`; method and path only, never the query). While any of that lasts it logs one warning every 30 s
with the running tasks, the process CPU, the GC heap and the pool's threads and queue, and one line when the server answers again.
The library totals and the per-library task counts of the admin pages (passes over every book) go through
`Web/Infrastructure/CountsCache.cs`: an answer is reused while nothing was written and for at most 10 s, and a new computation is
waited for at most 2 s before the request gets the previous answer, so a slow disk makes the numbers a little late, not the page.
Writes that held the lock for 5 s or longer (`Database.SlowWrite`) and answers that took 5 s or longer to start are logged when
they end.

### Text books and the ignored files list

The catalogue is for comics. A PDF or EPUB classified `TEXT` (see "PDF and EPUB") is **not part of the catalogue** unless its
library has `includeTextBooks` (default `false`): it is not in series or book lists, search, on-deck, latest, counts, read lists,
collections, the Komga API or the StripWolf sync (a client that synced it earlier receives it as deleted), and a series folder that
holds only such files does not appear. The scanner still records the file (`book.ignored_reason` = `TEXT_BOOK`), so nothing is
analyzed twice. An admin can override the decision per file (`file_override`, keyed by library and relative path, so it survives
rescans, re-analysis, a changed file and a deleted and re-found row): `INCLUDE` puts the file into the catalogue,
`IGNORE` takes any book out of it (`IGNORED_BY_ADMIN`).

The exclusion lives in one place in the data layer: `LibraryAccess` (the caller's access) is part of every query, and
`AccessSql.Series/Books` and `SupersedeSql.ListedFor/Counted` add `series.ignored = 0` / `book.ignored_reason IS NULL` to it, so every
list, search, aggregate, sibling, by-id lookup and sync query filters ignored files the same way. `Sql/IgnoreSql.cs` computes
`ignored_reason` (overrides first, then content kind and the library switch) after each analysis, override and library change and
refreshes the series aggregates and the series' `ignored` flag. Only admins reach an ignored book by id
(`LibraryAccess.WithIgnored()`: its page, file and cover, for the download link of the list); everyone else gets 404.
Internal work (scanner, conversions, uploads) uses `LibraryAccess.System`.

Unreadable (`ERROR`), encrypted and `UNSUPPORTED` files, books with damaged pages (see "Damaged pages") and PDFs/EPUBs of kind `UNKNOWN` **stay in the catalogue** (Komga shows
them too, with their media status) but are **listed** for a look, until an admin decides. The admin page "Ignored files" and
`/api/stripwolf/v1/admin/ignored` (`docs/stripwolf-api.md`, "Ignored files") show the list with library, path, size, format, reason, first
and last seen; the admin navigation shows the number of entries that need a decision.

### Damaged pages

The analysis reads only the start of each page (type and size), so damage behind it shows only when a page is read completely: by a
reader, for the cover, or by a background search (repeated pages, barcodes, OCR). Such a page costs only itself: the archive readers
turn whatever their decompressor throws while an entry is read into an `ArchiveException`, and the search goes on with the next page.
In a solid archive the pages after a damaged one build on it. SharpCompress ends its pass there, so `StripWolf.Archives` reads the rest of
a solid RAR in a second pass, in which the pages whose checksums fit are whole; the rest of a solid 7z counts as damaged.

- **Recorded**: `PageFiles` (every page read), the raw page answer of `PageService` and the cover write the page and the reason to
  `damaged_page` when the bytes are damaged (`PageDamage.Is`: not for an encrypted archive, an exceeded limit or a failed disk or
  network). A damaged converted CBZ says nothing about the book's file and is not recorded, nor is what a helper reads from its own folder.
- **Listed**: a readable book with a `damaged_page` row, with pages the analysis could not read (`ERR_1007`) or whose archive ends too
  early (`media.comment_detail`) is on the ignored files list with the reason `DAMAGED_PAGES`. It stays in the catalogue.
- **Checked again**: the analysis of a book with a known damaged page reads all its pages completely in one pass afterwards and
  replaces the book's rows by what it finds, so a repaired file leaves the list and one that is still damaged does not.
- The repeated-pages search leaves recorded pages out (`ListPagesToHashAsync`), so it does not try them in every run.

### Barcodes

Library option `importBarcodeIsbn` (Komga's name and default: on). Books without an ISBN get the one printed as an EAN-13 barcode
(`Barcodes/BarcodeService.cs`, decoder `StripWolf.Barcodes/ComicBarcodes.cs`).

- **Which pages** (`BarcodePages`, reader version 3): the back cover (usually the last page, see "Added pages": albums, trade paperbacks and manga print the
  ISBN there), then the front cover (US comics of the 1980s to 2000s print their UPC in a box in its lower left corner, often
  sideways), then pages 2 and 3 (the indicia of later US comics, with the UPC). The search stops at the first page with a barcode,
  so a book costs one page when its back cover has one and four when no page has. `book_barcode.page` is the page it was found on
  (the last page when none).
- **Added pages** (reader version 5, `BarcodePages.AddedPagesVersion`): many scans end with a page a scanner added after the back
  cover, often a landscape credit picture. `BookCovers.BackCoverCandidates` (Formats) starts from the 3D book's rule (the page
  ComicInfo calls `BackCover`, else the last page that is not deleted, skipped or an advertisement); when that page is not marked
  `BackCover` and its shape differs by more than 8 % from the front cover's, the nearest of the three pages before it with the
  front cover's shape is read first, then the pages after that one. A last page of the front cover's height (8 %) and nearly its
  width (15 %) stays first: a back cover scanned with its spine or cropped tighter. The 3D book shows the first of these pages as
  its back. An unmarked
  added page of the same shape as the cover is not recognized. In a sample of 395 books without an ISBN in a real collection 30 of 150 German, 36 of 95 English and 7 of 150 Dutch books ended with a page of another shape.
- **Add-on** (reader version 3): the 2- or 5-digit add-on right of the code is read with it. On a US
  comic's UPC the 5 digits are the issue (and the variant), on a book the price. Two rows must read the same add-on;
  it is measured apart from the code (another module width and bar thickness: it is often printed separately), up to 35 modules
  right of it. A 5-digit add-on wins over a 2-digit one (a row that misses the 5 digits can read the first two as a 2-digit add-on).
  `book_barcode.code` is then `<13 digits> <add-on>`, which `Gtin.DuplicateKey` turns into `main+addon`: issues of one US series
  have one UPC and are told apart by the add-on (see "Duplicates").

- **Which books**: READY, not deleted, ignored or superseded, with pages, `book_metadata.isbn = ''` and `isbn_lock = 0`, and no
  `GTIN` in their ComicInfo. A book with an ISBN from anywhere (ComicInfo, EPUB, an edit) is never searched, and an ISBN found is
  written only if the book still has none and is not locked (`BarcodeRepository.SaveAsync`, one statement checks it). It is stored
  as Komga does (`metadata.isbn`, normalized to ISBN-13) with `isbn_source = 'BARCODE'` (`metadata.isbnSource`, StripWolf API only).
  An EAN-13 that is not an ISBN (prefix other than 978/979, for example a magazine) is recorded in `book_barcode.code` only.
- **State per book** (`book_barcode`: file size and time at the search, reader version, result `FOUND`/`NONE`/`FAILED`, code, page,
  date): a book is pending when it has no row, its file changed since (size or time), or the result is not `FOUND` and
  `ComicBarcodes.Version` grew, or a reader before version 6 found a UPC without its add-on. A barcode once read stays when a later
  search of the same file finds none. `unread_page` is the first page that shows a barcode the reader could not read
  (`BarcodeBox`: a filled rectangle with many edges one way and hardly any the other), for the OCR (docs/ocr.md, "Close-up of a
  barcode"). So an unchanged book is read once, an interrupted run continues with what is left, and a better
  decoder retries only the misses. A result is saved only if the file still has the size and time the search started with.
- **When**: a `ReadBarcodesTask` per library, queued after each analysis that analyzed books, when the option is switched on, and at
  startup. It is the queue's third tier (`ServerTask.Lowest`): dequeued only when no normal or low-priority task waits. Between books
  it gives way (queues itself again and ends) as soon as another task is queued (`TaskQueue.HasWaitingAhead`), waits while
  conversions run or wait (polling once a second, giving way if a task is queued meanwhile), and pauses while someone reads
  (`ServerActivity.IsInteractive`, at most 10 s per book, so a client that polls without pause slows it down but never stops it).
  Several books at the same time (`Application/Identification`): `IdentificationWorkers` turns the server setting
  `IdentificationSpeed` into a number of books (`QUIET` 1, `BALANCED` half the processors, `FAST` all but one), and
  `BookSearchRunner` runs the search with that many workers, each asking before every book whether to give way; the workers take
  their books from an `IBookQueue` (a list for the barcode search; `EvidenceOrder` for the OCR: series with a code first, see
  docs/ocr.md "When it runs"). While someone
  reads the books are searched one at a time, each after the pause above, whatever the number. The setting is read at every
  book: when it changes, the running search stops like one that gives way and starts over with the new number. So that the
  workers do not wait for each other, the background image slots grow to the number of workers when that is more than
  `ImageWorkers` (`PriorityGate` takes its slot count from a function), and a book being searched has a place of its own in the
  archive cache (`ArchiveCache.ReserveForBackgroundWork`), so the searches neither push out a reader's archives nor each
  other's. Measured on 32 real comics (CBR, 4-core VM): the barcode pass 11.4 s, 7.5 s and 6.3 s with 1, 2 and 3 workers, of
  which about 3.7 s is the start of the run and not the books. Within the lowest tier the tasks keep an order (`ServerTask.LowestOrder`): the barcode
  searches of all libraries, then the repeated pages (`HashPagesTask`) and ACBF panels (`ReadPanelsTask`), then the OCR. Tasks of
  one order do not take turns, so the repeated pages and panels, which can run for hours on a large new library and show no
  progress, come after the barcodes: a barcode search that gave way while conversions ran used to wait behind them. A search that gives way queues itself again (`TaskQueue.GiveWay`) ahead of the other libraries' searches of its order and of the OCR,
  and the OCR gives way to a barcode search queued meanwhile, so every barcode is read before the slower OCR starts (it used to
  take turns with the barcode search after each lookup). The library's background priority comes before that order (see
  "Background priority of a library"): a high library's OCR goes before a low library's barcode search.
- **Reading the page**: archive and EPUB pages through `PageService.ReadPageAsync` (a solid archive's converted CBZ when there is
  one); an archive opened only for this is closed again so the readers' `ArchiveCache` is not displaced. A PDF page from its converted
  CBZ, else rendered by PDFium at 1600 px long edge at `PdfPriority.Bulk`. `ImageService.ReadLuminanceAsync` decodes to 8-bit grey in
  a background image slot (readers first, see "Readers before background work"), halving (a JPEG through the scaled IDCT) while the
  long edge stays at least `ComicBarcodes.MinLongEdge` (2400 px, `BarcodePages.MinLongEdge`): a 300 dpi scan is read at full size,
  a 600 dpi scan at half. Halving further loses codes: at about 2 px per bar module, edges that fall between pixels blur into grey
  (measured, `docs/benchmarks.md`, "Barcodes"). Up to reader version 3 the limit was 1800 px, which halved a digital album of
  2560 × 3600 to 1800 and lost its small barcode (about 3 px per module at full size; 7 of 27 barcodes missed in a real
  collection).
- **Memory**: one grey buffer per `ImageService`, reused from book to book (not the shared array pool, which would keep one per
  background thread) and dropped with ImageSharp's pool when the service is idle or the idle trimmer runs; the page is never
  copied again, also not for the pass that reads it turned by 90 degrees (a view over its columns). About 50 KB of small
  allocations per page; the search adds about 12 MiB while it runs and nothing once trimmed (`docs/benchmarks.md`, "Barcodes").
- **Decoder** (reader version 6, `EanRow`): our own, managed code without a library. `ComicBarcodes` reads about 400 rows spread over
  the page, then as many columns (a barcode printed sideways), each in both directions. In a row the edges between bars and gaps
  are placed between pixels, where the luminance crosses halfway between the darkest and the lightest pixel of the surroundings;
  how much too thick or thin print and scan made the bars is measured on the guard bars, whose widths are known, and taken off every bar;
  then each digit is the pattern with the smallest difference, when it fits clearly better than the second. A row that gives
  nothing is read once more sharpened: at 1.5 to 2 pixels per module the thin bars are grey. A code counts when its check digit is
  right and three rows read it (rows next to each other: five); beside another code an ISBN wins. Up to version 5 this was
  ZXing.Net with thresholds of our own; the comparison on real covers, also with zxing-cpp and ZBar, is in `docs/benchmarks.md`, "Barcodes".
- **Progress**: counted with the library's last tracked task (like its conversions, also after it ended), else a task of its own of
  kind `BARCODES`: `barcodesTotal`, `barcodesDone`, `barcodesFound` in `ScanProgressDto`. They count the library's whole search
  from the stored results (`IBarcodeRepository.CountAsync`), not one run: a result belongs to the book id, which a move or rename
  keeps, so a rescan changes them only by books added or deleted. Every scan queues the search, also with nothing to read, so the
  counts follow deletions; a new task takes the counts of the library's last one over until then. The library stats count books per ISBN
  source and, for admins, the books still pending.

### ISBNs from imprint pages (OCR)

Library option `importOcrIsbn` (off by default: processor time and memory). Books still without an ISBN after the barcode search
get the one printed on their imprint page, read by text recognition (`Application/Ocr/OcrService.cs`, which pages in the shared `ImprintSearch`, the engine in `StripWolf.Ocr`): a `ReadIsbnTextTask` of
the lowest tier, run only once no barcode search waits (of any library), several books at the same time like the barcode search (`IdentificationWorkers.OcrBooks`, each worker with models of its own) with the same rules for giving way, conversions and readers.
A cheap text page test (`TextPage`, a small greyscale copy) picks the front and back pages that hold only text; only those are read
by ONNX Runtime with RapidOCR's PP-OCRv6 models (detection, then recognition per line; models loaded for one run), and
`IsbnText` takes a labelled or 13-digit ISBN with a valid check digit. When none of them has one, the back cover is read as a
whole (no text page test) for the numbers under a barcode the barcode search could not read; there a bare ISBN-10 with hyphens
counts too. On the covers and pages 2 and 3 it also takes a UPC with its add-on (`IssueCodeText`; the front cover is read when
the barcode search found no barcode and something on it may be one, `BarcodeBox.MayShow`), completed from the library's known series codes when the small outer digits are missed,
stored as a GTIN with the source `OCR` for duplicates and the Metron lookup. State per book in `book_ocr` (file state, reader version,
result, page, line, code), `isbn_source = 'OCR'`. Pipeline, rules, memory and platforms: `docs/ocr.md`.

Both searches' results can be taken to another server per book file: an identification file (download/upload on the Backups page,
`known_identification`), whose records books with the same file hash take over (also in libraries that do not search) before a search would read them
(`KnownIdentificationService`, docs/identification-file.md).

### Helpers

Other computers can take part in both searches ([helpers.md](helpers.md)). The waiting books of a library's search are one
`SharedSearch`, which the server's own run and `HelperDesk` take from; a taken book belongs to one of them until it is done or
returned. Results of a helper go through the same `StoreAsync` as the server's.

### ISBN lookup

Library option `lookupIsbnMetadata` (off by default: it sends ISBNs to third parties). Books with an ISBN get their empty details
from the Deutsche Nationalbibliothek (SRU, MARC 21), Open Library and Google Books (`Application/IsbnLookup/IsbnLookupService.cs`, HTTP clients and
parsers in the shared `StripWolf.Catalogues`): a `LookupIsbnTask` on the worker's own network lane (`ServerTask.NetworkOnly`), one book at a time, beside the scans and the
barcode and OCR searches, which only queue it and never stop for it; an admin's pause stops it. When every catalogue is blocked it
plans itself for the end of the first block (`Scanning/PlannedTasks`: tasks queued at a planned moment, one timer, in memory). Answers are cached per ISBN and catalogue, books are recorded with the ISBN they were looked up with; values from
ComicInfo.xml, EPUB metadata and edits always win, locked fields are never touched; values a PDF's document information filled
are replaced (see "PDF and EPUB", "PDF metadata"). Rules, limits and configuration:
`docs/isbn-lookup.md`.

### Duplicates

`GET /api/stripwolf/v1/admin/duplicates` (`DuplicateRepository`) groups books that are in the collection more than once:

- `FILE`: the same `book.file_hash` (XXH128 of the whole file, library option "Hash files"), across libraries.
- `ISBN`: the same ISBN among books whose files are not all identical (otherwise the group says nothing new): a book's own
  (`book_metadata.isbn`) or one of its other ISBNs (`book_isbn`, the others the OCR read beside it, docs/isbn-lookup.md "Several
  ISBNs"); a book that has the key only as an other ISBN is marked `otherIsbn`.
- `GTIN`: the same barcode number that is not an ISBN, among books whose files are not all identical. `book_gtin` holds per book
  and source (`COMICINFO`: the ComicInfo.xml `GTIN`, written with `book_comicinfo`; `BARCODE`: `book_barcode.code`, written with
  the scan) the key of `Gtin.DuplicateKey` (Domain): digits with a valid check digit, as EAN-13 (or EAN-8, or `main+addon`), and
  nothing for ISBNs, periodical codes shared by every issue (ISSN `977`, German press `414`/`419`/`434`/`439`, North American
  UPCs, all unless an add-on names the issue) and in-store or coupon codes. `M0001Initial.AddBookGtin` makes the table on older
  pre-release databases and fills it from the stored GTINs and barcodes.

The server does nothing with duplicates by itself: every copy stays in the catalogue. An admin can record the copy to keep per group
(`duplicate_choice`, `M0001Initial.DuplicateChoiceSql`, also run on older databases like the conversion history; keyed by reason and key; a choice whose book left the group counts as
undecided) and download the other copies of decided groups as a cleanup list (`GET admin/duplicates/cleanup`, CSV or one path per line).
A book kept by one group is never listed because another group kept a different book. Files are deleted only by "Delete the other
copies" on the page, which the client offers only when every other copy can be deleted (it lies in its library's write folder, or
under a writable root) and which uses the normal file delete (`DELETE /api/stripwolf/v1/books/{id}`, which refuses the others
anyway, and deletes the book's stored CBZ with it). A CBZ made by a conversion is not a book, so it is never a member; its book is
marked `converted`.

One query per request: candidate keys come from a `GROUP BY` over the partial indexes `ix_book_file_hash (file_hash, deleted_date)
WHERE file_hash <> ''` and `ix_book_metadata_isbn (isbn) WHERE isbn <> ''` (only keys that appear more than once), then the
caller's visibility (`AccessSql.Books`, `SupersedeSql.ListedFor`: not deleted, ignored or superseded, libraries and age/label
restrictions) is applied to the members and a group must still have two of them. Groups are paged in SQL; the books of one page
are loaded in a second query. Each user sees only groups of books they can see; the browser page is admin only. Books that share
only some pages are not grouped; single repeated pages are the next section.

### Repeated pages

Scanner credit pages, publisher adverts and other images that recur in many books, for libraries with Komga's option `hashPages`
(off by default; `Application/PageHashes/PageHashService.cs`, `PageHashRepository`). Komga hashes the first and last three pages of
every CBZ, which reads those pages of every book. This server reads nothing extra to find candidates:

- ZIP (`ZipArchiveEntry.Crc32`), RAR and 7-Zip (SharpCompress' `Crc`) declare a CRC-32 per entry in the entry list the analysis
  reads anyway; `ComicArchiveEntry.Crc32` carries it and the analysis stores it in `media_page.crc32` (NULL when the format has none:
  TAR, ACBF, PDF, RAR5 entries with another checksum). `media.page_crcs` says the CRCs were read; books analyzed before (older
  pre-release databases) get them from their archive's entry list (no page decompressed) the first time the option runs.
- A CRC and size pair in at least `StripWolf:RepeatedPageMinBooks` (default 3) different books of libraries with `hash_pages`
  (identical files count once: `book.file_hash`, else the book) makes a candidate (two passes over the page table, `PageHashRepository.ListPagesToHashAsync`; no index holds every page's checksum). Only candidate pages are
  read (`PageReader`, a solid archive's page from its converted CBZ) and hashed: XXH3-128 of the bytes into `media_page.file_hash`,
  Komga's page hash, which confirms the candidates. A new analysis keeps the hash of a page with the same CRC and size.
- `HashPagesTask` (lowest priority, `LowestOrder` 2: after the barcode searches, before the OCR; after scans of a library with the
  option and at startup) does both, gives way to any other
  task and pauses while someone reads, like the barcode search; archives it opened only for itself are closed and dropped from
  the file cache.

An admin decides per hash (`page_hash`, Komga's actions): DELETE_AUTO or DELETE_MANUAL **skip** the page, IGNORE keeps it and takes
it off the list of unknown hashes (hashes of at least the minimum number of different books without a decision). Files are never
changed: `GetPageInfosAsync` marks a page `Skip` when its hash has a skipping decision and its book's library has `hash_pages`
(`PageHashSql.Skipped`, the primary key and `ix_media_page_hash`), unless every page of the book would be skipped. The StripWolf API
sends it as the page field `skip`; the browser reader skips it like a ComicInfo `Deleted` page; a cover is not made from it (see "Covers"); the page keeps its number, is
still served, and read progress counts it as before. Turning the option off stops the skipping and the hashing; the stored hashes
stay. Endpoints: `docs/stripwolf-api.md`, "Repeated pages".

### Panels

The frames of a comic's ACBF document are stored as the panels of its pages (`page_panel`, `PagePanelWrites`, `PanelRepository`):
written by the analysis (`BookAnalysis.PageFrames` → `MediaPageInput.AcbfPanels`, normalized by `AcbfPanels` in the Formats package, `StripWolf.Formats.Panels`), kept
across re-analysis when a person drew them, and read for older books by `ReadPanelsTask` (`Application/Panels/PanelService.cs`,
lowest priority, `LowestOrder` 2, after the barcode searches). Files are never changed. Details: `docs/panels.md`.

## Reading

`GET /api/stripwolf/v1/books/{id}/pages` lists the pages with ComicInfo's page type, double-page flag and bookmark and the repeated-page `skip` flag (Komga's `GET /api/v1/books/{id}/pages` without them); page numbers always follow the archive (a page typed `Deleted` or marked `skip` is listed and served; the browser reader skips it). `GET .../books/{id}/pages/{n}` streams one page straight from the archive entry (1-based, `zero_based=true` supported). `convert=jpeg|png` and the `Accept` header trigger conversion only when needed (e.g. TIFF for a browser). A small LRU keeps the last few archives open so consecutive pages do not reopen the file. Page thumbnails and book files (`/file`, with `Range`, `ETag`, `If-Range`) are streamed, never buffered whole.

### Other archives

A RAR, 7z or TAR archive that is not solid is read page by page like a CBZ, so by default it stays as it is. The library option
`convertArchives` (default off, needs `convertToCbz` and a place for the CBZs) converts these too: only a CBZ can hold the book's details
(`docs/comicinfo.md`, "Writing details into the files"), and the CBZ can take the original's place ("Replacing the originals"). They
are repacked like solid archives, but never into the converted cache, which would gain nothing (`ConvertibleBooks.IsPlainArchive`,
`CanConvert` stays false for them). This may be most of a library and take days, so they have the last priority
(`ConversionPriority.Archives`), and the barcode search and the OCR do not wait for them as they do for other conversions. An import
converts such a file before it is placed, like a solid one.

### Solid archives

Solid RAR and 7z archives can only be decompressed from the start, so reading page *n* decompresses every page before it: page
access in large solid archives is slow and costs CPU on a NAS (the archive cache, `OpenArchives`, helps only within one archive).
The analysis therefore records whether a CBR (RAR4 and RAR5: the archive header's solid flag) or CB7 is solid (`media.solid`, from
SharpCompress' `IArchive.IsSolid`; 7-Zip writes solid archives by default, so most CB7 files are solid), and solid books are
converted to CBZ by the conversion worker below, exactly like comic PDFs and EPUBs: after a scan (`ConvertOnScan`, library option
`convertSolidArchives`, default on), when a reader opens one (unless the option is off), or on request. Where the CBZ goes is the
same: the library's write folder (`convertToCbz`), else the converted cache (ahead of time, pinned); once the CBZ is stored or in
the cache, `PageService` reads pages and page thumbnails from it (the entry `0001.jpg` … of the page; same bytes, so ETags and
media types do not change). Until then, and when the conversion fails, pages come from the solid archive as before.

The barcode search and the OCR read several pages of a book, some at the front and some at the back, and ask for the back cover
first. On a solid archive without a CBZ each of those pages would be a pass of its own from the start of the archive, so they
fetch their pages together (`Reading/PagesAhead.cs`, from `PageReader.Ahead`): the wanted pages are split at their widest gap
into a front and a back group, and the first page asked of a group reads that whole group in one sequential pass
(`IComicArchive.ReadEntriesUntil`, which stops after the group's last page) and holds the other pages' bytes until they are
asked for. A search that finds its code on the front pages never reads to the back; one that needs both reads the archive twice
instead of once per page. At most 64 MiB are held per book; a page that does not fit, or a pass that fails, is read the usual
way. Measured on eight real solid CBRs of 30 to 150 MB: the OCR of the five books without a barcode took 12.7 s instead of
28.4 s (one worker); the barcode search stayed at 9 s, because its front pages are cheap to reach either way. A converted CBZ
always wins: with one, no pages are fetched ahead.

`Files/Archives/CbzRepacker.cs` writes the CBZ in **one sequential pass** (`IComicArchive.ReadEntries`, never random access): each page
entry is copied byte for byte into a stored (not deflated) ZIP entry named by its page number, in page order. A page that comes
earlier in the archive's physical order than its turn is spilled to a temporary file (in `DataPath/cache/tmp`, deleted at once and
swept at startup) and written when its turn comes, so memory stays at one copy buffer plus the small metadata files. The
archive's shallowest `ComicInfo.xml` is copied unchanged (one is generated from the book's metadata when there is none) and other
small text metadata files (`.xml .txt .nfo .json .acbf`, at most 1 MiB each, 16 files) are kept under their sanitized final name
component; entry names are only looked up, never used as paths, and junk is skipped. Limits: the archive's entry count and entry
size (`ArchiveLimits`, as for analysis and reading) and in total 20 times the file size plus 64 MiB (like uploads). The CBZ is
written to a temp file and moved into place (cache commit or `LibraryFiles.MoveInto`), like PDF and EPUB conversions. Encrypted
archives are UNSUPPORTED at analysis and never converted; a damaged one fails with the reason on the Conversions page.

Standalone **ACBF** documents (`.acbf`, the page images embedded as base64 in one XML file) take the same path: page *n* is found by
reading the document from the start, so they are `media.solid` and repacked by `CbzRepacker` (whatever `convertSolidArchives` says),
and their CBZ gets a `book.acbf` that keeps the frames for the StripWolf app. Metadata, page order and limits: `docs/acbf.md`.

### PDF and EPUB

**Scan time** (no rendering): a PDF is opened with PDFium, its page count and page sizes read, and up to ten pages spread over the
book sampled: a page whose largest image (or all its images together: scans stored as strips) covers at least 85 % of it, or one image
of at least half the page that fills 90 % of its height or width (a scan fitted to a page of another shape, such as a comic page on
US Letter), with at most 40 characters of text is an image page, one with 200 or more characters a text page. Text in short lines over such
a picture is the lettering of a digital comic (shop-bought PDFs letter the cover title and the balloons as real text, up to a
thousand characters a page, every line at most a quarter of the page wide): a covered page whose visible text objects include at
most two that are 40 % of the page wide or wider is an image page whatever its amount of text; more such lines are running text
(an afterword printed over a picture). PDFium makes one text object per text-showing operator, so a generator that writes running
text word by word would pass as lettering; on a page covered by a picture that is accepted. Text that is only drawn invisibly (render
mode 3, the OCR layer scanner software puts under a page image) does not count. 80 % image pages make the book `COMIC`, at most 20 % image pages and half of them text make it
`TEXT`, anything else `UNKNOWN` (`media.content_kind`). The sampled pages and what each looked like (pictures' share, fitted, visible
characters, wide lines) are kept as JSON in `media.content_samples`, so the ignored files list can say why a PDF needs a look. Every readable PDF is READY with pages (`mediaProfile` `PDF`); encrypted
PDFs are UNSUPPORTED, broken ones ERROR. An EPUB is read with `EpubReader` (`StripWolf.Formats/Epub`) (ZIP + XML, no HTML engine): fixed layout
(`rendition:layout` `pre-paginated`) with image pages, or a spine of documents that each show one image (`<img>` or SVG
`<image>`) with almost no text, is `COMIC` and READY with the images as pages in spine order; a reflowable text EPUB is `TEXT` and
stays UNSUPPORTED (download only, never converted). The cover of a PDF is its first page; of an EPUB its cover image. The OPF
metadata (title, creators by role, publisher, language, date, description, ISBN, subjects, series from `calibre:series` or
`belongs-to-collection`) is applied like a ComicInfo.xml when `importEpubBook`/`importEpubSeries` are on.

**PDF metadata** (`Pdf/PdfMetadataFallback.cs`, `ScanRepository.ApplyPdfMetadataAsync`): a PDF has no ComicInfo.xml, but its
document information often names the album. At every analysis its `/Title`, `/Author` (writers, split at `;`, `&`, `/`, "and",
"und", "et", "en"; a comma does not split, it may separate last and first name), `/Subject` (summary) and `/Keywords` (tags, split
at commas and semicolons) fill book fields that are still empty, never a locked one: the title only while it is the plain file name
the scanner set (as for ISBN lookups, a title read from the file name stays), the summary only while empty, writers and tags only
while the book has none. Values that a scanner, office program or PDF library writes there are dropped: placeholders ("Untitled",
"Unbenannt", "Sans titre", "Naamloos", "Scan 0012", "IMG_4711", "Document1"), file names and paths ("Microsoft Word - album.doc"),
tool names ("Adobe Acrobat", "ABBYY FineReader", "calibre (6.29)"), account names ("Administrator", "Microsoft Office User") and
e-mail addresses, values without letters, a title equal to the file name, a subject repeating the title. What was filled is kept in
`book_pdf_metadata`: such a field still counts as empty for an ISBN lookup (a catalogue knows better) and for the next analysis (a
changed PDF updates it), while a field changed since by ComicInfo.xml, a catalogue or an edit (even one saving the same value) is
the other source's and stays. The `name` always stays the file's.

**Pages** (`Reading/PdfPages.cs`): a PDF page comes, in this order, from the book's converted CBZ, from the page cache
(`DataPath/cache/pages/{bookId}-{hash}-{n}.jpg`; the hash covers the file state and the render settings), as the page's own JPEG
(exactly one upright JPEG image covering the page, single DCTDecode filter, not CMYK: the bytes are sent unchanged), or rendered
with its long edge at `PdfRenderLongEdge` and encoded as JPEG (`PdfJpegQuality`) into the page cache. A page that is one picture with
margins (unrotated, one image and at most invisible OCR text, at least half the page, filling 90 % of its height or width, such as a
scan centered on US Letter) is rendered cut to the picture and never larger than the image's own pixels; the analysis records the
picture's size as the page size. Comic EPUB pages are streamed
from the ZIP entry like a CBZ page. Opening a comic or unknown PDF also queues its conversion to CBZ; opening an included text PDF
does not (its pages are rendered and cached on request, the conversion only runs when its CBZ is asked for or `convertTextBooks` is on),
because converting a long text PDF renders every page for a reader who usually looks at a few.

**PDFium** is not thread-safe: `Files/Pdf/PdfService.cs` runs every call on one dedicated thread (16 MB stack) fed by a priority
queue (reader requests before covers and analysis before conversions; at most 256 waiting, then 503), and a process-wide lock
guards PDFium if more than one service exists (tests). Rendering is progressive and pauses every 50 ms to check the request's
cancellation (a closed connection stops the work) and `PdfRenderTimeoutSeconds`. Before rendering, a page's objects are counted
(at most 200 000, form objects included) and an image that PDFium decodes in full (Flate, LZW, raw data, a progressive JPEG) larger
than `MaxImagePixels` is refused, so a decompression-bomb image is never decoded. Images that PDFium decodes in parts may have
eight times as many pixels: a baseline JPEG is decoded line by line and scaled down by libjpeg, JPEG 2000 at a reduced
resolution, CCITT and JBIG2 at one bit per pixel. High resolution scans have 150 to 400 megapixels; measured with 360-megapixel
pages rendered at 2000 pixels: baseline JPEG 210 MB peak RSS and 2.5 s, JPEG 2000 180 MB, CCITT 120 MB, but progressive JPEG
1.2 GB and Flate 2.1 GB. Whether a JPEG is progressive is read from its frame marker. Such a page is never passed through as its
own JPEG (a reader would refuse it), it is rendered at the long edge. A conversion that failed on one of these limits can be tried
once with raised limits by an admin ("Try anyway" on the Conversions page, `PdfLimits.Raised`: 4 × `MaxImagePixels` for images
decoded in full, 16 × for scans, 4 × the conversion time limit); the job carries the flag, nothing is stored. At most two documents stay open (closed after 60 s idle, or after 48 MB of image data was read through them,
because PDFium keeps loaded data until the document closes). The bindings (`Files/Pdf/PdfiumNative.cs`) are source-generated
`LibraryImport`s (Native AOT safe); `libpdfium.so` comes from the NuGet package `bblanchon.PDFium.Linux` (linux-x64 and
linux-arm64, glibc, needs only libc, libm, libpthread and libgcc_s) and is published next to the binary; the standalone
downloads for Windows and macOS (`docs/install.md`) take `pdfium.dll`/`libpdfium.dylib` from `bblanchon.PDFium.Win32`/`macOS` of
the same version (`StripWolf.Server.Files.csproj` restores only the package of the target operating system).
`StripWolf.Server --self-check` renders a built-in PDF page; the Dockerfile runs it in the final image. PDFium runs in the server
process: a crash in it (malformed input that its own checks miss) would end the process; the container restarts it.

**Print PDFs** hold each page's art as a JPEG of the four printing inks (CMYK or YCCK, 8 to 13 megapixels) with the printer's colour
profile, and the lettering as drawings over it. PDFium converts every pixel through the profile and shrinks the picture then (1.3 to
2.7 s a page). So `PdfService` first replaces such pictures: `Imaging/PrintPictures.cs` decodes them scaled down (1/2, 1/4, 1/8, never
smaller than drawn) and converts only the pixels that are left, PDFium draws the page with them (0.2 to 0.3 s). ImageSharp cannot do that
with the JPEG as it is: it reads four inks by the rules of a JPEG file of its own (255: no ink; in a PDF 0 is, unless `/Decode` says
otherwise) and mixes the black of YCCK into the colours before it applies the profile. So `Imaging/JpegInks.cs` copies the entropy-coded
data into two JPEGs, the colour inks and the black one, without loss, and `Imaging/InkColours.cs` lets ImageSharp convert a grid of
17 points per ink through the profile once, adds the black point compensation PDFium applies and interpolates between them (at most 4
levels from Little CMS with a FOGRA39 profile). What
the samples mean and whether the image has a mask stands only in its PDF dictionary, which PDFium's API does not show: it writes a copy of
the page, in which `Pdf/PdfImageDictionary.cs` reads it. Anything not understood (a mask, another `/Decode`, no profile, a progressive or
subsampled JPEG, other filters) is left to PDFium. PDFium keeps a replaced picture as long as the document is open, so the document is
closed after the page. A page costs about 60 KB of managed memory: the JPEG parts, the pixels and the colour grid (1.3 MB a profile, at most
three) are native. Reading a new profile allocates about 10 MB once, inside ImageSharp for the most part.

**Image pipeline** (`Imaging/ImageService.cs`, at most `ImageWorkers` at a time, ImageSharp with a capped pool that the idle
trimmer releases): no page, upload or rendered bitmap is held in one large managed array. Request and conversion buffers are
`Application/IO/PooledBufferStream.cs` (64 KiB pooled blocks, seekable, bounded by the caller's limit), so a 3 MB page never lands on the
large object heap; PDFium renders 24-bit BGR into native memory (`Application/IO/NativeBuffer.cs`, freed when the page is disposed), which
ImageSharp encodes in place (`Image.WrapMemory`, no copy); a page whose pixels are all gray (within 2 levels) is encoded as a
one-channel JPEG. JPEG sources are decoded as RGB (no alpha) and thumbnails use the decoder's DCT scaling; PNG and other sources
with transparency are flattened on white for JPEG targets. Transcoding to PNG uses the fastest zlib level (about five times faster
than the default, files about 15 % larger). Thumbnails drop EXIF, XMP and IPTC metadata after orienting (an editor's XMP packet can
be larger than the thumbnail) and keep the ICC profile. The converted CBZ is written entry by entry into a temp file: PDF pages are
encoded straight into the zip entry (or copied from the page cache), other pages are copied, all stored without compression.

**Conversion** (`Conversion/`, its classes are in the [developer guide](developer-guide.md#where-is-it); one job at a time, background): a CBZ of stored (not deflated) page images
(`0001.jpg` …, PDF pages as above, EPUB images and solid archive pages as they are, see "Solid archives") and a `ComicInfo.xml` (`StripWolf.Formats/Metadata/ComicInfoWriter.cs`: the book
and series metadata, the PDF's title/author/subject/keywords as defaults, page types, the PDF outline as bookmarks). Requested
conversions (`?rendition=cbz`, a reader opening the PDF) go to `DataPath/cache/converted/{bookId}-{hash}.cbz` (atomic: temp file and
rename; a changed source gets a new name and the old file goes); library conversions (`convertToCbz`) are stored in the write folder
for the same book (see "Read-only libraries, write folders and writable roots"). `PdfPages.ConvertedFile` prefers the stored CBZ
(while it was made from the book's current file) over the cache. When a stored CBZ already exists for a book the database does not
know it for (a reset database), the conversion takes it as it is when it is newer than the original (a CBZ gets its final name only
once complete). Each conversion pass deletes the stored CBZs whose original file is gone, judged by the files alone.

**Conversion right after the scan** (`ConvertOnScan`, default on): when a scan has analyzed a library, a low-priority task (after
every queued analysis and its covers, alongside hashing) queues every READY comic PDF and comic EPUB (text PDFs only with
`includeTextBooks` and `convertTextBooks`; PDFs of kind `UNKNOWN` wait for a reader) and every READY solid archive (with
`convertSolidArchives`) that has no current CBZ; with `convertArchives` also the other archives ("Other archives"). Where it goes:

- the library stores its CBZs (`convertToCbz` with a write folder, or a writable root): a library conversion, stored for the book
  as above. `convertToCbz` defaults to `true` for a new library whose creation request does not send it, when it has such a place;
- otherwise the converted cache, **ahead of time**: `{bookId}-{hash}.pinned.cbz`. Pinned files may fill 80 % of
  `ConvertedCacheMaxBytes`; trimming takes unpinned files first, so conversions ahead of time never evict each other and readers'
  conversions on demand never evict them while there is room (only a lowered limit does). Before a book is queued, its source size
  is reserved against that share; when it is full, the remaining books stay unconverted (converted on first use, as before, into the
  unpinned part) and are counted for the admin view ("N books not pre-converted"), so nothing churns. Pinned files of deleted or
  changed books are removed at startup and by the daily maintenance.

The conversion worker runs one job at a time in priority order: requested (`?rendition=cbz`, "convert now"), a reader who opened the
book, library conversions, conversions ahead of time, archives that are not solid; PDF rendering for it uses PDFium's lowest priority, so readers always come
first. It stops with the server (the half-written temp file is deleted; the conversion temp folder is emptied at startup). A CBZ for the write folder is written there, next to where it is stored, under a hidden name (`.<id>.stripwolf-converting`) and renamed when it is complete, so a write folder on another volume than `DataPath` gets each CBZ written once, not written to `DataPath/cache/tmp` and then copied; such a file left by a killed server is deleted after a day by the library's next conversion pass. Jobs are in memory; at startup the conversion pass of
every library with books to convert is queued again, and books with a current CBZ are skipped, so a restart resumes without converting anything twice. While a comic EPUB
waits, it is read from the EPUB as before. Admins see the queue, the running book with its progress and source (PDF, EPUB, solid RAR,
solid 7z, RAR, 7z, TAR), recent failures (the latest 200, in memory) with "retry", and the cache in the "Conversions" view (`/api/stripwolf/v1/admin/conversions`). Both caches are bounded LRUs (`Reading/DiskCache.cs`): names are made by the server and
checked against `[A-Za-z0-9._-]`, leftovers are swept and the size trimmed at startup, a file in use by a response stays readable
when evicted.

## Live updates

`GET /api/stripwolf/v1/events` (StripWolf API) and `GET /sse/v1/events` (Komga API) stream Komga's server-sent events (names and
payloads: `docs/komga-compatibility.md`, "Server-sent events"); only the StripWolf stream adds the StripWolf events
(`StripWolfScanProgress`). Both are authenticated like every endpoint (API key, Basic or the session cookie; the browser reads
the StripWolf stream with `fetch` and `X-Requested-With`, so a 401 never opens a password dialog). Everything goes through one
in-process hub, `Web/Events/EventHub.cs`:

- **Source**: the change log (the table behind the StripWolf sync), so every write that a client could see is covered without
  hooks in the scanner or the repositories. `Database.Committed` (raised after each write transaction) and `TaskQueue.Changed` only
  set a flag and schedule a flush; publishing never waits and never slows a scan.
- **Nothing while nobody listens**: with no open stream the signals return at once, no change log row is read and no payload built;
  the next subscriber starts at the latest change (nothing is replayed).
- **Flushes** run at most once a second (`FlushInterval`), read at most 5 000 change log rows (`ChangeFeedRepository`, coalesced per
  entity; a larger backlog continues in the next flush) and build each event once per distinct access. "Added" versus "Changed"
  comes from the entity's creation time against the last change already read.
- **Filtering**: series and book events go to a user only when that user's access sees them (the same SQL as every list: libraries,
  age and label restrictions, ignored files); deletions by the library the entity was in; read progress only to its owner;
  collections and read lists with their series or book ids reduced to the visible ones (restricted users hear only of those
  that show them something); library events by library; `TaskQueueStatus` only to admins (when it changed, at most once a flush).
- **Scan progress** (`Scanning/ScanProgress.cs`): the scanner adds to a few `Interlocked` counters per library task (files found,
  compared, books analyzed and their bytes, new, changed, deleted, errors) and, at most once a second as books finish, writes a
  sample into a fixed ring for the speed over the last 30 seconds; nothing is allocated per book. It also counts the analyzed books
  that ended out of the catalogue, and the conversion worker counts the conversions queued after the scan (each job points at the
  library's current task; waiting jobs move to the next scan) as they start, convert or fail, so a finished scan is sent again
  while its conversions go on. Its change signal only sets a
  flag in the hub; with an admin listening, each flush sends `StripWolfScanProgress` for every running scan the admin can see
  (once a second while one runs, for elapsed time, speed and throttling) and once more when it ended. The same numbers answer
  `GET /api/stripwolf/v1/admin/tasks/progress`. With `?libraries=true` (the library list, when it opens and every 5 s while conversions
  go on) that adds per library the conversion queue and failures (in memory), how many of the books it converts have a CBZ (one
  indexed query over the library's convertible books, an in-memory lookup of the converted cache per book) and the counts of the
  ignored files list; nothing of this is computed otherwise.
- **Coalescing**: more than 50 events for one subscriber in a flush (a scan adding many books) become one `SeriesChanged` per series
  (and `ReadProgressSeriesChanged` for read progress); still more become one `LibraryChanged` per library. A full scan of thousands
  of books therefore sends a handful of events per second.
- **Bounds**: each stream has a queue of 128 events that drops the oldest when the client does not keep up; at most
  `EventStreamsPerUser` (4) streams per user and `EventStreamsTotal` (64) in total (429 with `Retry-After`); a comment every 30 s
  keeps idle streams and proxies alive (`X-Accel-Buffering: no`); a stream ends after an hour, so the client reconnects and is
  authenticated again; a disconnect removes the subscriber at once.
- **Credentials**: a stream must not outlive what it was opened with. A user's streams get `SessionExpired` and end when an admin
  edits or deletes the user, the password changes, an API key is deleted, the user signs out or logs out everywhere, or their
  access changes; server shutdown ends every stream.
- **Activity**: open streams do not count as requests for "Readers before background work" or the idle trimmer, and the browser's
  reloads after an event carry `X-StripWolf-Refresh: live` and are not interactive, so a tab left open does not slow a scan down.

Idle memory with one browser connected is the same as without (about 75 MB RSS after the idle trim in a quick measurement).

## Memory

A NAS has little RAM, so the server keeps what it holds while idle small (measured in `docs/benchmarks.md`, "Idle memory"):

- **Garbage collector**: workstation GC, not concurrent (no background GC thread), with a gen0 budget of at most 4 MiB
  (`System.GC.Gen0MaxBudget` in the project file). The runtime's own limit for this GC mode is up to 200 MiB, and the GC keeps a
  budget's worth of memory committed; with it 1,500 requests grew the heap to 150 MiB, which stayed.
- **Native heap**: glibc is limited to two malloc arenas at startup (`Infrastructure/NativeHeap.cs`, unless `MALLOC_ARENA_MAX`
  is set); the default of eight per core leaves freed memory of SQLite, ImageSharp, zlib and PDFium spread over many arenas.
- **Idle trimmer** (`Infrastructure/IdleTrimmer.cs`): requests (a middleware first in the pipeline; health probes do not count)
  and background work (each task of the task worker, each conversion) are counted (`Infrastructure/ServerActivity.cs`). When nothing has run for `IdleTrimSeconds` (default 60) and something ran
  since the last trim, it closes the archives no one reads, releases ImageSharp's pooled buffers, closes the database's idle read
  connections but one and empties SQLite's page caches (`PRAGMA shrink_memory`), runs one blocking, compacting garbage collection
  (`GCCollectionMode.Aggressive`, which also returns the freed heap regions) and trims glibc's heap (`malloc_trim(0)`, glibc only).
  That takes some tens of milliseconds once per idle period and never runs while a request or task is in flight. Requests that
  come more often than the delay (an open browser tab, an app, a proxy's health check) would keep the server from ever being
  idle, so it also trims when no background work has run for the delay and nothing is in flight, at most once every ten delays
  (`IdleTrimmer.BusyTrimFactor`).
- **File cache**: Linux keeps every file the server reads or writes in its page cache until it needs the memory, and charges
  that cache to the container's control group, so Docker and Synology's Container Manager count it as the container's RAM: one
  scan of a 5 GB library showed 5 GB. Background work therefore tells the kernel when it is done with a book
  (`IComicFiles.ForgetCachedFile`, `posix_fadvise(POSIX_FADV_DONTNEED)` in `Files/Caching/FileCache.cs`): the analysis (with the
  hash and the cover), hashing, the barcode and OCR searches (unless a reader has the book open) and conversions (the source and
  the CBZ written, after it is flushed to disk). A reader's pages keep their cache. Measured on 1,020 test books: the container
  went from 5,058 MB to 149 MB during the first scan, with the scan as fast as before. Windows and macOS: nothing to do.
  The same goes for every other file the server is done with: an imported file once copied, an uploaded, imported or synced
  book once placed in the library (also when the move to another volume copied it), a converted CBZ moved into the write folder,
  a whole-file download (`GET books/{id}/file` without `Range`, after the response) and a file sent to another server's sync.
  A reader's book is dropped when its archive is closed (pushed out of the `OpenArchives` LRU or idle for `ArchiveIdleSeconds`).
  The server's thumbnails, rendered pages and converted CBZs stay cached while it works and are dropped by the idle trim and "Free
  memory now" (`IdleTrimmer.ForgetDataFiles`). On a NAS whose container has no memory limit, the kernel never needs that memory
  back, so without this the container's figure only grows. The database and its WAL are kept unless `KeepDatabaseCached` is off: read back from a slow disk
  (about 2 MB/s at random on a real NAS), the first admin page after a trim waited 70 to 90 s for its counts.
- **Watching it**: the admin's Server page (`GET /api/stripwolf/v1/admin/server`) shows the working set, the working set right after the
  last trim (the idle floor), the .NET heap, SQLite's memory and the sizes under `DataPath`; "Free memory now" runs the trim at once.
  It also shows the container's figure as Docker and Synology count it, read from the control group (`ContainerMemoryReader`:
  cgroup v1 `memory.usage_in_bytes` + `memory.stat`, v2 `memory.current` + `memory.stat`), split into the process's own memory
  (`rss`/`anon`), the file cache (`cache`/`file`, active and inactive) and the rest (kernel), with the group's limit.
  That request is not counted as activity, so looking does not keep the server from trimming.
- **Startup**: no configuration file watcher (settings are read once), no EventSource/EventPipe (`EventSourceSupport=false`:
  `dotnet-counters` and `dotnet-trace` cannot attach; OpenTelemetry does not need it), PDFium is loaded but initialized on first use.

## APIs

- **Komga API** (`StripWolf.Server.KomgaApi`): `/api/v1/...`, `/api/v2/...`, `/sse/v1/events` and `/api/logout`, strictly Komga's field names, paging object, sort syntax (`sort=metadata.titleSort,asc`) and search conditions (`POST /api/v1/series/list`, `POST /api/v1/books/list`). `docs/komga-compatibility.md` lists every endpoint and its state.
- **StripWolf API** (`StripWolf.Server.StripWolfApi`), everything under `/api/stripwolf/v1/`: every endpoint of the Komga API again (the former `/api/v1/X` and `/api/v2/X` are both `/api/stripwolf/v1/X`; `logout` and `events` replace `/api/logout` and `/sse/v1/events`) with the StripWolf fields, plus the extensions, designed for few round trips and small payloads:
  - `GET capabilities`: server version, feature flags and limits, so the client can detect this server.
  - `GET sync`: without a cursor a paged full pass over everything the user can see; with `since={cursor}` every series, book, read-progress change and deletion since the cursor, with the next cursor (replaces one `GET /books/{id}` per book). A too old cursor or an access change answers `resync`.
  - `GET series/{id}/book-rows`: the books of a series as compact rows (number, title, pages, the caller's progress, cover ETag); the browser's series page uses it.
  - `POST books/list/rows`, `POST series/list/rows`, `GET series/new/rows` and the `/rows` of the other lists: the same items as the list, with only what a card shows and the total only when asked for; the browser's lists use them (`ListRows.cs`).
  - `GET books/{id}/overview`, `GET admin/books/{id}/overview`: what the book page shows in one answer, and what it shows only to admins.
  - `POST thumbnails`: several covers by id in one streamed binary response (skipping the ones whose ETag the client already has).
  - `PUT read-progress`: a batch of progress updates, each resolved with last-writer-wins on its timestamp.
  - `uploads` (resumable, chunked), `libraries/{id}/books` (one multipart request), `books/{id}/file-state`, `DELETE books/{id}`: upload, replace and delete book files of writable libraries (`UPLOAD` role; replacing also needs `BOOK_REPLACE`).
  - `books/{id}/file?rendition=original|cbz`, `books/{id}/renditions`, `GET`/`POST books/{id}/conversion`: PDFs, comic EPUBs and solid RAR/7z archives as CBZ, converted by the server.
  - `ignored`, `ignored/summary`, `ignored/{id}/include`, `books/{id}/ignore` (admins): the ignored files list and per-file overrides.
  - `conversions`, `conversions/{bookId}` (admins): the conversion queue, failures, "convert now" and "retry".
  - `server`, `server/trim` (admins): what the process uses (memory, processor, database and data folder sizes) and "Free memory now"; not counted as activity.
  - `server/database`, `server/database/cleanup` (admins): the database file, the free room in it and its last cleanup, and "Clean up now".
  - `server/setup` (admins): how far the browser's setup wizard is (`FirstSetup`).
  - `server/recent-lists`, `/clear`, `/restore` (admins): clears the recently added and updated lists for everyone (`RecentLists`).
  - `tasks/progress` (admins): the progress of library scans and analyses (also pushed as the event `StripWolfScanProgress`), with the conversions and ignored books per scan and, on request, per library.
  - `helpers`, `helpers/code`, `helpers/{id}` (admins), `helper/...` (the helpers), `helper-mode` (the first page's choice): other computers that search for barcodes and ISBNs.
  - `pairing`, `pairing/{id}`, `pairing/redeem`, `pairing/sign-in`: connecting the StripWolf app, or signing in a browser on another device, with a QR code or short code.
  - Wire formats and examples: `docs/stripwolf-api.md`.
- **Server-sent events**: `GET /api/stripwolf/v1/events` and Komga's `GET /sse/v1/events`, see "Live updates".
- **OPDS**: later.

### Searching long lists

`BookRepository.Search` answers a page with up to three queries: the total, the ids of the page, the rows of those ids. The first two join
only the tables that the condition and the sort mention (`BookSql.FromFor`): with every table of the row query they looked up five other
tables for each book, and SQLite began at the series and sorted all books instead of reading the page from the index on the date. The total
is left out for a caller that does not want it (`PageRequest.WithTotal`); the id query then asks for one id more to know whether another
page follows. In a test library of 50,000 books, 60 books by date: 0.1 ms instead of 47 ms for the ids, 11 ms instead of 49 ms for
the total.

### Compression of answers

JSON answers of both APIs are compressed with Brotli or gzip (`Composition.cs`), whichever the client takes; images and book files are
compressed already. The serializer sends an answer in pieces of a few KB and each piece is flushed, and Brotli's fastest level finds
repetitions only within a piece. The level is therefore `Optimal`, not `Fastest`. Measured with a list of 500 real books (769 KB of
JSON): Brotli 85 KB instead of 238 KB, gzip 92 KB instead of 132 KB, for about the same processor time per request (28 ms against 34 ms, and 18 ms against
16 ms, on a development machine). `BookOverviewTests` guard it.

### Caching of covers and pages

Komga's covers and pages are revalidated on every use (`Cache-Control: private, max-age=0, must-revalidate`, strong ETag, 304), so a
browser asks again for every cover each time a page with covers is shown. The browser client versions its URLs instead, and the
server lets a versioned URL be kept (`private, max-age=31536000, immutable`) only when the version is the current one:

- Covers: `BookDto.thumbnailId` and `SeriesDto.thumbnailId` (StripWolf API only; the series' value is the cover the caller sees,
  `Persistence/Sql/ThumbnailSql.cs`, the same expression as `GET .../thumbnail`) become `?v=` of the cover URL (`LiveUpdates.Cover`). A new cover
  has a new thumbnail id, so a new URL. After a live update of a book or series the client uses a counter as `?v=` for the rest of
  the session (the DTO it holds may be older than the change); the server does not know that version and revalidates. A book or
  series without a thumbnail id gets no image request at all (`Components/CoverImg.razor`): nothing to 404 on every visit.
- Pages and page thumbnails: `?v={lastModified}-{sizeBytes}` of the book (Unix seconds and bytes in hex, `PageImages.Version`,
  `PageService.PageVersion`). A scan that sees a changed or moved file and every analysis set the book's `lastModified`, so changed
  pages get a new URL. Rendered PDF pages keep their URL when `PdfRenderLongEdge` or `PdfJpegQuality` change: a browser keeps the old
  rendering until the book changes.
- Both APIs honour `v` (Komga clients never send it, so the Komga API behaves as Komga for them). Requests without `v` or with an
  older one are answered as before. Read list and collection
  posters (mosaics) and error answers are not versioned.

Measured with the end-to-end run (`cover-caching` step: library, home, library, home, library; then a reader page, its book page,
the reader again): before, 19 cover requests and the page with its strip of page thumbnails reached the server again (200 or 304);
now none.

## Errors without exceptions

Requests that a browser makes routinely while browsing a healthy library answer their 404 without throwing: the cover of a book or
series without one, the next or previous book at the end of a series or read list, the pages, a page or a page thumbnail of a book
not analyzed yet, a book or series by id (`Web/Infrastructure/ApiErrors.cs`, `ApiErrorResult`: the same status and Komga error body as
a `ServiceException` through `ApiErrorMiddleware`). An exception costs a stack trace and, under a debugger, a first-chance notice each time
it passes an `await`; the end-to-end run threw 283 of them (`'Not Found'`) before. `ServiceException` (thrown by the use cases and
endpoints, its `ServiceError` is the HTTP status) stays for rare cases (bad input, missing permissions, unknown ids of other
endpoints). The event stream's keep-alive and end are races, not cancelled reads, so an open stream throws nothing either
(`SseEndpoints.cs` of both APIs). `RoutineNotFoundTests` counts the
first-chance exceptions of a browse session (none).

## Client (browser)

Blazor WebAssembly, served as static files by the server, talking only to the StripWolf API (`/api/stripwolf/v1`) with the session cookie. Pages: first-run setup (claim), sign in, home (keep reading, up next, recently added and updated; each user chooses the rows), libraries, series, book, reader (single/double page, continuous scroll, left-to-right and right-to-left, fit modes, keyboard/touch/click zones, preloading, progress sync), search, collections, read lists, metadata editing, uploads (queue with pause, resume and retry, replace and delete files), administration (libraries with their tasks: scan, deep scan, analyze, refresh metadata, empty trash, and the progress of a running scan; users; server info;
ignored files; conversions), account (password, API keys, pairing). Pages follow the server's events (`Services/LiveUpdates.cs`, `wwwroot/js/events.js`, see
"Live updates"). User guide with screenshots: `docs/user-guide.md`.

**Setup wizards.** Two pages, both a frame (`Components/Setup/SetupFrame.razor`) around one step at a time, with the order of the steps
in `Logic/SetupSteps.cs` and what they share in `Components/Setup/SetupWizard.cs`: `Pages/Admin/Setup.razor` for the server
(`/admin/setup`) and `Pages/Admin/SetupLibrary.razor` for one library (`/admin/setup/library`). On a new server the first leads to the
second (`first=true`, whose last step then also has the users and the app); "New library" on the Libraries page opens the second alone,
and it links to the library editor with every option (`/admin/libraries?create=true`). Each step saves with the ordinary endpoints when
the admin goes on, so nothing is lost by leaving in between; the library is created at its first step, and the later steps change it
while its first scan runs. The step and the library are in the address. `FirstSetup` (Application) only keeps a mark in the table `meta`
(`setting:first_setup`): not set on a server without libraries means the home page opens the wizard for an admin, a step name means it
offers to go on, `DONE` ends it. The steps show server settings with the same `SettingField` and `SettingEdits` as the Settings page.
To add a step: `SetupSteps`, a component derived from `SetupStep`, its case in the page, and its title and intro in `Text.cs`.

**UI texts and languages.** Every text the UI shows is a property or method of `Services/Text.cs` (and the library card's
`Logic/LibraryCardView.cs`), which looks it up in `Resources/Strings.resx` (English) or its translations `Strings.de.resx` and
`Strings.nl.resx` (`Services/Localized.cs`, a plain `ResourceManager`: trim safe, the translations are satellite assemblies that
Blazor loads for the chosen culture). Texts with values use `string.Format` placeholders (`{0}`), so a translation can put them
in its own word order; numbers are formatted in the UI culture. `wwwroot/js/language.js` picks the language before Blazor
starts (the choice stored on this device by Account › Language, `sw.language` in localStorage, else the browser's languages, else
English) and starts Blazor with it as `applicationCulture`, which loads that language's satellite assembly; choosing a language
reloads the app. The client keeps invariant globalization (no ICU data to download; `PredefinedCulturesOnly` is off so the
cultures exist by name), so `Program.cs` sets the culture itself from the `LANG` variable Blazor derives from
`applicationCulture` (`LanguageChoice.UseLanguage`, which also gives German and Dutch their number format) before the host runs
and loads the satellite assembly. `LocalizationTests` keep the three files in step: the same keys, the same placeholders, and every key the code asks for
present. A new text gets a key in all three files.

The client runs in the browser's WebAssembly interpreter, where parsing JSON costs about 1.7 ms per Komga `BookDto` (with its
ComicInfo, authors and links) and rendering a card well under a millisecond: lists the client loads whole must be compact. The series
page therefore shows its header as soon as the series is loaded, takes its books from `GET /api/stripwolf/v1/series/{id}/book-rows`
(compact rows) and renders 60 cards first, 120 more each time the end of the list comes into view (`Logic/SeriesBooks.cs`).
The book page takes everything it shows from `GET books/{id}/overview`; an admin's page adds `GET admin/books/{id}/overview`, asked at the
same time, once it arrives, because that one reads the book's file.
