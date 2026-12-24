using System.Security.Authentication;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace StripWolf.Server.Configuration;

/// <summary>
/// Answers TLS with the <see cref="HomeCertificate"/> on the plain HTTP addresses, next to HTTP: the StripWolf app uses it for a
/// server's home address, with no port to add. The first byte of a connection tells them apart: a TLS handshake starts with 0x16,
/// an HTTP request with a letter.
/// </summary>
public static class HomeTls
{
    private const byte TlsHandshake = 0x16;

    /// <summary>
    /// False when an HTTPS address is configured: that one has a certificate of its own, and Kestrel's endpoint defaults would put
    /// this one in front of it.
    /// </summary>
    public static bool IsOffered(IConfiguration configuration) =>
        string.IsNullOrWhiteSpace(configuration["https_ports"])
        && !IsHttps(configuration["urls"])
        && !configuration.GetSection("Kestrel:Endpoints").GetChildren().Any(endpoint => IsHttps(endpoint["Url"]));

    private static bool IsHttps(string? urls) => urls?.Contains("https:", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Call in <see cref="KestrelServerOptions.ConfigureEndpointDefaults"/></summary>
    public static void AnswerTlsToo(this ListenOptions address)
    {
        var services = address.ApplicationServices;
        if (services.GetRequiredService<HomeCertificate>().Certificate is not { } certificate)
        {
            return;
        }
        // As long as Kestrel keeps an idle connection
        var patience = address.KestrelServerOptions.Limits.KeepAliveTimeout;
        address.Use(http =>
        {
            var tls = TlsBefore(http, services, certificate);
            return async connection =>
            {
                if (await FirstByteAsync(connection, patience) is { } first)
                {
                    await (first == TlsHandshake ? tls : http)(connection);
                }
            };
        });
    }

    /// <summary>Kestrel's own TLS in front of <paramref name="http"/>. It belongs to an address, so it gets one that is never opened.</summary>
    private static ConnectionDelegate TlsBefore(ConnectionDelegate http, IServiceProvider services, System.Security.Cryptography.X509Certificates.X509Certificate2 certificate)
    {
        ConnectionDelegate? tls = null;
        new KestrelServerOptions { ApplicationServices = services }.ListenLocalhost(1, branch =>
        {
            // The address itself speaks HTTP/1.1, as every plain HTTP address
            branch.Protocols = HttpProtocols.Http1;
            branch.UseHttps(new HttpsConnectionAdapterOptions { ServerCertificate = certificate, SslProtocols = SslProtocols.None });
            branch.Run(connection => http(connection));
            tls = ((IConnectionBuilder)branch).Build();
        });
        return tls!;
    }

    /// <summary>The first byte, left in place for whoever reads next; null when none came</summary>
    private static async Task<byte?> FirstByteAsync(ConnectionContext connection, TimeSpan patience)
    {
        // A server that stops does not wait for connections that never asked for anything
        var stopping = connection.Features.Get<IConnectionLifetimeNotificationFeature>()?.ConnectionClosedRequested ?? CancellationToken.None;
        using var end = CancellationTokenSource.CreateLinkedTokenSource(connection.ConnectionClosed, stopping);
        end.CancelAfter(patience);
        try
        {
            var result = await connection.Transport.Input.ReadAsync(end.Token);
            var buffer = result.Buffer;
            byte? first = buffer.IsEmpty ? null : buffer.FirstSpan[0];
            connection.Transport.Input.AdvanceTo(buffer.Start);
            return first;
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException)
        {
            return null;
        }
    }
}
