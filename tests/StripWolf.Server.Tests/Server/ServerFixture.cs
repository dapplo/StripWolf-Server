using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Boots the real app (Request Delegate Generator code, real SQLite in a temp folder) on a temp library of generated comics.
/// Each instance is an independent server: its own data folder, libraries and in-memory throttling state.
/// </summary>
public class TestServer : WebApplicationFactory<Program>
{
    public const string AdminEmail = "admin@example.com";
    public const string AdminPassword = "admin-password-1";

    private readonly TempFolder _folder;
    private bool _ownsFolder = true;

    public TestServer() : this(null)
    {
    }

    /// <summary>A server on the data and library folders of <paramref name="previous"/> (a restart), or on new ones</summary>
    public TestServer(TestServer? previous)
    {
        _folder = previous?._folder ?? new TempFolder();
        if (previous is not null)
        {
            // the folder now belongs to the new server (dispose the previous one first)
            previous._ownsFolder = false;
            foreach (var (key, value) in previous.Settings)
            {
                Settings[key] = value;
            }
        }
        DataPath = _folder.File("data");
        LibraryPath = _folder.File("comics");
        OtherLibraryPath = _folder.File("other");
        Directory.CreateDirectory(LibraryPath);
        Directory.CreateDirectory(OtherLibraryPath);
    }

    public string DataPath { get; }

    public string LibraryPath { get; }

    public string OtherLibraryPath { get; }

    public string Root => _folder.Path;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("StripWolf:DataPath", DataPath);
        builder.UseSetting("StripWolf:ScanOnStartup", "false");
        // the starting page would listen on a real port (StartingHostTests test it on its own)
        builder.UseSetting("StripWolf:StartingPage", "false");
        // conversions ahead of time are tested on their own (ConvertOnScanTests); elsewhere they would race the assertions
        builder.UseSetting("StripWolf:ConvertOnScan", "false");
        builder.UseSetting("StripWolf:PasswordIterations", "1000");
        builder.UseSetting("StripWolf:ImageWorkers", "1");
        // no request to GitHub from the tests (UpdateTests give the update check a release feed of their own)
        builder.UseSetting("StripWolf:Update:Check", "false");
        // the machine's own temperature must not slow the tests down (HeatGuardTests give the guard sensors of their own)
        builder.UseSetting("StripWolf:HeatGuard", "false");
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
        foreach (var (key, value) in Settings)
        {
            builder.UseSetting(key, value);
        }
        if (ExtraServices is { } extra)
        {
            builder.ConfigureTestServices(extra);
        }
    }

    /// <summary>Replaces services before the server starts (after the server's own registrations), e.g. the catalogues of the ISBN lookup</summary>
    public Action<IServiceCollection>? ExtraServices { get; set; }

    /// <summary>Stops this server and starts a new one on the same data and library folders</summary>
    public async Task<TestServer> RestartAsync()
    {
        _ownsFolder = false;
        await DisposeAsync();
        return new TestServer(this);
    }

    /// <summary>Extra configuration (<c>StripWolf:...</c>), applied when the server starts</summary>
    public Dictionary<string, string> Settings { get; } = new(StringComparer.Ordinal);

    public HttpClient Anonymous() => CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    /// <summary>
    /// A client with an API key. The steps an admin's key may not do (docs/api-auth.md, "What an API key cannot do": users, backups)
    /// are sent again with the admin's password, as the browser's session would do them, so tests that only set something up need
    /// no second client; <see cref="WithApiKeyOnly"/> is the key alone, for the tests of that rule.
    /// </summary>
    public HttpClient WithApiKey(string key)
    {
        var client = CreateDefaultClient(new PasswordForAccountSteps());
        client.DefaultRequestHeaders.Add("X-API-Key", key);
        return client;
    }

    public HttpClient WithApiKeyOnly(string key)
    {
        var client = Anonymous();
        client.DefaultRequestHeaders.Add("X-API-Key", key);
        return client;
    }

    private sealed class PasswordForAccountSteps : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var response = await base.SendAsync(request, cancellationToken);
            if (response.StatusCode != System.Net.HttpStatusCode.Forbidden
                || !(await response.Content.ReadAsStringAsync(cancellationToken)).Contains("an API key cannot", StringComparison.Ordinal))
            {
                return response;
            }
            response.Dispose();
            var again = new HttpRequestMessage(request.Method, request.RequestUri);
            foreach (var header in request.Headers.Where(header => header.Key != "X-API-Key"))
            {
                again.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            again.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(AdminEmail + ":" + AdminPassword)));
            if (body is not null)
            {
                again.Content = new ByteArrayContent(body);
                foreach (var header in request.Content!.Headers)
                {
                    again.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
            return await base.SendAsync(again, cancellationToken);
        }
    }

    public HttpClient WithBasic(string email, string password)
    {
        var client = Anonymous();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(email + ":" + password)));
        return client;
    }

    /// <summary>Waits until the background queue is empty</summary>
    public async Task WaitForIdleAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        // A task enqueued by a request may not have reached the queue when the response returns: settle twice
        await Services.GetRequiredService<TaskQueue>().WaitForIdleAsync(timeout.Token);
        await Task.Delay(50, timeout.Token);
        await Services.GetRequiredService<TaskQueue>().WaitForIdleAsync(timeout.Token);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && _ownsFolder)
        {
            _folder.Dispose();
        }
    }

    public static async Task<JsonNode> JsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        return JsonNode.Parse(text)!;
    }
}

/// <summary>
/// The shared scenario: an admin (claimed), an API key, library "Comics" with two series and a one-shot, library "Other" with one
/// series, a reader restricted to "Other" (roles PAGE_STREAMING only), all scanned.
/// </summary>
public sealed class ScannedServer : TestServer, IAsyncLifetime
{
    public string AdminKey { get; private set; } = "";
    public string ReaderKey { get; private set; } = "";
    public string ReaderId { get; private set; } = "";
    public string LibraryId { get; private set; } = "";
    public string OtherLibraryId { get; private set; } = "";

    public const string ReaderEmail = "reader@example.com";
    public const string ReaderPassword = "reader-password-1";

    public async ValueTask InitializeAsync()
    {
        TestComics.WriteLibrary(LibraryPath);
        TestComics.WriteOtherLibrary(OtherLibraryPath);

        using var anonymous = Anonymous();
        using (var claim = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/claim"))
        {
            claim.Headers.Add("X-Komga-Email", AdminEmail);
            claim.Headers.Add("X-Komga-Password", AdminPassword);
            (await anonymous.SendAsync(claim)).EnsureSuccessStatusCode();
        }

        using var basic = WithBasic(AdminEmail, AdminPassword);
        AdminKey = (await JsonAsync(await basic.PostAsJsonAsync("/api/stripwolf/v1/users/me/api-keys", new { comment = "StripWolf" })))["key"]!.GetValue<string>();

        using var admin = WithApiKey(AdminKey);
        LibraryId = (await JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = LibraryPath })))["id"]!.GetValue<string>();
        OtherLibraryId = (await JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Other", root = OtherLibraryPath })))["id"]!.GetValue<string>();

        ReaderId = (await JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/users", new
        {
            email = ReaderEmail,
            password = ReaderPassword,
            roles = new[] { "PAGE_STREAMING" },
            sharedLibraries = new { all = false, libraryIds = new[] { OtherLibraryId } },
        })))["id"]!.GetValue<string>();
        using var reader = WithBasic(ReaderEmail, ReaderPassword);
        ReaderKey = (await JsonAsync(await reader.PostAsJsonAsync("/api/stripwolf/v1/users/me/api-keys", new { comment = "Reader" })))["key"]!.GetValue<string>();

        await WaitForIdleAsync();
    }

    public HttpClient Admin() => WithApiKey(AdminKey);

    public HttpClient Reader() => WithApiKey(ReaderKey);

    /// <summary>Series by title (admin view)</summary>
    public async Task<JsonNode> SeriesAsync(string title)
    {
        using var client = Admin();
        var page = await JsonAsync(await client.GetAsync("/api/stripwolf/v1/series?unpaged=true"));
        return page["content"]!.AsArray().First(series => series!["metadata"]!["title"]!.GetValue<string>() == title)!;
    }

    public async Task<JsonArray> BooksOfAsync(string seriesId)
    {
        using var client = Admin();
        return (await JsonAsync(await client.GetAsync($"/api/stripwolf/v1/series/{seriesId}/books")))["content"]!.AsArray();
    }
}

/// <summary>The generated comics</summary>
public static class TestComics
{
    public static string ComicInfo(int number, string title) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <ComicInfo xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <Title>{title}</Title>
          <Series>Alpha Saga</Series>
          <Number>{number}</Number>
          <Count>2</Count>
          <Volume>1</Volume>
          <Summary>Summary {number}</Summary>
          <Year>2020</Year>
          <Month>{number + 2}</Month>
          <Day>15</Day>
          <Writer>Wanda Writer, Walter Words</Writer>
          <Penciller>Paula Pencil</Penciller>
          <CoverArtist>Carl Cover</CoverArtist>
          <Publisher>Wolf Press</Publisher>
          <Genre>Adventure, Fantasy</Genre>
          <Tags>Dragons, Quest</Tags>
          <Web>https://example.com/alpha/{number} javascript:alert(1)</Web>
          <LanguageISO>en</LanguageISO>
          <Manga>YesAndRightToLeft</Manga>
          <AgeRating>Teen</AgeRating>
          <StoryArc>The Long Arc</StoryArc>
          <StoryArcNumber>{number}</StoryArcNumber>
          <SeriesGroup>Wolf Universe</SeriesGroup>
          <GTIN>0-306-40615-2</GTIN>
        </ComicInfo>
        """;

    public static byte[] Tiff(int width, int height)
    {
        using var image = new Image<Rgba32>(width, height, new Rgba32(10, 200, 30));
        using var stream = new MemoryStream();
        image.Save(stream, new TiffEncoder());
        return stream.ToArray();
    }

    /// <summary>
    /// <c>Alpha/Alpha 001.cbz</c>, <c>Alpha/Alpha 002.cbz</c> (ComicInfo, 3 pages), <c>Beta/Beta 01.cbz</c> (no ComicInfo, a TIFF
    /// page), <c>Lonely.cbz</c> in the root (one-shot) and <c>notes.txt</c> (ignored)
    /// </summary>
    public static void WriteLibrary(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Alpha"));
        Directory.CreateDirectory(Path.Combine(root, "Beta"));
        for (var number = 1; number <= 2; number++)
        {
            CoreTestFiles.WriteZip(Path.Combine(root, "Alpha", $"Alpha {number:000}.cbz"),
            [
                ("ComicInfo.xml", Encoding.UTF8.GetBytes(ComicInfo(number, $"Chapter {number}"))),
                ("page-10.jpg", CoreTestFiles.Jpeg(400, 600)),
                ("page-2.png", CoreTestFiles.Png(400, 600)),
                ("page-1.jpg", CoreTestFiles.Jpeg(400, 600, new Rgba32(10, 10, 250))),
            ]);
        }
        CoreTestFiles.WriteZip(Path.Combine(root, "Beta", "Beta 01.cbz"),
        [
            ("01.jpg", CoreTestFiles.Jpeg(300, 450)),
            ("02.tif", Tiff(120, 180)),
        ]);
        CoreTestFiles.WriteZip(Path.Combine(root, "Lonely.cbz"), [("cover.jpg", CoreTestFiles.Jpeg(200, 300))]);
        File.WriteAllText(Path.Combine(root, "notes.txt"), "not a book");
    }

    public static void WriteOtherLibrary(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Gamma"));
        CoreTestFiles.WriteZip(Path.Combine(root, "Gamma", "Gamma 1.cbz"),
        [
            ("1.jpg", CoreTestFiles.Jpeg(300, 450)),
            ("2.jpg", CoreTestFiles.Jpeg(300, 450)),
        ]);
    }
}
