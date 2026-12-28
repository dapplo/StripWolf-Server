using Microsoft.Extensions.DependencyInjection;
using System.Net;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Scan speed (docs/scan-speed.md): the scan history with the settings each scan ran with, the scan test that measures settings on
/// a sample without changing the library, and the search that picks the settings to try from the measurements.
/// </summary>
public class ScanSpeedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Runs a search against a disk model: bytes per second for settings. Returns what was measured (in order) and the recommendation.
    /// </summary>
    private static (List<(string Step, ScanSettings Settings)> Tried, ScanSettings Recommended, double Gain) Search(ScanSettings current,
        Func<ScanSettings, double> disk)
    {
        var search = new ScanSettingSearch(current);
        var tried = new List<(string, ScanSettings)>();
        while (search.Next() is var (step, settings))
        {
            Assert.True(tried.Count < 20, "the search must end");
            var rate = search.TryReuse(settings)?.BytesPerSecond ?? disk(settings);
            tried.Add((step, settings));
            search.Record(settings, rate);
        }
        Assert.True(search.Done);
        var (recommended, gain) = search.Recommendation();
        return (tried, recommended, gain);
    }

    [Fact]
    public void A_mirror_that_reads_two_books_best_gets_two_reads_and_the_search_stops_when_more_are_not_faster()
    {
        // a two-disk mirror: 1 read 100 MB/s, 2 reads 180 MB/s, more seek and get slower; workers beyond reads and read size do nothing
        var (tried, recommended, gain) = Search(new ScanSettings(4, 0, 1024), s => s.EffectiveDiskReads switch
        {
            1 => 100e6,
            2 => 180e6,
            4 => 120e6,
            _ => 90e6,
        });
        Assert.Equal(ScanTestSteps.Current, tried[0].Step);
        var reads = tried.Where(t => t.Step == ScanTestSteps.DiskReads).Select(t => t.Settings.EffectiveDiskReads).ToList();
        // 4 (the current settings) is reused, 8 and 16 are never tried
        Assert.Equal([1, 2, 4], reads);
        Assert.Contains(tried, t => t.Step == ScanTestSteps.Workers && t.Settings is { Workers: 4, EffectiveDiskReads: 2 });
        Assert.Contains(tried, t => t.Step == ScanTestSteps.ReadSize && t.Settings.ReadKilobytes == 4096);
        Assert.Contains(tried, t => t.Step == ScanTestSteps.ReadSize && t.Settings.ReadKilobytes == 256);
        Assert.Equal(new ScanSettings(2, 0, 1024), recommended);
        Assert.Equal(50, gain);
    }

    [Fact]
    public void A_fast_disk_ramps_up_reads_and_larger_reads_while_each_step_pays()
    {
        // an SSD: reads scale up to 8, more workers than reads do not help, 4 MiB reads help a little, 16 MiB do not
        var (tried, recommended, gain) = Search(new ScanSettings(4, 0, 1024), s =>
            Math.Min(s.EffectiveDiskReads, 8) * 100e6 * (s.ReadKilobytes >= 4096 ? 1.1 : 1));
        Assert.Equal([1, 2, 4, 8, 16], tried.Where(t => t.Step == ScanTestSteps.DiskReads).Select(t => t.Settings.EffectiveDiskReads));
        Assert.DoesNotContain(tried, t => t.Settings.ReadKilobytes == 256);
        Assert.Equal(new ScanSettings(8, 0, 4096), recommended);
        Assert.Equal(120, gain);
    }

    [Fact]
    public void When_nothing_is_faster_the_current_settings_stay()
    {
        var (tried, recommended, gain) = Search(new ScanSettings(2, 0, 1024), _ => 100e6);
        Assert.Equal(new ScanSettings(2, 0, 1024), recommended);
        Assert.Equal(0, gain);
        // one step per stage, then the next stage
        Assert.Equal(2, tried.Count(t => t.Step == ScanTestSteps.DiskReads));
        Assert.Single(tried, t => t.Step == ScanTestSteps.Workers);
    }

    [Fact]
    public void Settings_resolve_from_the_library_then_the_server_and_a_limit_at_the_workers_is_none()
    {
        var options = new StripWolfOptions { ScanWorkers = 3, ScanDiskReads = 2, ScanReadKilobytes = 512 };
        Assert.Equal(new ScanSettings(3, 2, 512), ScanSettings.For(new StripWolf.Server.Domain.Library { Id = "l", Name = "l", Root = "/" }, options));
        Assert.Equal(new ScanSettings(6, 1, 4096),
            ScanSettings.For(new StripWolf.Server.Domain.Library { Id = "l", Name = "l", Root = "/", ScanWorkers = 6, ScanDiskReads = 1, ScanReadKilobytes = 4096 }, options));
        Assert.Null(BookProcessor.CreateDiskReadLimit(new ScanSettings(2, 2, 1024)));
        Assert.Null(BookProcessor.CreateDiskReadLimit(new ScanSettings(2, 0, 1024)));
        using var limit = BookProcessor.CreateDiskReadLimit(new ScanSettings(4, 2, 1024));
        Assert.Equal(2, limit!.CurrentCount);
        Assert.Null(ScanSettings.ProblemWithLibraryValues(0, 0, 0));
        Assert.NotNull(ScanSettings.ProblemWithLibraryValues(null, 17, null));
        Assert.NotNull(ScanSettings.ProblemWithLibraryValues(null, null, 32));
    }

    [Fact]
    public async Task A_test_run_measures_a_sample_without_changing_the_library_and_its_recommendation_can_be_applied()
    {
        using var server = new TestServer();
        server.Settings["StripWolf:ScanWorkers"] = "2";
        for (var series = 1; series <= 3; series++)
        {
            Directory.CreateDirectory(Path.Combine(server.LibraryPath, $"Series {series}"));
            for (var number = 1; number <= 4; number++)
            {
                CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, $"Series {series}", $"Series {series} {number}.cbz"),
                    [("001.jpg", CoreTestFiles.Jpeg(400, 600)), ("002.jpg", CoreTestFiles.Jpeg(400, 600))]);
            }
        }
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        using var invalid = await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath, scanWorkers = 17 }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var library = await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct));
        var id = library["id"]!.GetValue<string>();
        Assert.Equal(0, library["scanWorkers"]!.GetValue<int>());
        Assert.Equal(0, library["scanReadKilobytes"]!.GetValue<int>());
        await server.WaitForIdleAsync();

        // the first scan is in the history with its settings
        var history = (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-history", Ct))).AsArray();
        var scan = Assert.Single(history)!;
        Assert.Equal("SCAN", scan["kind"]!.GetValue<string>());
        Assert.Equal("DONE", scan["outcome"]!.GetValue<string>());
        Assert.Equal(12, scan["booksAnalyzed"]!.GetValue<int>());
        Assert.Equal(12, scan["filesFound"]!.GetValue<int>());
        Assert.Equal(2, scan["workers"]!.GetValue<int>());
        Assert.Equal(1024, scan["readKilobytes"]!.GetValue<int>());
        Assert.True(scan["bytesPerSecond"]!.GetValue<double>() > 0);

        var settings = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-settings", Ct));
        Assert.Equal(2, settings["workers"]!.GetValue<int>());
        Assert.Equal(2, settings["diskReads"]!.GetValue<int>());
        Assert.Equal(1024, settings["readKilobytes"]!.GetValue<int>());

        using (var none = await client.GetAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-test", Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, none.StatusCode);
        }
        using (var tooFew = await client.PostAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-test", new { sampleSize = 2 }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, tooFew.StatusCode);
        }
        var booksBefore = await (await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)).Content.ReadAsStringAsync(Ct);

        using (var started = await client.PostAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-test", new { sampleSize = 6 }, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        }
        await server.WaitForIdleAsync();
        var test = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-test", Ct));
        Assert.Equal("DONE", test["state"]!.GetValue<string>());
        Assert.Equal(6, test["books"]!.GetValue<int>());
        var runs = test["runs"]!.AsArray();
        Assert.Equal("CURRENT", runs[0]!["step"]!.GetValue<string>());
        Assert.All(runs, run => Assert.Equal(6, run!["books"]!.GetValue<int>()));
        Assert.Contains(runs, run => run!["step"]!.GetValue<string>() == "DISK_READS" && run["settings"]!["diskReads"]!.GetValue<int>() == 1);
        Assert.Contains(runs, run => run!["step"]!.GetValue<string>() == "READ_SIZE");
        // where the time went: the whole-file reads, the analyses and the covers of all books, and the processor time in the system
        Assert.All(runs, run =>
        {
            Assert.True(run!["readSeconds"]!.GetValue<double>() >= 0);
            Assert.True(run["readSeconds"]!.GetValue<double>() + run["analysisSeconds"]!.GetValue<double>() + run["coverSeconds"]!.GetValue<double>() > 0);
            Assert.InRange(run["kernelSeconds"]!.GetValue<double>(), 0, run["cpuSeconds"]!.GetValue<double>() + 0.01);
        });
        var recommended = test["recommended"]!;
        Assert.InRange(recommended["workers"]!.GetValue<int>(), 1, 16);
        Assert.Equal(OperatingSystem.IsLinux(), test["cacheDropped"]!.GetValue<bool>());

        // nothing about the books changed
        Assert.Equal(booksBefore, await (await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)).Content.ReadAsStringAsync(Ct));
        // every measured run is in the history, newest first, above the scan
        history = (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-history", Ct))).AsArray();
        var testRuns = history.Where(entry => entry!["kind"]!.GetValue<string>() == "TEST").ToList();
        Assert.Equal(runs.Count(run => !run!["reused"]!.GetValue<bool>()), testRuns.Count);
        Assert.All(testRuns, entry => Assert.Equal(test["id"]!.GetValue<string>(), entry!["testId"]!.GetValue<string>()));
        Assert.Equal("SCAN", history[^1]!["kind"]!.GetValue<string>());

        // one click: the library takes the values
        (await client.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{id}", new { scanWorkers = 3, scanDiskReads = 1, scanReadKilobytes = 4096 }, Ct)).EnsureSuccessStatusCode();
        using (var bad = await client.PatchAsJsonAsync($"/api/stripwolf/v1/admin/libraries/{id}", new { scanReadKilobytes = 10 }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        settings = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-settings", Ct));
        Assert.Equal(3, settings["workers"]!.GetValue<int>());
        Assert.Equal(1, settings["diskReads"]!.GetValue<int>());
        Assert.Equal(4096, settings["readKilobytes"]!.GetValue<int>());
        await server.WaitForIdleAsync();
        // the scan the change started used them (an unchanged library analyzes nothing, so its scan is recorded as a scan)
        history = (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-history?size=1", Ct))).AsArray();
        var latest = Assert.Single(history)!;
        Assert.Equal("SCAN", latest["kind"]!.GetValue<string>());
        Assert.Equal(3, latest["workers"]!.GetValue<int>());
        Assert.Equal(1, latest["diskReads"]!.GetValue<int>());
        Assert.Equal(4096, latest["readKilobytes"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_library_that_is_not_created_yet_is_tested_on_the_book_files_of_its_folders()
    {
        using var server = new TestServer();
        for (var number = 1; number <= 5; number++)
        {
            Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Series"));
            CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Series", $"Series {number}.cbz"), [("001.jpg", CoreTestFiles.Jpeg(300, 450))]);
        }
        // a format the form switched off and an excluded folder are left out, like a scan leaves them out
        File.WriteAllBytes(Path.Combine(server.LibraryPath, "Series", "Notes.pdf"), [1, 2, 3]);
        Directory.CreateDirectory(Path.Combine(server.LibraryPath, "Skip"));
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "Skip", "Skip 1.cbz"), [("001.jpg", CoreTestFiles.Jpeg(300, 450))]);
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));

        using (var noRoot = await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries/scan-test", new { library = new { name = "", root = "" } }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, noRoot.StatusCode);
        }
        using (var missing = await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries/scan-test", new { library = new { name = "", root = Path.Combine(server.LibraryPath, "Missing") } }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        }
        using (var tooFew = await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries/scan-test", new { library = new { root = server.LibraryPath }, sampleSize = 2 }, Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, tooFew.StatusCode);
        }
        string testId;
        using (var started = await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries/scan-test",
            new { library = new { name = "", root = server.LibraryPath, scanPdf = false, scanDirectoryExclusions = new[] { "Skip" }, scanWorkers = 2 }, sampleSize = 10 }, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            var body = await TestServer.JsonAsync(started);
            testId = body["id"]!.GetValue<string>();
            Assert.Equal("", body["libraryId"]!.GetValue<string>());
            Assert.Equal(2, body["current"]!["workers"]!.GetValue<int>());
        }
        await server.WaitForIdleAsync();
        var test = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/libraries/scan-test/{testId}", Ct));
        Assert.Equal("DONE", test["state"]!.GetValue<string>());
        Assert.Equal(5, test["books"]!.GetValue<int>());
        var runs = test["runs"]!.AsArray();
        Assert.Equal("CURRENT", runs[0]!["step"]!.GetValue<string>());
        Assert.All(runs, run => Assert.Equal(5, run!["books"]!.GetValue<int>()));
        Assert.NotNull(test["recommended"]);

        // nothing was created
        Assert.Empty((await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/admin/libraries", Ct))).AsArray());
        using (var unknown = await client.GetAsync("/api/stripwolf/v1/admin/libraries/scan-test/nope", Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }

        // a folder without books: the test says so
        var empty = Path.Combine(server.LibraryPath, "Skip", "Empty");
        Directory.CreateDirectory(empty);
        using (var started = await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries/scan-test", new { library = new { root = empty } }, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            var id = (await TestServer.JsonAsync(started))["id"]!.GetValue<string>();
            await server.WaitForIdleAsync();
            var failed = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/admin/libraries/scan-test/{id}", Ct));
            Assert.Equal("FAILED", failed["state"]!.GetValue<string>());
            Assert.Equal("NO_BOOKS", failed["problem"]!.GetValue<string>());
        }
        // only the latest test of a new library is kept
        using (var replaced = await client.GetAsync($"/api/stripwolf/v1/admin/libraries/scan-test/{testId}", Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, replaced.StatusCode);
        }
    }

    [Fact]
    public async Task Only_one_test_runs_at_a_time_and_a_queued_one_can_be_cancelled()
    {
        using var server = new TestServer();
        CoreTestFiles.WriteZip(Path.Combine(server.LibraryPath, "One.cbz"), [("001.jpg", CoreTestFiles.Jpeg(100, 150))]);
        using var client = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));
        var id = (await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct)))["id"]!.GetValue<string>();
        await server.WaitForIdleAsync();

        var tests = server.Services.GetRequiredService<ScanTestService>();
        var pause = server.Services.GetRequiredService<BackgroundPause>();
        // paused: the test stays queued
        await pause.PauseAsync(Ct);
        using (var started = await client.PostAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-test", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            var body = await TestServer.JsonAsync(started);
            Assert.Equal(100, body["sampleSize"]!.GetValue<int>());
            // the answer says where the test can be read
            using var located = await client.GetAsync(started.Headers.Location, Ct);
            Assert.Equal(HttpStatusCode.OK, located.StatusCode);
        }
        using (var second = await client.PostAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-test", null, Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        }
        using (var cancelled = await client.DeleteAsync($"/api/stripwolf/v1/admin/libraries/{id}/scan-test", Ct))
        {
            Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        }
        Assert.Equal(ScanTestStates.Cancelled, tests.Get(id)!.State);
        await pause.ResumeAsync(Ct);
        await server.WaitForIdleAsync();
        Assert.Equal(ScanTestStates.Cancelled, tests.Get(id)!.State);
        Assert.Empty(tests.Get(id)!.Runs);
    }
}
