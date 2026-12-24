using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Configuration;

namespace StripWolf.Server.Tests.Server;

/// <summary>TLS on the plain HTTP address, with the key that <c>capabilities</c> names (docs/api-auth.md, "Home address")</summary>
public class HomeTlsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A server on a real port: the in-memory test server has no connections</summary>
    private static async Task<(TestServer Server, Uri Address)> StartAsync(TestServer? previous = null)
    {
        var server = previous is null ? new TestServer() : await previous.RestartAsync();
        server.UseKestrel(0);
        server.StartServer();
        var address = server.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features
            .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First();
        return (server, new Uri($"http://127.0.0.1:{new Uri(address.Replace("[::]", "localhost", StringComparison.Ordinal)).Port}/"));
    }

    private static async Task<string> KeyHashAsync(Uri address)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, address.Port, Ct);
        await using var tls = new SslStream(client.GetStream());
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = "192.168.1.20",
            RemoteCertificateValidationCallback = (_, _, _, _) => true,
        }, Ct);
        using var certificate = X509CertificateLoader.LoadCertificate(tls.RemoteCertificate!.GetRawCertData());
        return Convert.ToHexStringLower(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));
    }

    [Fact]
    public async Task Http_and_tls_share_the_address_and_the_key_is_the_one_the_server_names()
    {
        var (server, address) = await StartAsync();
        string named;
        using (var home = new HttpClient(new SocketsHttpHandler { SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true } }))
        using (var http = new HttpClient())
        using (var anonymous = new HttpClient())
        {
            var secure = new UriBuilder(address) { Scheme = "https" }.Uri;
            http.DefaultRequestHeaders.Add("X-Komga-Email", TestServer.AdminEmail);
            http.DefaultRequestHeaders.Add("X-Komga-Password", TestServer.AdminPassword);
            (await http.PostAsync(new Uri(address, "/api/stripwolf/v1/claim"), null, Ct)).EnsureSuccessStatusCode();

            home.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(TestServer.AdminEmail + ":" + TestServer.AdminPassword)));
            var capabilities = await TestServer.JsonAsync(await home.GetAsync(new Uri(secure, "/api/stripwolf/v1/capabilities"), Ct));
            named = capabilities["homeKeyHash"]!.GetValue<string>();
            Assert.Equal(await KeyHashAsync(address), named);

            // the server knows that the request came encrypted
            var signIn = await home.GetAsync(new Uri(secure, "/api/stripwolf/v1/users/me?remember-me=true"), Ct);
            Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
            Assert.Equal("same-origin", Assert.Single(signIn.Headers.GetValues("Cross-Origin-Opener-Policy")));

            // and plain HTTP still works next to it, on connections that are kept
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(new Uri(address, "/api/stripwolf/v1/capabilities"), Ct)).StatusCode);
            }
        }

        // the same key after a restart, so the app keeps trusting it
        var (again, newAddress) = await StartAsync(server);
        await using (again)
        {
            Assert.Equal(named, await KeyHashAsync(newAddress));
        }
    }

    [Fact]
    public void No_tls_and_no_key_when_it_is_not_offered()
    {
        using var folder = new Core.TempFolder();
        var secret = new Application.Security.ServerSecret(new Application.Infrastructure.ServerPaths(new() { DataPath = folder.Path }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Application.Security.ServerSecret>.Instance);
        using var certificate = new Application.Security.HomeCertificate(secret, false,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Application.Security.HomeCertificate>.Instance);
        Assert.Null(certificate.KeyHash);
        Assert.Null(certificate.Certificate);
    }

    [Fact]
    public async Task A_silent_connection_does_not_hold_up_a_stopping_server()
    {
        var (server, address) = await StartAsync();
        using var silent = new TcpClient();
        await silent.ConnectAsync(IPAddress.Loopback, address.Port, Ct);
        await Task.Delay(100, Ct);
        await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15), Ct);
        Assert.Equal(0, await silent.GetStream().ReadAsync(new byte[1], Ct));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData("urls", "http://*:25600", true)]
    [InlineData("urls", "http://*:25600;https://*:25643", false)]
    [InlineData("https_ports", "25643", false)]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://*:25600", true)]
    [InlineData("Kestrel:Endpoints:Https:Url", "https://*:25643", false)]
    public void Not_offered_beside_a_certificate_of_the_owner(string? key, string? value, bool offered) =>
        Assert.Equal(offered, HomeTls.IsOffered(new ConfigurationBuilder()
            .AddInMemoryCollection(key is null ? [] : [new(key, value)]).Build()));
}
