namespace StripWolf.Server.Configuration;

/// <summary>The address the server listens on when nothing else says so</summary>
public static class ListenAddress
{
    /// <summary>Port 25600 (Komga's) on every IPv4 and IPv6 interface, as in the Docker image</summary>
    public const string Default = "http://*:25600";

    /// <summary>
    /// True when no listening address is configured: neither <c>urls</c> (<c>--urls</c>, <c>ASPNETCORE_URLS</c>, a launch profile),
    /// <c>http_ports</c>/<c>https_ports</c> (<c>ASPNETCORE_HTTP_PORTS</c>, set by the Docker image) nor a Kestrel endpoint.
    /// </summary>
    public static bool IsUnset(IConfiguration configuration) =>
        string.IsNullOrWhiteSpace(configuration["urls"])
        && string.IsNullOrWhiteSpace(configuration["http_ports"])
        && string.IsNullOrWhiteSpace(configuration["https_ports"])
        && !configuration.GetSection("Kestrel:Endpoints").GetChildren().Any();
}
