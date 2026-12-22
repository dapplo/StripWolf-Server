using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Application.Identification;

namespace StripWolf.Server.Tests.Core;

public class ReadAheadRunTests
{
    /// <summary>A run over books whose files are "/books/{id}", recording what it read ahead and dropped</summary>
    private sealed class Recorder
    {
        private readonly Lock _lock = new();
        public readonly List<string> ReadAhead = [];
        public readonly List<string> Forgotten = [];
        public bool Enabled = true;
        public TaskCompletionSource? Resolving;

        public ReadAheadRun Run(int limit) => new(async id =>
            {
                if (Resolving is { } gate)
                {
                    await gate.Task;
                }
                return id == "gone" ? null : "/books/" + id;
            },
            path => { lock (_lock) { ReadAhead.Add(path); } },
            path => { lock (_lock) { Forgotten.Add(path); } },
            () => Enabled, limit, NullLogger.Instance);

        public List<string> ForgottenNow() { lock (_lock) { return [.. Forgotten]; } }
    }

    /// <summary>
    /// Waits for the files dropped from the cache: a book whose search ends while its read-ahead is still finishing is dropped by the
    /// read-ahead itself, a moment later
    /// </summary>
    private static async Task AssertForgottenAsync(Recorder recorder, params string[] paths)
    {
        await WaitForAsync(() => recorder.ForgottenNow().Count >= paths.Length);
        Assert.Equal(paths, recorder.ForgottenNow().Order());
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
        Assert.True(condition());
    }

    [Fact]
    public async Task A_book_read_ahead_leaves_the_cache_when_its_search_is_done()
    {
        var recorder = new Recorder();
        using var run = recorder.Run(limit: 4);
        run.Next("a");
        await WaitForAsync(() => recorder.ReadAhead.Count == 1);

        run.Done("a");

        await AssertForgottenAsync(recorder, "/books/a");
        Assert.Equal(0, run.Count);
    }

    [Fact]
    public async Task A_book_never_searched_leaves_the_cache_when_the_run_ends()
    {
        var recorder = new Recorder();
        var run = recorder.Run(limit: 4);
        run.Next("a");
        run.Next("b");
        await WaitForAsync(() => recorder.ReadAhead.Count == 2);
        run.Done("a");

        run.Dispose();

        await AssertForgottenAsync(recorder, "/books/a", "/books/b");
        run.Next("c");
        Assert.Equal(0, run.Count);
    }

    [Fact]
    public async Task Books_pushed_back_beyond_the_limit_leave_the_cache_oldest_first()
    {
        var recorder = new Recorder();
        using var run = recorder.Run(limit: 2);
        run.Next("a");
        await WaitForAsync(() => recorder.ReadAhead.Count == 1);
        run.Next("b");
        await WaitForAsync(() => recorder.ReadAhead.Count == 2);

        run.Next("c");

        await AssertForgottenAsync(recorder, "/books/a");
        Assert.Equal(2, run.Count);
    }

    [Fact]
    public async Task A_search_done_before_its_read_ahead_started_still_drops_the_file()
    {
        var recorder = new Recorder { Resolving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var run = recorder.Run(limit: 4);
        run.Next("a");
        run.Done("a");
        Assert.Empty(recorder.ForgottenNow());

        recorder.Resolving.SetResult();

        await AssertForgottenAsync(recorder, "/books/a");
        Assert.Equal(["/books/a"], recorder.ReadAhead);
    }

    [Fact]
    public void Nothing_is_read_ahead_while_the_setting_is_off_and_unknown_books_are_no_error()
    {
        var recorder = new Recorder { Enabled = false };
        using var run = recorder.Run(limit: 4);
        run.Next("a");
        run.Done("a");
        run.Done("never");

        Assert.Equal(0, run.Count);
        Assert.Empty(recorder.ReadAhead);
        Assert.Empty(recorder.ForgottenNow());
    }

    [Fact]
    public async Task A_book_without_a_file_is_forgotten()
    {
        var recorder = new Recorder();
        using var run = recorder.Run(limit: 4);
        run.Next("gone");
        await WaitForAsync(() => run.Count == 0);
        Assert.Empty(recorder.ReadAhead);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(3, 6)]
    public void The_limit_is_twice_the_workers(int workers, int limit) => Assert.Equal(limit, ReadAheadRun.LimitFor(workers));
}
