using System.Diagnostics;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using StripWolf.Helpers;
using StripWolf.Server.Configuration;
using StripWolf.Server.Domain;
using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Application.Identification;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Imaging;
using StripWolf.Server.Application.PageHashes;
using StripWolf.Server.Application.Pdf;
using StripWolf.Server.Files.Pdf;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Catalogues;
using StripWolf.Catalogues;
using StripWolf.Formats.Catalogues;
using StripWolf.Server.Files;
using StripWolf.Server.Ocr;
using StripWolf.Server.Releases;
using StripWolf.Server.Remotes;
using StripWolf.Server.Application.Backups;
using StripWolf.Server.Recovery;

namespace StripWolf.Server;

/// <summary>The composition root: services, the HTTP pipeline and startup tasks</summary>
public static class Composition
{
    /// <summary>
    /// The image slots of background work: <c>ImageWorkers</c>, or as many as books are searched for barcodes at the same time
    /// when that is more (asked whenever a slot is taken or given back, so a changed identification speed counts at once)
    /// </summary>
    private static Func<int> BackgroundImageSlots(StripWolfOptions options, IdentificationWorkers workers)
    {
        var imageWorkers = Math.Clamp(options.ImageWorkers, 1, 16);
        return () => Math.Max(imageWorkers, workers.Books);
    }

    /// <summary>
    /// Reading the pages of a book's file and searching them for its codes: what a server and a helper (docs/helpers.md) both do. Needs
    /// the options and the clock; a server also has a <see cref="BackgroundPause"/>.
    /// </summary>
    internal static IServiceCollection AddBookSearches(this IServiceCollection services, StripWolfOptions options)
    {
        services.AddSingleton<ServerPaths>();
        services.AddSingleton(_ => new CpuLimiter(options));
        // room for the most scan workers a library may set (threads start only when work waits and end after a minute without)
        // (they rest between pieces of work while the temperature guard slows the background work down, and to stay within the processor limit)
        services.AddSingleton(provider => new BackgroundThreads(ScanSettings.MaxWorkers + Math.Clamp(options.ImageWorkers, 1, 16) + 1,
            provider.GetService<BackgroundPause>(), provider.GetRequiredService<CpuLimiter>()));
        // how many books the barcode search and the OCR search at the same time (StripWolf:IdentificationSpeed, read live)
        services.AddSingleton<IdentificationWorkers>();
        services.AddSingleton<IImageProcessor>(provider => new ImageService(new ImageServiceOptions
        {
            MaxImagePixels = Math.Max(1, options.MaxImagePixels),
            MaxConcurrency = Math.Clamp(options.ImageWorkers, 1, 16),
            // every book searched for a barcode at the same time decodes a page: the searches get as many slots as they have workers
            BackgroundConcurrency = BackgroundImageSlots(options, provider.GetRequiredService<IdentificationWorkers>()),
            BackgroundScheduler = provider.GetRequiredService<BackgroundThreads>(),
        }));
        // PDFium runs on one thread of its own (it is not thread-safe); every PDF request is queued there with a priority
        services.AddSingleton<IPdfRenderer>(provider => new PdfService(new PdfOptions
        {
            MaxPages = Math.Clamp(options.PdfMaxPages, 1, 100_000),
            RenderLongEdge = Math.Clamp(options.PdfRenderLongEdge, 200, 8000),
            MaxImagePixels = Math.Max(1, options.MaxImagePixels),
            // scans decoded in parts (baseline JPEG, JPEG 2000, CCITT, JBIG2) cost far less memory per pixel
            MaxScanImagePixels = Math.Max(1, options.MaxImagePixels) * 8,
            RenderTimeout = TimeSpan.FromSeconds(Math.Clamp(options.PdfRenderTimeoutSeconds, 1, 600)),
            BulkRenderTimeout = TimeSpan.FromSeconds(Math.Clamp(options.PdfConversionRenderTimeoutSeconds, 1, 3600)),
            // "Try anyway" of an admin for one book: four times the images decoded in full, twice the scans, four times the time
            RaisedImagePixels = Math.Max(1, options.MaxImagePixels) * 4,
            RaisedScanImagePixels = Math.Max(1, options.MaxImagePixels) * 16,
            RaisedRenderTimeout = TimeSpan.FromSeconds(Math.Clamp(options.PdfConversionRenderTimeoutSeconds, 1, 3600) * 4),
        }, provider.GetRequiredService<IImageProcessor>(), provider.GetService<BackgroundPause>(), provider.GetRequiredService<CpuLimiter>()));
        services.AddSingleton<IComicFiles, ComicFiles>();
        services.AddSingleton<IBarcodeReader, BarcodeReader>();
        services.AddSingleton<ITextRecognition, OcrEngine>();
        services.AddSingleton<ArchiveCache>();
        services.AddSingleton<CacheFolders>();
        services.AddSingleton<PdfPages>();
        services.AddSingleton<PageFiles>();
        services.AddSingleton<SearchPageFiles>();
        services.AddSingleton<ISearchTools, SearchTools>();
        services.AddSingleton<BarcodeSearch>();
        services.AddSingleton<TextSearch>();
        return services;
    }

    public static WebApplicationBuilder AddStripWolf(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(StripWolfOptions.Section).Get<StripWolfOptions>() ?? new StripWolfOptions();
        // A relative data folder is relative to the content root: the binary's folder when published (data/ next to the
        // executable, whatever the working directory), the working directory under dotnet run
        options.DataPath = Path.GetFullPath(options.DataPath, builder.Environment.ContentRootPath);
        var services = builder.Services;
        if (builder.Environment.IsDevelopment())
        {
            // The slim builder does not serve the client's files from their projects (dotnet run, integration tests)
            builder.WebHost.UseStaticWebAssets();
        }
        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System);

        // Storage: opened once at startup (InitializeStripWolfAsync), disposed by the container on shutdown
        services.AddSingleton(provider =>
        {
            var paths = provider.GetRequiredService<ServerPaths>();
            return Database.OpenAsync(new DatabaseOptions { DataPath = paths.DataPath, Clock = provider.GetRequiredService<TimeProvider>() })
                .GetAwaiter().GetResult();
        });
        services.AddSingleton<IDatabaseMaintenance>(provider => provider.GetRequiredService<Database>());
        services.AddSingleton<IDatabaseBackups>(provider => provider.GetRequiredService<Database>());
        services.AddSingleton<ILibraryRepository, LibraryRepository>();
        services.AddSingleton<IScanRepository, ScanRepository>();
        services.AddSingleton<ISeriesRepository, SeriesRepository>();
        services.AddSingleton<IBookRepository, BookRepository>();
        services.AddSingleton<IReadProgressRepository, ReadProgressRepository>();
        services.AddSingleton<IMetadataRepository, MetadataRepository>();
        services.AddSingleton<IReferentialRepository, ReferentialRepository>();
        services.AddSingleton<IUserRepository, UserRepository>();
        services.AddSingleton<ICollectionRepository, CollectionRepository>();
        services.AddSingleton<IShelfRepository, ShelfRepository>();
        services.AddSingleton<IReadListRepository, ReadListRepository>();
        services.AddSingleton<IThumbnailRepository, ThumbnailRepository>();
        services.AddSingleton<ISyncRepository, SyncRepository>();
        services.AddSingleton<IUploadRepository, UploadRepository>();
        services.AddSingleton<IConversionRepository, ConversionRepository>();
        services.AddSingleton<IConversionHistoryRepository, ConversionHistoryRepository>();
        services.AddSingleton<IScanHistoryRepository, ScanHistoryRepository>();
        services.AddSingleton<IAccessAttemptRepository, AccessAttemptRepository>();
        services.AddSingleton<IPendingTaskRepository, PendingTaskRepository>();
        services.AddSingleton<IServerSettingRepository, ServerSettingRepository>();
        services.AddSingleton<IIgnoredFileRepository, IgnoredFileRepository>();
        services.AddSingleton<IBarcodeRepository, BarcodeRepository>();
        services.AddSingleton<IOcrRepository, OcrRepository>();
        services.AddSingleton<IKnownIdentificationRepository, KnownIdentificationRepository>();
        services.AddSingleton<IIsbnLookupRepository, IsbnLookupRepository>();
        services.AddSingleton<ITitleMatchRepository, TitleMatchRepository>();
        services.AddSingleton<IDuplicateRepository, DuplicateRepository>();
        services.AddSingleton<IPageHashRepository, PageHashRepository>();
        services.AddSingleton<IPanelRepository, PanelRepository>();
        services.AddSingleton<IPairingRepository, PairingRepository>();
        services.AddSingleton<IAccountSetupRepository, AccountSetupRepository>();
        services.AddSingleton<IRecentSeenRepository, RecentSeenRepository>();
        services.AddSingleton<IPageBookmarkRepository, PageBookmarkRepository>();
        services.AddSingleton<IReadingMarkRepository, ReadingMarkRepository>();
        services.AddSingleton<IReadingHistoryRepository, ReadingHistoryRepository>();
        services.AddSingleton<IDamagedPageRepository, DamagedPageRepository>();
        services.AddSingleton<IChangeFeedRepository, ChangeFeedRepository>();
        services.AddSingleton<IRemoteSyncRepository, RemoteSyncRepository>();
        services.AddSingleton<IRemoteImportRepository, RemoteImportRepository>();
        services.AddSingleton<ISyncSourceRepository, SyncSourceRepository>();
        services.AddSingleton<IImportRepository, ImportRepository>();
        services.AddSingleton<ILooseBookRepository, LooseBookRepository>();
        services.AddSingleton<ICatalogueMatchRepository, CatalogueMatchRepository>();
        services.AddSingleton<IMissingBooksRepository, MissingBooksRepository>();
        services.AddSingleton<IFileWriteRepository, FileWriteRepository>();
        services.AddSingleton<IWriteFolderRepository, WriteFolderRepository>();
        services.AddSingleton<IFolderArrangementRepository, FolderArrangementRepository>();
        services.AddSingleton<IBookHashRepository, BookHashRepository>();
        services.AddSingleton<IHelperRepository, HelperRepository>();

        // Core
        // What the server is doing (requests, background work) and the low-priority threads background work computes on
        services.AddSingleton<ServerActivity>();
        services.AddSingleton<BackgroundPause>();
        // the admins' values from the browser on top of the container's (loaded first in InitializeStripWolfAsync)
        services.AddSingleton<ServerSettings>();
        // the processor temperature (/sys, and a Synology's scemd.xml when mounted) and the guard that slows down or pauses on it
        services.AddSingleton<ITemperatureSensors>(_ => new SysfsTemperatureSensors(options));
        services.AddSingleton<TemperatureGuard>();
        services.AddSingleton<BookSearchRunner>();
        services.AddSingleton<BookReadAhead>();
        services.AddBookSearches(options);
        // The adapters behind the other ports of the use cases
        services.AddSingleton<CatalogueTransport>();
        services.AddSingleton<IBookCatalogues>(provider => ServerCatalogues.Create(provider.GetRequiredService<CatalogueTransport>(), options,
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<CatalogueClient>>()));
        services.AddSingleton<RemoteTransport>();
        services.AddSingleton<IRemoteServers, RemoteServerClient>();

        // Security
        services.AddSingleton<ServerSecret>();
        var offersHomeTls = HomeTls.IsOffered(builder.Configuration);
        services.AddSingleton(provider => new HomeCertificate(provider.GetRequiredService<ServerSecret>(), offersHomeTls, provider.GetRequiredService<ILogger<HomeCertificate>>()));
        services.AddSingleton<PasswordHasher>();
        services.AddSingleton<ApiKeyService>();
        services.AddSingleton<BasicAuthCache>();
        services.AddSingleton<LoginThrottle>();
        services.AddSingleton<AdminPasswordReset>();
        services.AddSingleton<AccountSetup>();
        // requests without a signed-in user, one row per address and day (docs/access-log.md), written once a minute
        services.AddSingleton<AccessLog>();
        // first: the saved pause is known before any background work starts
        services.AddHostedService<BackgroundPauseLoader>();
        // the first temperature reading, before any background work starts
        services.AddHostedService(provider => provider.GetRequiredService<TemperatureGuard>());
        // then: the libraries' background priorities are known before any background work is taken
        services.AddHostedService<LibraryPrioritiesLoader>();
        services.AddHostedService<AccessLogWriter>();
        services.AddSingleton<PairingCodes>();
        services.AddSingleton<ShortCodeGuard>();
        services.AddSingleton<SessionTokens>();
        services.AddSingleton<UserAdministration>();
        services.AddAuthentication(StripWolfAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, StripWolfAuthenticationHandler>(StripWolfAuthenticationHandler.SchemeName, null)
            .AddScheme<AuthenticationSchemeOptions, HelperAuthenticationHandler>(HelperAuthenticationHandler.SchemeName, null);
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(StripWolfAuthenticationHandler.SchemeName).RequireAuthenticatedUser().Build())
            .AddPolicy(Policies.Admin, policy => policy.RequireAuthenticatedUser().RequireRole(Domain.UserRoles.Admin))
            .AddPolicy(Policies.FileDownload, policy => policy.RequireAuthenticatedUser().RequireRole(Domain.UserRoles.FileDownload))
            .AddPolicy(Policies.PageStreaming, policy => policy.RequireAuthenticatedUser().RequireRole(Domain.UserRoles.PageStreaming))
            .AddPolicy(Policies.Upload, policy => policy.RequireAuthenticatedUser().RequireRole(Domain.UserRoles.Upload, Domain.UserRoles.Admin))
            .AddPolicy(Policies.ServerSync, policy => policy.RequireAuthenticatedUser().RequireRole(Domain.UserRoles.ServerSync, Domain.UserRoles.Admin))
            .AddPolicy(Policies.PanelEdit, policy => policy.RequireAuthenticatedUser().RequireRole(Domain.UserRoles.PanelEdit, Domain.UserRoles.Admin))
            .AddPolicy(Policies.Helper, policy => policy.AddAuthenticationSchemes(HelperAuthenticationHandler.SchemeName).RequireAuthenticatedUser());

        // Libraries, scanning, reading
        services.AddSingleton<LibraryRoots>();
        services.AddSingleton<FolderBrowser>();
        services.AddSingleton<ThumbnailFiles>();
        services.AddSingleton<LibraryPriorities>();
        services.AddSingleton<TaskQueue>();
        services.AddSingleton<FileRechecks>();
        services.AddSingleton<ScanProgressTracker>();
        services.AddSingleton<BookProcessor>();
        services.AddSingleton<LocalArtwork>();
        services.AddSingleton<UnfinishedWork>();
        services.AddSingleton<OriginalReplacement>();
        // a scan and its parts (LibraryScanner names them), and the tasks that need no scan
        services.AddSingleton<ScanWalks>();
        services.AddSingleton<ScanRuns>();
        services.AddSingleton<SeriesScanner>();
        services.AddSingleton<LibraryComparer>();
        services.AddSingleton<CopyPlacer>();
        services.AddSingleton<LibraryArtwork>();
        services.AddSingleton<MetadataRefresher>();
        services.AddSingleton<AnalysisRunner>();
        services.AddSingleton<LibraryAnalyzer>();
        services.AddSingleton<LibraryHasher>();
        services.AddSingleton<LibraryScanner>();
        services.AddSingleton<OriginalsService>();
        services.AddSingleton<WriteFolderMoves>();
        services.AddSingleton<SmallerCopyTrials>();
        services.AddSingleton<SmallerCopyService>();
        // file watchers of the libraries with watchForChanges (started and checked by the Scheduler)
        services.AddSingleton<LibraryWatcher>();
        // conversions to CBZ (ConversionService names the parts)
        services.AddSingleton<ConversionQueue>();
        services.AddSingleton<ConversionTargets>();
        services.AddSingleton<ConversionSpace>();
        services.AddSingleton<CbzWriter>();
        services.AddSingleton<StoredCbzs>();
        services.AddSingleton<LibraryConversions>();
        services.AddSingleton<ConversionOverviews>();
        services.AddSingleton<ConversionService>();
        services.AddSingleton<ConversionRunner>();
        services.AddSingleton<ConversionWorker>();
        services.AddHostedService(provider => provider.GetRequiredService<ConversionWorker>());
        services.AddSingleton<PageReader>();
        services.AddSingleton<PageService>();
        services.AddSingleton<CbzDownloads>();
        services.AddSingleton<StripWolf.Server.Application.FileDetails.WriteTargets>();
        services.AddSingleton<StripWolf.Server.Application.FileDetails.BookFileWriter>();
        services.AddSingleton<StripWolf.Server.Application.FileDetails.FileDetailsService>();
        services.AddSingleton<KnownIdentificationService>();
        services.AddSingleton<BarcodeService>();
        services.AddSingleton<ScanTestService>();
        services.AddSingleton<IdentificationTestService>();
        services.AddSingleton<PageHashService>();
        services.AddSingleton<StripWolf.Server.Application.Panels.PanelService>();
        services.AddSingleton<StripWolf.Server.Application.Covers.CoverService>();
        services.AddSingleton<OcrService>();
        // other computers that share these searches (docs/helpers.md)
        services.AddSingleton<SharedSearches>();
        services.AddSingleton<HelperPresence>();
        services.AddSingleton<HelperPairing>();
        services.AddSingleton<HelperDesk>();
        services.AddHostedService<HelperDeskService>();
        services.AddSingleton<IsbnLookupService>();
        // tasks planned for a later moment (a lookup when the first catalogue block ends)
        services.AddSingleton<PlannedTasks>();
        services.AddHostedService(provider => provider.GetRequiredService<PlannedTasks>());
        services.AddSingleton<CatalogueSearchService>();
        services.AddSingleton<TitleMatchPace>();
        services.AddSingleton<TitleMatchService>();
        services.AddSingleton<SeriesMatchService>();
        services.AddSingleton<VolumeSearchService>();
        services.AddHostedService<TaskWorker>();
        // Server-sent events: one hub, idle (no reads, no payloads) while no stream is open
        services.AddSingleton<EventHub>();
        services.AddSingleton<StripWolf.Server.Application.Libraries.ILibraryEvents>(provider => provider.GetRequiredService<EventHub>());
        StripWolf.Server.StripWolfApi.Api.AddStripWolfApi(services);

        // Uploads into writable libraries
        services.AddSingleton<DiskSpace>();
        services.AddSingleton<StripWolf.Server.Application.Infrastructure.DatabaseCleanup>();
        services.AddSingleton<RecentLists>();
        services.AddSingleton<FirstSetup>();
        services.AddSingleton<BookIdentifier>();
        services.AddSingleton<BookPreparer>();
        services.AddSingleton<UploadService>();
        services.AddHostedService<UploadSweeper>();
        // Syncs from other servers (docs/remote-sync.md): one run at a time, schedules checked every minute
        services.AddSingleton<SyncBandwidth>();
        services.AddSingleton<RemoteKeySealer>();
        services.AddSingleton<RemoteServerService>();
        services.AddSingleton<RemoteDownloader>();
        services.AddSingleton<RemoteSyncService>();
        services.AddHostedService(provider => provider.GetRequiredService<RemoteSyncService>());
        // Import folders (docs/imports.md): walked every 15 seconds, one file at a time (ImportService names the parts)
        services.AddSingleton<BookMoveService>();
        services.AddSingleton<LooseBookService>();
        services.AddSingleton<ImportTurns>();
        services.AddSingleton<ImportFolders>();
        services.AddSingleton<ImportWorkFiles>();
        services.AddSingleton<ImportCleaner>();
        services.AddSingleton<ImportPlacer>();
        services.AddSingleton<ImportDuplicates>();
        services.AddSingleton<ImportChecker>();
        services.AddSingleton<ImportUndo>();
        services.AddSingleton<ImportService>();
        services.AddSingleton<ImportWorker>();
        services.AddSingleton<StripWolf.Server.Application.Duplicates.SameNameSeriesService>();
        services.AddHostedService(provider => provider.GetRequiredService<ImportWorker>());
        // Books picked on remote servers (docs/imports.md): downloaded one at a time into import folders
        services.AddSingleton<RemoteImportService>();
        services.AddHostedService(provider => provider.GetRequiredService<RemoteImportService>());
        // Missing numbers of the series and which remote servers have them (docs/missing-books.md)
        services.AddSingleton<StripWolf.Server.Application.MissingBooks.MissingBooksService>();
        // What waits for an admin on the browser's Libraries page
        services.AddSingleton<StripWolf.Server.Application.Libraries.LibraryAttentionService>();
        services.AddSingleton<StripWolf.Server.Application.Libraries.LibraryAdministration>();
        services.AddSingleton<StripWolf.Server.Application.Libraries.FolderStructure>();
        services.AddSingleton<StripWolf.Server.Application.Libraries.FolderArrangement>();
        services.AddHostedService<Scheduler>();
        services.AddSingleton<IdleTrimmer>();
        services.AddHostedService(provider => provider.GetRequiredService<IdleTrimmer>());
        services.AddSingleton<ProcessorLoad>();
        services.AddHostedService(provider => provider.GetRequiredService<ProcessorLoad>());
        services.AddSingleton<ServerStatus>();
        // Backups of the database (docs/backup.md); the restart a restore needs is done by Program's loop
        services.AddSingleton<ServerRestart>();
        services.AddSingleton<StripWolf.Server.Application.Helpers.HelperChoice>();
        services.AddSingleton<BackupService>();
        services.AddHostedService<BackupScheduler>();
        // The update check and the self-update of the standalone downloads (docs/install.md, "Updating"); the Scheduler starts the checks
        services.AddSingleton<ReleaseTransport>();
        services.AddSingleton<StripWolf.Server.Application.Updates.IReleaseFeed, GitHubReleaseFeed>();
        services.AddSingleton(_ => StripWolf.Server.Updates.InstallationFacts.Current());
        services.AddSingleton<StripWolf.Server.Application.Updates.IServerInstallation, StripWolf.Server.Updates.StandaloneInstallation>();
        services.AddSingleton<StripWolf.Server.Application.Updates.UpdateService>();
        // logs what holds the server up when it stops answering (docs/architecture.md, "Stall watchdog")
        services.AddSingleton<RequestTracker>();
        services.AddSingleton<CountsCache>();
        services.AddHostedService<StripWolf.Server.Infrastructure.StallWatchdog>();
        services.AddSingleton<StartupProgress>();
        services.AddSingleton<DatabaseStartup>(provider => new DatabaseStartup(options, provider.GetRequiredService<ServerPaths>(),
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILoggerFactory>().CreateLogger("StripWolf.Server.Recovery"),
            provider.GetRequiredService<StartupProgress>()));
        services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(20));

        // HTTP
        services.ConfigureHttpJsonOptions(json => ConfigureJson(json.SerializerOptions));
        services.AddResponseCompression(compression =>
        {
            // JSON only: images and book files are already compressed and must keep their byte ranges
            compression.EnableForHttps = true;
            compression.MimeTypes = ["application/json"];
            compression.Providers.Add<BrotliCompressionProvider>();
            compression.Providers.Add<GzipCompressionProvider>();
        });
        // not Fastest: the JSON arrives in pieces of a few KB, and Brotli's fastest level compresses each on its own (500 books: 238 KB
        // instead of 85 KB for the same processor time; docs/architecture.md, "Compression of answers")
        services.Configure<BrotliCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Optimal);
        services.Configure<GzipCompressionProviderOptions>(o => o.Level = System.IO.Compression.CompressionLevel.Optimal);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = Math.Max(1024, options.MaxRequestBodyBytes);
            kestrel.Limits.MaxRequestHeadersTotalSize = 32 * 1024;
            kestrel.ConfigureEndpointDefaults(address => address.AnswerTlsToo());
        });
        if (options.ForwardedHeaders.Enabled)
        {
            services.Configure<ForwardedHeadersOptions>(forwarded =>
            {
                forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                foreach (var proxy in options.ForwardedHeaders.KnownProxies)
                {
                    forwarded.KnownProxies.Add(IPAddress.Parse(proxy));
                }
                foreach (var network in options.ForwardedHeaders.KnownNetworks)
                {
                    forwarded.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
                }
            });
        }
        return builder;
    }

    /// <summary>
    /// The JSON settings of every API response and request body (both APIs use Komga's conventions: camelCase, nulls written,
    /// strict numbers, Komga's date formats), with non-ASCII written as raw UTF-8 like Komga; each API adds its own contracts.
    /// </summary>
    public static void ConfigureJson(JsonSerializerOptions json)
    {
        json.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        json.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        json.PropertyNameCaseInsensitive = true;
        json.NumberHandling = JsonNumberHandling.Strict;
        json.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        StripWolf.Server.StripWolfApi.Api.AddStripWolfApiJson(json);
        StripWolf.Server.KomgaApi.Api.AddKomgaApiJson(json);
        json.TypeInfoResolverChain.Insert(0, WebJsonContext.Default);
    }

    /// <summary>
    /// Checks (and if needed restores) the database file, opens it, creates the configured admin and checks the data folder before the
    /// server listens. False when the server should not start: it was stopped while the recovery page waited (docs/backup.md).
    /// </summary>
    public static async Task<bool> InitializeStripWolfAsync(this WebApplication app, string[] args, StartingHost? startingPage = null)
    {
        var services = app.Services;
        var startup = services.GetRequiredService<DatabaseStartup>();
        var options = services.GetRequiredService<StripWolfOptions>();
        var paths = services.GetRequiredService<ServerPaths>();
        var progress = services.GetRequiredService<StartupProgress>();
        // the first line of every start, before anything that can take a while (the database check, a restore, the backup before an upgrade)
        app.Logger.LogInformation("StripWolf Server {Version} is starting, data folder {DataPath}", ServerVersion.Current, paths.DataPath);
        var ready = await startup.PrepareAsync(async (state, problem, _) =>
        {
            // the recovery page listens on the same addresses
            if (startingPage is not null)
            {
                await startingPage.StopAsync();
            }
            return await Recovery.RecoveryHost.RunAsync(args, startup, state, problem, options, paths, app.Logger);
        }, app.Lifetime.ApplicationStopping);
        if (!ready)
        {
            return false;
        }
        progress.Begin(StartupStep.Opening);
        var opening = Stopwatch.GetTimestamp();
        var database = services.GetRequiredService<Database>();
        app.Logger.LogInformation("Database opened, schema version {Schema} ({Seconds:0.0} s)", database.SchemaVersion,
            Stopwatch.GetElapsedTime(opening).TotalSeconds);
        progress.Begin(StartupStep.Preparing);
        if (startup.Check is { } check)
        {
            services.GetRequiredService<BackupService>().NoteStartupCheck(check.Time, check.Problem);
        }
        // before any other service is made: the stored settings change the options every service reads
        await services.GetRequiredService<ServerSettings>().LoadAsync(app.Lifetime.ApplicationStopping);
        _ = services.GetRequiredService<ServerSecret>();
        await services.GetRequiredService<UserAdministration>().CreateConfiguredAdminAsync(app.Lifetime.ApplicationStopping);
        await services.GetRequiredService<AdminPasswordReset>().StartAsync(app.Lifetime.ApplicationStopping);
        if (!PdfService.IsAvailable)
        {
            app.Logger.LogWarning("PDF support is not available ({Reason}): PDFs stay download-only", PdfService.UnavailableReason);
        }
        var publicUrl = services.GetRequiredService<StripWolfOptions>().PublicUrl;
        if (!string.IsNullOrWhiteSpace(publicUrl) && !PairingAddress.TryNormalize(publicUrl, out _, out var error))
        {
            app.Logger.LogWarning("StripWolf:PublicUrl is ignored: {Error}", error);
        }
        if (startup.Restored && !options.ScanOnStartup)
        {
            // files added, moved or converted after the backup are found again (with ScanOnStartup every library is scanned anyway)
            var queue = services.GetRequiredService<TaskQueue>();
            foreach (var library in await services.GetRequiredService<ILibraryRepository>().ListAsync(LibraryAccess.All, app.Lifetime.ApplicationStopping))
            {
                queue.Enqueue(new ScanLibraryTask(library.Id));
            }
        }
        app.Logger.LogInformation("Prepared the start in {Seconds:0.0} s", progress.Elapsed.TotalSeconds);
        return true;
    }

    public static WebApplication UseStripWolf(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<StripWolfOptions>();
        app.UseMiddleware<ActivityMiddleware>();
        // open event streams end at shutdown instead of holding it up
        app.Lifetime.ApplicationStopping.Register(() => app.Services.GetRequiredService<EventHub>().CloseAll());
        if (options.ForwardedHeaders.Enabled)
        {
            app.UseForwardedHeaders();
        }
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<ClientCacheMiddleware>();
        app.UseResponseCompression();
        app.UseMiddleware<ApiErrorMiddleware>();
        app.UseStatusCodePages(context =>
        {
            var http = context.HttpContext;
            return ApiErrors.IsApiPath(http) ? ApiErrors.WriteAsync(http, http.Response.StatusCode, null) : Task.CompletedTask;
        });
        app.UseRouting();
        app.UseAuthentication();
        app.UseMiddleware<ReaderActivityMiddleware>();
        app.UseMiddleware<AccessLogMiddleware>();
        app.UseMiddleware<CsrfMiddleware>();
        app.UseAuthorization();

        app.MapDefaultEndpoints();
        StripWolf.Server.KomgaApi.Api.MapKomgaApi(app);
        StripWolf.Server.StripWolfApi.Api.MapStripWolfApi(app);
        app.MapStaticAssets().AllowAnonymous();
        // Unknown API paths are a JSON 404, never the client's index.html
        app.MapFallback("/api/{**path}", () => Results.NotFound());
        app.MapFallbackToFile("index.html", "index.html").AllowAnonymous();
        app.MapFallbackToFile("{*path:nonfile}", "index.html").AllowAnonymous();
        return app;
    }
}
