using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
namespace StripWolf.Server.Endpoints;

/// <summary>Maps every API endpoint group</summary>
public static class Api
{
    public static IEndpointRouteBuilder MapStripWolfApi(this IEndpointRouteBuilder app)
    {
        UserEndpoints.Map(app);
        LibraryEndpoints.Map(app);
        SeriesEndpoints.Map(app);
        BookEndpoints.Map(app);
        ReadListEndpoints.Map(app);
        CollectionEndpoints.Map(app);
        ReferentialEndpoints.Map(app);
        ThumbnailEndpoints.Map(app);
        StripWolfEndpoints.Map(app);
        UploadEndpoints.Map(app);
        ConversionEndpoints.Map(app);
        IgnoredEndpoints.Map(app);
        ConversionAdminEndpoints.Map(app);
        TaskProgressEndpoints.Map(app);
        PairingEndpoints.Map(app);
        ServerEndpoints.Map(app);
        SseEndpoints.Map(app);
        return app;
    }
}
