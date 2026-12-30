using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace StripWolf.Server.Tests.Server;

/// <summary><c>GET /api/stripwolf/v1/admin/server</c> and <c>POST server/trim</c>: what the server process uses (docs/stripwolf-api.md, "Server status")</summary>
public class ServerStatusTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admins_see_memory_processor_database_and_data_folder()
    {
        using var server = new TestServer();
        TestComics.WriteLibrary(server.LibraryPath);
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using (var created = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct))
        {
            created.EnsureSuccessStatusCode();
        }
        await server.WaitForIdleAsync();

        using var response = await admin.GetAsync("/api/stripwolf/v1/admin/server", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var status = await TestServer.JsonAsync(response);

        Assert.False(string.IsNullOrEmpty(status["version"]!.GetValue<string>()));
        Assert.StartsWith(".NET", status["runtime"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.True(status["processors"]!.GetValue<int>() >= 1);
        Assert.True(status["uptimeSeconds"]!.GetValue<double>() >= 0);
        Assert.True(status["cpu"]!["totalSeconds"]!.GetValue<double>() > 0);

        var memory = status["memory"]!;
        Assert.True(memory["workingSetBytes"]!.GetValue<long>() > 0);
        Assert.True(memory["managedHeapBytes"]!.GetValue<long>() > 0);
        Assert.True(memory["managedCommittedBytes"]!.GetValue<long>() > 0);
        Assert.True(memory["sqliteBytes"]!.GetValue<long>() > 0);
        Assert.True(memory["availableBytes"]!.GetValue<long>() > 0);
        Assert.True(memory["threads"]!.GetValue<int>() > 0);
        if (OperatingSystem.IsLinux() && File.Exists("/proc/self/cgroup"))
        {
            // the test process's own control group (CI and this container both have one)
            var container = memory["container"]!;
            Assert.True(container["usageBytes"]!.GetValue<long>() > 0);
            Assert.True(container["processBytes"]!.GetValue<long>() >= 0);
            Assert.True(container["fileCacheBytes"]!.GetValue<long>() >= 0);
        }

        var storage = status["storage"]!;
        var dataPath = Path.GetFullPath(server.DataPath);
        Assert.Equal(dataPath, storage["dataPath"]!.GetValue<string>());
        Assert.Equal(Path.Combine(dataPath, "stripwolf.db"), storage["databaseFile"]!.GetValue<string>());
        Assert.True(storage["databaseBytes"]!.GetValue<long>() > 0);
        // the scan made covers
        var coverFiles = Directory.GetFiles(Path.Combine(dataPath, "thumbnails"), "*", SearchOption.AllDirectories);
        Assert.True(coverFiles.Length > 0);
        Assert.Equal(coverFiles.Length, storage["thumbnailsFiles"]!.GetValue<int>());
        Assert.Equal(coverFiles.Sum(file => new FileInfo(file).Length), storage["thumbnailsBytes"]!.GetValue<long>());
        Assert.True(storage["pageCacheMaxBytes"]!.GetValue<long>() > 0);
        Assert.True(storage["convertedCacheMaxBytes"]!.GetValue<long>() > 0);
        Assert.True(storage["totalBytes"]!.GetValue<long>() >= storage["freeBytes"]!.GetValue<long>());

        // the processor use of the last minute, however often somebody asks
        await Task.Delay(1100, Ct);
        for (var request = 0; request < 2; request++)
        {
            var again = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/server", Ct));
            Assert.NotNull(again["cpu"]!["recentPercent"]);
            Assert.InRange(again["cpu"]!["recentSeconds"]!.GetValue<double>(), 1, 70);
        }
    }

    [Fact]
    public async Task Only_admins_may_look_or_free_memory()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var readerKey = await DocumentTests.UserAsync(server, admin, "reader@example.com", ["PAGE_STREAMING"], null);
        using var reader = server.WithApiKey(readerKey);
        using var anonymous = server.Anonymous();

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/stripwolf/v1/admin/server", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/stripwolf/v1/admin/server/trim", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/stripwolf/v1/admin/server", Ct)).StatusCode);
    }

    [Fact]
    public async Task Free_memory_now_trims_and_reports_the_floor()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var before = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/server", Ct));
        var trims = before["memory"]!["trims"]!.GetValue<int>();

        using var response = await admin.PostAsync("/api/stripwolf/v1/admin/server/trim", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = (await TestServer.JsonAsync(response))["memory"]!;
        Assert.Equal(trims + 1, after["trims"]!.GetValue<int>());
        Assert.True(after["workingSetAfterTrimBytes"]!.GetValue<long>() > 0);
        Assert.NotNull(after["lastTrimAt"]);
    }

    [Fact]
    public async Task Looking_at_the_status_is_not_activity()
    {
        using var server = new TestServer();
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        await server.WaitForIdleAsync();
        var activity = server.Services.GetRequiredService<ServerActivity>();
        activity.TakePending();

        (await admin.GetAsync("/api/stripwolf/v1/admin/server", Ct)).EnsureSuccessStatusCode();
        Assert.False(activity.HasPending);
        Assert.False(activity.IsInteractive);

        // anything else is
        (await admin.GetAsync("/api/stripwolf/v1/libraries", Ct)).EnsureSuccessStatusCode();
        Assert.True(activity.HasPending);
    }

    [Theory]
    [InlineData("GET", "/api/stripwolf/v1/admin/server", true)]
    [InlineData("GET", "/api/stripwolf/v1/Admin/Server", true)]
    [InlineData("GET", "/api/stripwolf/v1/server", false)]
    [InlineData("POST", "/api/stripwolf/v1/admin/server/trim", false)]
    [InlineData("POST", "/api/stripwolf/v1/admin/server", false)]
    [InlineData("GET", "/api/stripwolf/v1/admin/server/x", false)]
    [InlineData("GET", "/api/v1/server", false)]
    public void Only_reading_the_status_is_exempt(string method, string path, bool exempt)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        Assert.Equal(exempt, ActivityMiddleware.IsServerStatus(context.Request));
    }

    [Fact]
    public void Folder_sizes_count_files_in_subfolders()
    {
        var folder = Path.Combine(Path.GetTempPath(), "sw-size-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "sub"));
            File.WriteAllBytes(Path.Combine(folder, "a"), new byte[100]);
            File.WriteAllBytes(Path.Combine(folder, "sub", "b"), new byte[23]);
            Assert.Equal((123L, 2), ServerStatus.FolderSize(folder));
            Assert.Equal((0L, 0), ServerStatus.FolderSize(Path.Combine(folder, "missing")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
