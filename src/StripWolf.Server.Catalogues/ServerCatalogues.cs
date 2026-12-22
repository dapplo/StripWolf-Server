using System.Diagnostics;
using Microsoft.Extensions.Logging;
using StripWolf.Catalogues;
using StripWolf.Server.Application;
using StripWolf.Server.Application.Configuration;

namespace StripWolf.Server.Catalogues;

/// <summary>The catalogue client shared with the StripWolf app (<see cref="CatalogueClient"/>), with the server's settings, User-Agent and log</summary>
public static class ServerCatalogues
{
    /// <summary>The client over <paramref name="transport"/>; the settings an admin changes in the browser apply to its next request</summary>
    public static IBookCatalogues Create(CatalogueTransport transport, StripWolfOptions options, TimeProvider clock, ILogger<CatalogueClient> logger)
    {
        var version = ServerVersion.Current;
        var plus = version.IndexOf('+');
        var product = new CatalogueProduct("StripWolf-Server", plus > 0 ? version[..plus] : version, "https://github.com/dapplo/StripWolf-Server");
        return new CatalogueClient(transport, options.IsbnLookup, product, clock,
            (level, message) => logger.Log(Level(level), "{Message}", message));
    }

    private static LogLevel Level(TraceLevel level) => level switch
    {
        TraceLevel.Error => LogLevel.Error,
        TraceLevel.Warning => LogLevel.Warning,
        TraceLevel.Info => LogLevel.Information,
        _ => LogLevel.Debug,
    };
}
