using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Files.Images;
using StripWolf.Server.Imaging;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Tests.Data;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Server;

/// <summary>The idle trimmer: when it gives memory back (debounce), the setting, and what a trim releases</summary>
public sealed class IdleTrimmerTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TestDatabase _db = null!;
    private ArchiveCache _archives = null!;
    private ImageService _images = null!;

    public async ValueTask InitializeAsync()
    {
        _db = await TestDatabase.CreateAsync();
        _archives = new ArchiveCache(new StripWolf.Server.Files.ComicFiles(), new StripWolfOptions(), NullLogger<ArchiveCache>.Instance);
        _images = new ImageService();
    }

    public async ValueTask DisposeAsync()
    {
        _images.Dispose();
        _archives.Dispose();
        await _db.DisposeAsync();
    }

    private ServerActivity _activity = null!;

    private IdleTrimmer Create(int seconds = 60)
    {
        var options = new StripWolfOptions { IdleTrimSeconds = seconds };
        _activity = new ServerActivity(options, _db.Clock);
        return new(options, _db.Clock, _activity, _archives, _images, _db.Database, new ServerPaths(new StripWolfOptions { DataPath = _db.Folder }),
            new StripWolf.Server.Files.ComicFiles(), NullLogger<IdleTrimmer>.Instance);
    }

    [Fact]
    public async Task Trims_once_after_the_idle_delay_following_startup()
    {
        var trimmer = Create();
        Assert.Equal(TimeSpan.FromSeconds(60), trimmer.Delay);
        _db.Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(await trimmer.TrimIfDueAsync(Ct));

        _db.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await trimmer.TrimIfDueAsync(Ct));
        Assert.Equal(1, trimmer.Trims);

        // nothing happened since: no second trim, however long it stays idle
        _db.Clock.Advance(TimeSpan.FromHours(5));
        Assert.False(trimmer.IsDue());
        Assert.False(await trimmer.TrimIfDueAsync(Ct));
        Assert.Equal(1, trimmer.Trims);
    }

    [Fact]
    public async Task Never_trims_while_work_is_in_flight_and_waits_the_full_delay_after_it()
    {
        var trimmer = Create();
        var request = _activity.BeginRequest(interactive: true);
        _db.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.False(trimmer.IsDue()); // a request (a long download) runs

        var work = _activity.Begin();
        request.Dispose();
        _db.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False(trimmer.IsDue()); // background work runs

        work.Dispose();
        _db.Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(await trimmer.TrimIfDueAsync(Ct));
        _db.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await trimmer.TrimIfDueAsync(Ct));
    }

    [Fact]
    public async Task Each_activity_restarts_the_idle_delay()
    {
        var trimmer = Create(seconds: 120);
        _db.Clock.Advance(TimeSpan.FromSeconds(121));
        Assert.True(await trimmer.TrimIfDueAsync(Ct));

        // a reader turning a page every 100 s never waits long enough
        for (var page = 0; page < 5; page++)
        {
            _activity.BeginRequest(interactive: true).Dispose();
            _db.Clock.Advance(TimeSpan.FromSeconds(100));
            Assert.False(await trimmer.TrimIfDueAsync(Ct));
        }
        _db.Clock.Advance(TimeSpan.FromSeconds(20));
        Assert.True(await trimmer.TrimIfDueAsync(Ct));
        Assert.Equal(2, trimmer.Trims);
    }

    [Fact]
    public async Task Requests_more_often_than_the_delay_still_get_a_trim_every_ten_delays_without_background_work()
    {
        var trimmer = Create(seconds: 60);
        _db.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True(await trimmer.TrimIfDueAsync(Ct));

        // a browser tab or an app asking every 30 s: never a quiet minute
        var trims = 0;
        for (var poll = 0; poll < 40; poll++)
        {
            _activity.BeginRequest(interactive: false).Dispose();
            _db.Clock.Advance(TimeSpan.FromSeconds(30));
            if (await trimmer.TrimIfDueAsync(Ct))
            {
                trims++;
            }
        }
        // 20 minutes: one trim after ten minutes and one after twenty
        Assert.Equal(2, trims);

        // background work holds it off: it may still be using what a trim would release
        var work = _activity.Begin();
        _db.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.False(trimmer.IsDue());
        work.Dispose();
        _activity.BeginRequest(interactive: false).Dispose();
        _db.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.False(trimmer.IsDue());
        _activity.BeginRequest(interactive: false).Dispose();
        _db.Clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(trimmer.IsDue());
    }

    [Fact]
    public async Task Zero_turns_it_off()
    {
        var trimmer = Create(seconds: 0);
        Assert.Equal(TimeSpan.Zero, trimmer.Delay);
        _db.Clock.Advance(TimeSpan.FromDays(1));
        Assert.False(trimmer.IsDue());
        Assert.False(await trimmer.TrimIfDueAsync(Ct));
        // the background loop ends at once
        await trimmer.StartAsync(Ct);
        await trimmer.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await trimmer.StopAsync(Ct);
    }

    [Fact]
    public void The_setting_defaults_to_a_minute_and_binds_from_configuration()
    {
        Assert.Equal(60, new StripWolfOptions().IdleTrimSeconds);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["StripWolf:IdleTrimSeconds"] = "300" })
            .Build();
        var options = configuration.GetSection(StripWolfOptions.Section).Get<StripWolfOptions>()!;
        Assert.Equal(300, options.IdleTrimSeconds);
        Assert.Equal(TimeSpan.FromSeconds(300), Create(options.IdleTrimSeconds).Delay);
        // out of range values are clamped (negative: off, at most a day)
        Assert.Equal(TimeSpan.Zero, Create(-5).Delay);
        Assert.Equal(TimeSpan.FromDays(1), Create(int.MaxValue).Delay);
    }

    [Fact]
    public async Task A_trim_closes_unused_archives_and_idle_database_connections()
    {
        using var temp = new TempFolder();
        var path = Path.Combine(temp.Path, "book.cbz");
        await File.WriteAllBytesAsync(path, TestEpub.Zip([("001.jpg", [1, 2, 3]), ("002.jpg", [4, 5, 6])]), Ct);
        var file = new FileInfo(path);
        using (await _archives.AcquireAsync(path, file.Length, file.LastWriteTimeUtc, null, Ct))
        {
        }
        Assert.Equal(1, _archives.Count);

        // three read connections open at the same time; afterwards one stays pooled
        await ReadConcurrentlyAsync(3);

        var trimmer = Create();
        await trimmer.TrimAsync(Ct);
        Assert.Equal(0, _archives.Count);
        // the second release finds only the one connection that is kept
        Assert.Equal(0, await _db.Database.ReleaseMemoryAsync(Ct));
        // the database still works
        Assert.Empty(await _db.Libraries.ListAsync(StripWolf.Server.Domain.LibraryAccess.All, Ct));
    }

    [Fact]
    public async Task Releasing_database_memory_keeps_one_reader_and_closes_the_rest()
    {
        await ReadConcurrentlyAsync(3);
        Assert.Equal(2, await _db.Database.ReleaseMemoryAsync(Ct));
        Assert.Equal(0, await _db.Database.ReleaseMemoryAsync(Ct));
    }

    /// <summary>Runs <paramref name="count"/> reads that overlap, so the database opens that many read connections</summary>
    private async Task ReadConcurrentlyAsync(int count)
    {
        using var entered = new CountdownEvent(count);
        using var gate = new ManualResetEventSlim();
        var readers = Enumerable.Range(0, count).Select(_ => Task.Run(() => _db.Database.ReadAsync(_ =>
        {
            entered.Signal();
            gate.Wait(Ct);
            return 0;
        }, Ct), Ct)).ToList();
        entered.Wait(Ct);
        gate.Set();
        await Task.WhenAll(readers);
    }

    [Fact]
    public void Native_heap_trimming_is_available_on_linux_with_glibc_and_harmless_elsewhere()
    {
        if (OperatingSystem.IsLinux() && File.Exists("/lib/x86_64-linux-gnu/libc.so.6"))
        {
            Assert.True(NativeHeap.CanTrim);
        }
        // never throws, whatever the platform
        _ = NativeHeap.Trim();
    }
}
