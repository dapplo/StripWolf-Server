using System.Text.Json;
using StripWolf.Server.KomgaApi.Endpoints;

namespace StripWolf.Server.KomgaApi;

/// <summary>
/// The Komga API adapter (<c>/api/v1</c>, <c>/api/v2</c>, <c>/sse/v1/events</c>): Komga's endpoints with Komga's DTOs, so Komga
/// clients see exactly Komga's fields (docs/komga-compatibility.md). It is for browsing, reading and the user's own account:
/// administration and editing, and everything StripWolf adds, live only in the StripWolf API.
/// </summary>
public static class Api
{
    /// <summary>Adds the source-generated JSON of Komga's DTOs to the server's JSON settings</summary>
    public static void AddKomgaApiJson(JsonSerializerOptions json)
    {
        json.Converters.Add(new KomgaDateTimeConverter());
        json.Converters.Add(new KomgaDateOnlyConverter());
        // ahead of any reflection-based resolver the host may have
        json.TypeInfoResolverChain.Insert(0, KomgaApiJsonContext.Default);
    }

    public static IEndpointRouteBuilder MapKomgaApi(this IEndpointRouteBuilder app)
    {
        UserEndpoints.Map(app);
        LibraryEndpoints.Map(app);
        SeriesEndpoints.Map(app);
        BookEndpoints.Map(app);
        ReadListEndpoints.Map(app);
        CollectionEndpoints.Map(app);
        ReferentialEndpoints.Map(app);
        ThumbnailEndpoints.Map(app);
        SseEndpoints.Map(app);
        return app;
    }
}
