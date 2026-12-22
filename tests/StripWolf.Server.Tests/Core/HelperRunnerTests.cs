using System.Collections.Concurrent;

namespace StripWolf.Server.Tests.Core;

/// <summary>The helper behind a page or a window (<see cref="HelperRunner"/>): which folders it takes, and that it works only where its program allows it</summary>
public class HelperRunnerTests
{
    private const string Root = "/comics";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Waits are a hundred times shorter</summary>
    private sealed class FastClock : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, Shorter(dueTime), Shorter(period));

        private static TimeSpan Shorter(TimeSpan time) => time == Timeout.InfiniteTimeSpan ? time : time / 100;
    }

    private sealed class Server : IHelperServer
    {
        public HelperFile[]? Samples { get; set; }

        public bool Off { get; set; }

        public ConcurrentQueue<HelperWorkRequest> Requests { get; } = new();

        public Task<HelperPairAnswer> PairAsync(string address, HelperPairRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(new HelperPairAnswer("1", "key", "Test", "1.0"));

        public Task<HelperFolders> FoldersAsync(HelperConnection connection, CancellationToken cancellationToken) => Off
            ? throw new HelperServerException(HelperServerProblem.Unreachable, "off")
            : Task.FromResult(new HelperFolders([new HelperFolder("Comics", Root) { Samples = Samples }]));

        public Task<HelperWorkAnswer> WorkAsync(HelperConnection connection, HelperWorkRequest request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(request);
            return Task.FromResult(new HelperWorkAnswer(null, request.Versions!, "1.0", [], [], [], 10));
        }

        public Task<Stream?> ReadPageAsync(HelperConnection connection, string bookId, int page, CancellationToken cancellationToken) => Task.FromResult<Stream?>(null);

        public Task LeaveAsync(HelperConnection connection, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class Program : ArchivePagesTests.Tools, IHelperProgram
    {
        public volatile bool May = true;

        public string Version => "test";

        public string Speed { get; set; } = SearchSpeeds.Quiet;

        public bool CanReadText => false;

        public int SearchesAtOnce => 1;

        public Task<bool> MayHelpAsync(HelperSettings settings, CancellationToken cancellationToken) => Task.FromResult(May);

        public Task<ITextReader> LoadTextReaderAsync(int detectionSide, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ISearchPages? Open(HelperBook book, string? file, string? converted, IReadOnlyCollection<int> wanted) => null;

        public void ReleaseMemory()
        {
        }

        public void LogWarning(string message, Exception? exception = null)
        {
        }
    }

    private sealed class Store : IHelperStore
    {
        public HelperSettings? Settings { get; set; }

        public HelperSettings? Load() => Settings;

        public void Save(HelperSettings settings) => Settings = settings;

        public void Delete() => Settings = null;
    }

    private static HelperFile Write(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, name);
        return new HelperFile($"{Root}/{name}", new FileInfo(path).Length, File.GetLastWriteTimeUtc(path));
    }

    private static async Task UntilAsync(Func<bool> reached)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!reached())
        {
            Assert.True(DateTime.UtcNow < deadline, "Not reached in time");
            await Task.Delay(10, Ct);
        }
    }

    [Fact]
    public async Task Only_a_folder_with_comics_of_the_server_is_taken()
    {
        using var right = new TempFolder();
        using var wrong = new TempFolder();
        var server = new Server { Samples = [Write(right.Path, "A 1.cbz"), new HelperFile($"{Root}/Gone.cbz", 5, DateTime.UtcNow)] };
        Write(wrong.Path, "B 1.cbz");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var runner = new HelperRunner(server, new Program(), new Store { Settings = new HelperSettings("http://nas", "key", []) }, new FastClock());
        var running = runner.RunAsync(stop.Token);
        await UntilAsync(() => runner.State.Step == HelperSetupStep.Folders);

        async Task<HelperPlace> SetAsync(string local) => Assert.Single(await runner.SetFoldersAsync([new HelperPlace("Comics", Root, local, true)], Ct));

        var refused = await SetAsync(wrong.Path);
        Assert.Equal((false, true), (refused.Found, refused.IsOther));
        Assert.Equal(HelperSetupStep.Folders, runner.State.Step);

        var missing = await SetAsync(Path.Combine(right.Path, "no"));
        Assert.Equal((false, false), (missing.Found, missing.IsOther));

        // one of the files is enough: the others may have changed since the scan
        var taken = await SetAsync(right.Path);
        Assert.Equal((true, false), (taken.Found, taken.IsOther));
        Assert.Equal(HelperSetupStep.Run, runner.State.Step);

        // a library without files, an older server and one that is off cannot tell
        foreach (var samples in new HelperFile[]?[] { [], null })
        {
            server.Samples = samples;
            Assert.True((await SetAsync(wrong.Path)).Found);
        }
        server.Off = true;
        Assert.True((await SetAsync(wrong.Path)).Found);

        await stop.CancelAsync();
        await running;
    }

    [Fact]
    public async Task It_works_only_while_its_program_allows_it()
    {
        var server = new Server();
        var program = new Program { May = false };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var runner = new HelperRunner(server, program, new Store { Settings = new HelperSettings("http://nas", "key", [new HelperFolderPair(Root, "")]) }, new FastClock());
        var running = runner.RunAsync(stop.Token);

        await UntilAsync(() => runner.State.Phase == HelperPhase.NotAllowedHere);
        Assert.Empty(server.Requests);

        program.May = true;
        await UntilAsync(() => runner.State.Phase == HelperPhase.Waiting && !server.Requests.IsEmpty);

        // carried away in the middle of it: nothing is asked any more
        program.May = false;
        await UntilAsync(() => runner.State.Phase == HelperPhase.NotAllowedHere);
        var asked = server.Requests.Count;
        await Task.Delay(500, Ct);
        Assert.Equal(asked, server.Requests.Count);

        // a change of mind counts at once
        program.May = true;
        await runner.RestartAsync(Ct);
        await UntilAsync(() => server.Requests.Count > asked);

        await stop.CancelAsync();
        await running;
    }
}
