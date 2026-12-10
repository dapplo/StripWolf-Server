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
        return app;
    }
}
