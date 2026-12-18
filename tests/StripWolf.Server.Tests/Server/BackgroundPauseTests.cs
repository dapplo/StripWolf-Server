using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>An admin pauses and resumes the scans, imports and conversions (<c>POST tasks/pause</c>, <c>POST tasks/resume</c>)</summary>
public sealed class BackgroundPauseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class MemorySettings : IServerSettingRepository
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

        public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult(Values.GetValueOrDefault(name));

        public Task SetAsync(string name, string? value, CancellationToken cancellationToken = default)
        {
            if (value is null)
            {
                Values.Remove(name);
            }
            else
            {
                Values[name] = value;
            }
            return Task.CompletedTask;
        }
    }

    private static BackgroundPause NewPause(MemorySettings settings) => new(settings, TimeProvider.System, NullLogger<BackgroundPause>.Instance);

    [Fact]
    public async Task A_task_shows_paused_only_while_the_pause_holds_it()
    {
        var pause = NewPause(new MemorySettings());
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance, pause);
        queue.Enqueue(new LookupIsbnTask("en"));
        var lookup = await queue.DequeueNetworkAsync(Ct);
        await pause.PauseAsync(Ct);
        // still working on its current book: running, not held yet
        Assert.Equal([new BackgroundTaskInfo("LookupIsbn", "en", true, false)], queue.Describe());

        Task waiting;
        using (pause.Track(lookup))
        {
            // as a worker lane does: the wait of its flow (here or deep inside the task) holds the task
            waiting = Task.Run(async () =>
            {
                await pause.WaitAsync(Ct);
                await pause.WaitAsync(Ct);
            }, Ct);
        }
        await WaitUntilAsync(() => pause.IsHolding(lookup));
        Assert.Equal([new BackgroundTaskInfo("LookupIsbn", "en", true, true)], queue.Describe());
        Assert.False(pause.IsHolding(new LookupIsbnTask("en")));

        await pause.ResumeAsync(Ct);
        await waiting;
        Assert.False(pause.IsHolding(lookup));
        Assert.Equal([new BackgroundTaskInfo("LookupIsbn", "en", true, false)], queue.Describe());
        queue.Done(lookup);
    }

    [Fact]
    public async Task What_a_person_asked_for_runs_through_a_pause_even_deep_inside()
    {
        var pause = NewPause(new MemorySettings());
        await pause.PauseAsync(Ct);
        var asked = new AnalyzeSeriesTask("lib", "s1", Asked: true);
        using (pause.Track(asked, exempt: true))
        {
            // the quick lane's flow: no wait holds it, not the lane's nor one deep inside the task (a series analysis' turns)
            await Task.Run(async () => await pause.WaitAsync(Ct), Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
            Assert.False(pause.HoldsThisFlow);
            Assert.False(pause.IsHolding(asked));
        }
        // outside it the pause holds again
        Assert.True(pause.HoldsThisFlow);
        Assert.False(pause.WaitAsync(Ct).AsTask().IsCompleted);
        await pause.ResumeAsync(Ct);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10, Ct);
        }
        Assert.True(condition());
    }

    [Fact]
    public async Task Waiting_ends_with_the_resume_and_the_pause_is_saved()
    {
        var settings = new MemorySettings();
        var pause = NewPause(settings);
        await pause.WaitAsync(Ct);
        Assert.False(pause.IsPaused);

        var since = await pause.PauseAsync(Ct);
        Assert.Equal(since, await pause.PauseAsync(Ct));
        Assert.True(settings.Values.ContainsKey(BackgroundPause.SettingName));
        var waiting = pause.WaitAsync(Ct).AsTask();
        await Task.Delay(100, Ct);
        Assert.False(waiting.IsCompleted);

        // a new process reads the saved pause
        var restarted = NewPause(settings);
        await restarted.LoadAsync(Ct);
        Assert.Equal(since, restarted.PausedSince);

        await pause.ResumeAsync(Ct);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Null(pause.PausedSince);
        Assert.Empty(settings.Values);
    }

    [Fact]
    public async Task A_paused_throttle_starts_no_turn()
    {
        var pause = NewPause(new MemorySettings());
        var activity = new ServerActivity(new StripWolfOptions(), TimeProvider.System);
        var throttle = new BackgroundThrottle(activity, TimeProvider.System, 2, pause);
        await pause.PauseAsync(Ct);
        var turn = throttle.EnterAsync(Ct).AsTask();
        await Task.Delay(100, Ct);
        Assert.False(turn.IsCompleted);
        await pause.ResumeAsync(Ct);
        (await turn.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Dispose();
    }

    [Fact]
    public async Task Lowest_tasks_give_way_while_paused()
    {
        var pause = NewPause(new MemorySettings());
        var queue = new TaskQueue(NullLogger<TaskQueue>.Instance, pause);
        Assert.False(queue.HasWaitingAbove);
        Assert.False(queue.IsPaused);
        await pause.PauseAsync(Ct);
        Assert.True(queue.HasWaitingAbove);
        // the catalogue lookups on the network lane stop too
        Assert.True(queue.IsPaused);
        Assert.True(queue.HasWaitingAhead(new ReadBarcodesTask("a")));
    }

    [Fact]
    public async Task A_paused_server_scans_nothing_until_resumed_even_after_a_restart()
    {
        var server = new TestServer();
        try
        {
            string key;
            string libraryId;
            using (var client = server.WithApiKey(key = await UploadServer.ClaimAndKeyAsync(server)))
            {
                var created = await TestServer.JsonAsync(await client.PostAsJsonAsync("/api/stripwolf/v1/admin/libraries", new { name = "Comics", root = server.LibraryPath }, Ct));
                libraryId = created["id"]!.GetValue<string>();
                await server.WaitForIdleAsync();

                using (var paused = await client.PostAsync("/api/stripwolf/v1/admin/tasks/pause", null, Ct))
                {
                    Assert.Equal(HttpStatusCode.NoContent, paused.StatusCode);
                }
                var progress = await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct));
                Assert.NotNull(progress["backgroundPausedSince"]);

                WriteBooks(Path.Combine(server.LibraryPath, "Series"), 3);
                (await client.PostAsync($"/api/stripwolf/v1/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
                await Task.Delay(500, Ct);
                Assert.Equal(0, await BookCountAsync(client));
                progress = await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct));
                Assert.True(progress["tasksPending"]!.GetValue<int>() >= 1);
            }

            // the pause and the waiting scan survive the restart
            server = await server.RestartAsync();
            using var restarted = server.WithApiKey(key);
            var after = await TestServer.JsonAsync(await restarted.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct));
            Assert.NotNull(after["backgroundPausedSince"]);
            var conversions = await TestServer.JsonAsync(await restarted.GetAsync("/api/stripwolf/v1/admin/conversions", Ct));
            Assert.NotNull(conversions["backgroundPausedSince"]);
            // the scan saved at the stop is queued again (the scheduler starts in the background) and waits
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((await TestServer.JsonAsync(await restarted.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct)))["tasksPending"]!.GetValue<int>() == 0)
            {
                Assert.True(DateTime.UtcNow < deadline, "the scan saved at the stop was not queued again");
                await Task.Delay(50, Ct);
            }
            await Task.Delay(300, Ct);
            Assert.Equal(0, await BookCountAsync(restarted));

            using (var resumed = await restarted.PostAsync("/api/stripwolf/v1/admin/tasks/resume", null, Ct))
            {
                Assert.Equal(HttpStatusCode.NoContent, resumed.StatusCode);
            }
            await server.WaitForIdleAsync();
            Assert.Equal(3, await BookCountAsync(restarted));
            after = await TestServer.JsonAsync(await restarted.GetAsync("/api/stripwolf/v1/admin/tasks/progress", Ct));
            Assert.Null(after["backgroundPausedSince"]);
        }
        finally
        {
            server.Dispose();
        }
    }

    private static async Task<int> BookCountAsync(HttpClient client) =>
        (await TestServer.JsonAsync(await client.GetAsync("/api/stripwolf/v1/books?unpaged=true", Ct)))["content"]!.AsArray().Count;

    private static void WriteBooks(string folder, int count)
    {
        Directory.CreateDirectory(folder);
        for (var number = 1; number <= count; number++)
        {
            CoreTestFiles.WriteZip(Path.Combine(folder, $"Book {number:00}.cbz"), [("001.jpg", CoreTestFiles.Jpeg(400, 600))]);
        }
    }
}
