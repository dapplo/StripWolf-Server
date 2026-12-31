using System.Text.Json;
using StripWolf.Server.Contracts.Json;

namespace StripWolf.Server.StripWolfApi;

/// <summary>The StripWolf API adapter: its services, its JSON contracts and its endpoints (all under <c>/api/stripwolf/v1</c>)</summary>
public static class Api
{
    /// <summary>The route prefix of every endpoint of this API</summary>
    public const string Prefix = "/api/stripwolf/v1";

    /// <summary>
    /// The route prefix of the admin API: server administration that only the browser's admin pages use, never an app. Its JSON
    /// contracts are in StripWolf.Server.Contracts.Admin, which is not part of the NuGet package.
    /// </summary>
    public const string AdminPrefix = Prefix + "/admin";

    /// <summary>The services only this API needs</summary>
    public static IServiceCollection AddStripWolfApi(this IServiceCollection services)
    {
        services.AddSingleton<IStripWolfEventFormat, StripWolfEventFormat>();
        return services;
    }

    /// <summary>Adds the source-generated JSON of the contracts (StripWolf.Server.Contracts) to the server's JSON settings</summary>
    public static void AddStripWolfApiJson(JsonSerializerOptions json)
    {
        json.Converters.Add(new KomgaDateTimeConverter());
        json.Converters.Add(new KomgaDateOnlyConverter());
        // ahead of any reflection-based resolver the host may have
        json.TypeInfoResolverChain.Insert(0, AdminJsonContext.Default);
        json.TypeInfoResolverChain.Insert(0, StripWolfJsonContext.Default);
        json.TypeInfoResolverChain.Insert(0, KomgaJsonContext.Default);
    }

    public static IEndpointRouteBuilder MapStripWolfApi(this IEndpointRouteBuilder app)
    {
        UserEndpoints.Map(app);
        LibraryEndpoints.Map(app);
        FolderStructureEndpoints.Map(app);
        SeriesEndpoints.Map(app);
        BookEndpoints.Map(app);
        BookOverviewEndpoints.Map(app);
        RecentEndpoints.Map(app);
        PageBookmarkEndpoints.Map(app);
        ReadingMarkEndpoints.Map(app);
        ReadingHistoryEndpoints.Map(app);
        ReadListEndpoints.Map(app);
        CollectionEndpoints.Map(app);
        ShelfEndpoints.Map(app);
        ReferentialEndpoints.Map(app);
        ThumbnailEndpoints.Map(app);
        CoverEndpoints.Map(app);
        CapabilitiesEndpoints.Map(app);
        SyncEndpoints.Map(app);
        ReadProgressEndpoints.Map(app);
        ThumbnailBatchEndpoints.Map(app);
        LibraryStatsEndpoints.Map(app);
        CatalogueEndpoints.Map(app);
        BarcodeAndOcrEndpoints.Map(app);
        DuplicateEndpoints.Map(app);
        UploadEndpoints.Map(app);
        ConversionEndpoints.Map(app);
        IgnoredEndpoints.Map(app);
        ConversionAdminEndpoints.Map(app);
        TaskProgressEndpoints.Map(app);
        PairingEndpoints.Map(app);
        AccountSetupEndpoints.Map(app);
        ServerEndpoints.Map(app);
        AccessLogEndpoints.Map(app);
        BackupEndpoints.Map(app);
        IdentificationFileEndpoints.Map(app);
        HelperEndpoints.Map(app);
        HelperModeEndpoints.Map(app);
        SettingsEndpoints.Map(app);
        FileSystemEndpoints.Map(app);
        PageHashEndpoints.Map(app);
        RemoteSyncEndpoints.Map(app);
        ImportEndpoints.Map(app);
        RemoteServerEndpoints.Map(app);
        RemoteImportEndpoints.Map(app);
        LooseBookEndpoints.Map(app);
        BookMoveEndpoints.Map(app);
        SeriesMatchEndpoints.Map(app);
        MissingBooksEndpoints.Map(app);
        SyncSourceEndpoints.Map(app);
        SseEndpoints.Map(app);
        return app;
    }
}
