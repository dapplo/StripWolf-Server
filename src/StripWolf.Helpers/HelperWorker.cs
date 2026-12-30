using System.Collections.Concurrent;
using System.Threading.Channels;

namespace StripWolf.Helpers;

/// <summary>What a helper did so far</summary>
/// <param name="Books">Books searched</param>
/// <param name="Codes">Of those, books an ISBN or another code was read in</param>
/// <param name="LeftToServer">Books given back because they can only be read on the server</param>
/// <param name="Reading">The pages read</param>
/// <param name="Time">How long the searches took, added up (several run at the same time)</param>
/// <param name="Holding">Books it works on or has waiting</param>
/// <param name="Last">The books searched last, the latest first</param>
public sealed record HelperProgress(int Books, int Codes, int LeftToServer, HelperReading Reading, TimeSpan Time, int Holding, IReadOnlyList<HelperSearched> Last)
{
    /// <summary>Nothing yet</summary>
    public static HelperProgress None { get; } = new(0, 0, 0, HelperReading.None, TimeSpan.Zero, 0, []);

    /// <summary>The books shown of those searched last</summary>
    public const int Shown = 5;

    /// <summary>What two runs did, <paramref name="later"/> being the one that may still work</summary>
    public HelperProgress Then(HelperProgress later) => new(Books + later.Books, Codes + later.Codes, LeftToServer + later.LeftToServer, Reading + later.Reading,
        Time + later.Time, later.Holding, [.. later.Last.Concat(Last).Take(Shown)]);
}

/// <summary>A book a helper searched</summary>
/// <param name="File">Its file name</param>
/// <param name="Code">The code read in it, null when there is none</param>
public sealed record HelperSearched(string File, string? Code);

/// <summary>A book being searched now</summary>
/// <param name="File">Its file name</param>
/// <param name="LibraryId">Its library</param>
/// <param name="Step">What is done with it</param>
/// <param name="Time">How long it has been searched</param>
public sealed record HelperSearching(string File, string LibraryId, HelperStep Step, TimeSpan Time);

/// <summary>What a helper does at this moment</summary>
/// <param name="Searches">The searches running side by side, each always in the same place; null: one without a book</param>
/// <param name="Waiting">What the server has waiting, null when it did not say</param>
public sealed record HelperNow(IReadOnlyList<HelperSearching?> Searches, IReadOnlyList<HelperWaiting>? Waiting)
{
    public static HelperNow Nothing { get; } = new([], null);
}

/// <summary>What a helper is doing, for the lines it writes to its window</summary>
public enum HelperPhase
{
    Connecting,
    Working,
    Waiting,
    ServerPaused,
    Unreachable,

    /// <summary>The server takes no results from this helper: their versions differ (<see cref="HelperWorker.Fit"/> says which is older)</summary>
    OtherVersion,

    /// <summary>The program does not help from the network it is in now (<see cref="IHelperProgram.MayHelpAsync"/>)</summary>
    NotAllowedHere,

    /// <summary>The server converts books to CBZ first and hands out none until that is done</summary>
    ServerConverting,
}

/// <summary>
/// The work of a helper (docs/helpers.md): keeps a few books waiting, searches several at the same time
/// (<see cref="IHelperProgram.SearchesAtOnce"/>, as the server does) and reports the results. A lost connection stops nothing: the books at
/// hand are finished and their results kept until the server answers again.
/// </summary>
public sealed class HelperWorker(IHelperServer server, IHelperProgram program, TimeProvider clock)
{
    /// <summary>How long a helper with another version waits before it asks again (one of the two may have been updated)</summary>
    public static readonly TimeSpan VersionWait = TimeSpan.FromMinutes(10);

    /// <summary>The first and the longest wait after a request that failed</summary>
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LastRetry = TimeSpan.FromMinutes(1);

    /// <summary>Results are sent at the latest after this time, so the server shows and uses them soon</summary>
    private static readonly TimeSpan SendResults = TimeSpan.FromSeconds(10);

    /// <summary>The models are unloaded when no book came for this long</summary>
    private static readonly TimeSpan UnloadAfter = TimeSpan.FromMinutes(1);

    private readonly HelperSearch _search = new(server, program, clock);
    private readonly HelperVersions _versions = HelperVersions.Of(program.BarcodeVersion);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _holding = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, HelperLibraryFacts> _libraries = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<HelperResult> _results = new();
    private readonly SemaphoreSlim _wake = new(0);
    private int _waiting, _books, _codes, _left, _fit, _detectionSide = ITextReader.MaxDetectionSide;

    // guarded by _done
    private readonly Lock _done = new();
    private readonly LinkedList<HelperSearched> _last = [];

    /// <summary>One of the searches running side by side</summary>
    private sealed class Place
    {
        /// <summary>The book in it, replaced as a whole</summary>
        public Searching? Book;
    }

    private sealed record Searching(string File, string LibraryId, HelperStep Step, long Started);

    private Place[] _searching = [];
    private HelperWaiting[]? _toDo;
    private HelperReading _reading;
    private TimeSpan _time;

    /// <summary>What was done so far</summary>
    public HelperProgress Progress
    {
        get
        {
            lock (_done)
            {
                return new(Volatile.Read(ref _books), Volatile.Read(ref _codes), Volatile.Read(ref _left), _reading, _time, _holding.Count, [.. _last]);
            }
        }
    }

    /// <summary>What it does at this moment</summary>
    public HelperNow Now => new([.. _searching.Select(place => Volatile.Read(ref place.Book) is { } book
        ? new HelperSearching(book.File, book.LibraryId, book.Step, clock.GetElapsedTime(book.Started)) : null)], Volatile.Read(ref _toDo));

    /// <summary>Whether the versions of this program and the server fit, as of the last answer</summary>
    public HelperFit Fit => (HelperFit)Volatile.Read(ref _fit);

    /// <summary>Raised when the phase changes, with a text for people for the ones that need one</summary>
    public event Action<HelperPhase, string?>? PhaseChanged;

    /// <summary>
    /// Works until <paramref name="cancellationToken"/> is cancelled: then the books at hand go back to the server and the results
    /// not sent yet are.
    /// </summary>
    /// <exception cref="HelperServerException">The server does not know this helper any more, or never had helpers.</exception>
    public async Task RunAsync(HelperConnection connection, HelperFolderMap folders, CancellationToken cancellationToken)
    {
        var canReadText = program.CanReadText;
        var count = Math.Clamp(program.SearchesAtOnce, 1, SearchSpeeds.MaxBooks);
        program.LogDetail($"Searching {count} books at the same time, text recognition: {canReadText}");
        // a second run (paired again) starts without the books of the first
        Volatile.Write(ref _waiting, 0);
        _searching = [.. Enumerable.Range(0, count).Select(_ => new Place())];
        var books = Channel.CreateUnbounded<HelperBook>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var searchers = _searching.Select(place => Task.Run(() => SearchAsync(connection, folders, place, books.Reader, stop.Token), CancellationToken.None)).ToArray();
        try
        {
            await TalkAsync(connection, books.Writer, count, canReadText, cancellationToken);
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(searchers);
            foreach (var held in _holding.Values)
            {
                held.Dispose();
            }
            _holding.Clear();
        }
        await SayGoodbyeAsync(connection, canReadText);
    }

    /// <summary>The conversation: one request after the other, whenever there is something to say</summary>
    private async Task TalkAsync(HelperConnection connection, ChannelWriter<HelperBook> books, int searchers, bool canReadText, CancellationToken cancellationToken)
    {
        // enough waiting books to go on while a request is under way, few enough to be done soon by others when this computer stops
        var ahead = Math.Clamp(searchers * 2, 4, HelperProtocol.MaxBooks);
        var retry = FirstRetry;
        long talked = clock.GetTimestamp(), nextAsk = talked;
        var first = true;
        PhaseChanged?.Invoke(HelperPhase.Connecting, null);
        var phase = HelperPhase.Connecting;
        void Enter(HelperPhase next, string? text = null)
        {
            if (next != phase)
            {
                phase = next;
                PhaseChanged?.Invoke(next, text);
            }
        }
        while (!cancellationToken.IsCancellationRequested)
        {
            var hungry = Volatile.Read(ref _waiting) <= ahead / 2 && clock.GetTimestamp() >= nextAsk;
            var since = clock.GetElapsedTime(talked);
            // the last books are done: nothing more comes to send along
            var finished = _holding.IsEmpty && !_results.IsEmpty;
            if (!first && !hungry && !finished && since < HelperProtocol.Report && (_results.IsEmpty || since < SendResults))
            {
                // a finished book wakes it, so does the time
                var wait = _results.IsEmpty ? HelperProtocol.Report - since : SendResults - since;
                if (nextAsk > clock.GetTimestamp())
                {
                    var ask = clock.GetElapsedTime(clock.GetTimestamp(), nextAsk);
                    wait = ask < wait ? ask : wait;
                }
                try
                {
                    await WaitAsync(wait, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                continue;
            }
            first = false;
            var request = Request(canReadText, hungry ? ahead - Volatile.Read(ref _waiting) : 0);
            HelperWorkAnswer answer;
            try
            {
                answer = await server.WorkAsync(connection, request, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (HelperServerException exception) when (exception.Problem == HelperServerProblem.Unreachable)
            {
                Enter(HelperPhase.Unreachable, exception.Message);
                await PauseAsync(retry, cancellationToken);
                retry = retry * 2 < LastRetry ? retry * 2 : LastRetry;
                continue;
            }
            retry = FirstRetry;
            talked = clock.GetTimestamp();
            for (var sent = 0; sent < request.Results!.Length; sent++)
            {
                _results.TryDequeue(out _);
            }
            Volatile.Write(ref _fit, (int)(answer.Refused is null ? HelperFit.Same : _versions.Fits(answer.Versions)));
            if (answer.Refused is not null)
            {
                GiveUp(_holding.Keys);
                Enter(HelperPhase.OtherVersion, answer.Program);
                await PauseAsync(VersionWait, cancellationToken);
                continue;
            }
            GiveUp(answer.Taken);
            Volatile.Write(ref _toDo, answer.Waiting ?? _toDo);
            foreach (var library in answer.Libraries)
            {
                _libraries[library.Id] = new HelperLibraryFacts(library);
                Volatile.Write(ref _detectionSide, library.DetectionSide);
            }
            foreach (var book in answer.Books)
            {
                if (_holding.TryAdd(book.Id, new CancellationTokenSource()))
                {
                    Interlocked.Increment(ref _waiting);
                    await books.WriteAsync(book, cancellationToken);
                }
            }
            nextAsk = clock.GetTimestamp() + (long)(Math.Clamp(answer.WaitSeconds, 0, 3600) * (double)clock.TimestampFrequency);
            Enter(!_holding.IsEmpty ? HelperPhase.Working : answer.Paused ? HelperPhase.ServerPaused
                : answer.Converting ? HelperPhase.ServerConverting : HelperPhase.Waiting);
        }
    }

    private HelperWorkRequest Request(bool canReadText, int wanted)
    {
        // the books held first: one that is finished in between is then in both, never in neither (the server would take it back)
        string[] holding = [.. _holding.Keys];
        return new(_versions, program.Version, canReadText, wanted, holding, [.. _libraries.Keys], [.. _results]);
    }

    /// <summary>The last request: the results not sent yet, and no book held any more</summary>
    private async Task SayGoodbyeAsync(HelperConnection connection, bool canReadText)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3), clock);
        try
        {
            await server.WorkAsync(connection, Request(canReadText, 0), limit.Token);
        }
        catch (Exception exception) when (exception is HelperServerException or OperationCanceledException)
        {
            // the server takes the books back by itself after a while
            program.LogDetail($"The server was not told that the helper stops: {exception.Message}");
        }
    }

    /// <summary>Books that are the helper's no more: their searches stop</summary>
    private void GiveUp(IEnumerable<string> bookIds)
    {
        foreach (var bookId in bookIds)
        {
            if (_holding.TryRemove(bookId, out var held))
            {
                held.Cancel();
            }
        }
    }

    /// <summary>One of the searches running side by side, with models and a page buffer of its own</summary>
    private async Task SearchAsync(HelperConnection connection, HelperFolderMap folders, Place place, ChannelReader<HelperBook> books, CancellationToken cancellationToken)
    {
        ITextReader? reader = null;
        var side = 0;
        byte[]? pixels = null;
        byte[] Buffer(int length) => pixels is not null && pixels.Length >= length ? pixels : pixels = new byte[length];
        async Task<ITextReader> ReaderAsync()
        {
            var wanted = Volatile.Read(ref _detectionSide);
            if (reader is not null && side != wanted)
            {
                reader.Dispose();
                reader = null;
            }
            if (reader is null)
            {
                // read as the server would
                side = wanted;
                reader = await program.LoadTextReaderAsync(side, cancellationToken);
            }
            return reader;
        }
        try
        {
            while (true)
            {
                var next = books.ReadAsync(cancellationToken).AsTask();
                if (reader is not null && await Task.WhenAny(next, Task.Delay(UnloadAfter, clock, cancellationToken)) != next)
                {
                    reader.Dispose();
                    (reader, pixels) = (null, null);
                    program.ReleaseMemory();
                }
                var book = await next;
                Interlocked.Decrement(ref _waiting);
                if (_holding.TryGetValue(book.Id, out var held))
                {
                    await SearchAsync(connection, folders, place, book, held, ReaderAsync, Buffer, cancellationToken);
                }
                _wake.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // the helper stops
        }
        finally
        {
            reader?.Dispose();
        }
    }

    private async Task SearchAsync(HelperConnection connection, HelperFolderMap folders, Place place, HelperBook book, CancellationTokenSource held,
        Func<Task<ITextReader>> reader, Func<int, byte[]> buffer, CancellationToken cancellationToken)
    {
        var searching = new Searching(HelperFolderMap.FileName(book.File.Path), book.LibraryId, HelperStep.Reading, clock.GetTimestamp());
        Volatile.Write(ref place.Book, searching);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, held.Token);
        try
        {
            var (result, reading) = await _search.SearchAsync(connection, folders, book, _libraries.GetValueOrDefault(book.LibraryId) ?? HelperLibraryFacts.None,
                reader, buffer, step => Volatile.Write(ref place.Book, searching with { Step = step }), both.Token);
            lock (_done)
            {
                _reading += reading;
                _time += clock.GetElapsedTime(searching.Started);
            }
            if (result is null)
            {
                // not held any more and without a result: the next request gives it back
                _holding.TryRemove(book.Id, out _);
                return;
            }
            _results.Enqueue(result);
            if (result.Unreadable)
            {
                Interlocked.Increment(ref _left);
            }
            else
            {
                Interlocked.Increment(ref _books);
                var code = result.Barcode?.Code ?? result.Text?.Isbn ?? result.Text?.Code;
                if (code is not null)
                {
                    Interlocked.Increment(ref _codes);
                }
                lock (_done)
                {
                    _last.AddFirst(new HelperSearched(searching.File, code));
                    if (_last.Count > HelperProgress.Shown)
                    {
                        _last.RemoveLast();
                    }
                }
            }
            _holding.TryRemove(book.Id, out _);
        }
        catch (OperationCanceledException) when (both.IsCancellationRequested)
        {
            // the server gave the book to someone else, or the helper stops
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // models that do not load, no memory left: the server searches the book itself
            program.LogWarning($"A book could not be searched here, the server does it: {exception.Message}");
            _results.Enqueue(new HelperResult(book.Id, Unreadable: true));
            _holding.TryRemove(book.Id, out _);
            Interlocked.Increment(ref _left);
        }
        finally
        {
            Volatile.Write(ref place.Book, null);
        }
    }

    /// <summary>Waits until a book is finished, at most <paramref name="time"/></summary>
    private async Task WaitAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var finished = _wake.WaitAsync(limit.Token);
        await Task.WhenAny(finished, Task.Delay(time > TimeSpan.Zero ? time : TimeSpan.Zero, clock, limit.Token));
        await limit.CancelAsync();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task PauseAsync(TimeSpan time, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(time, clock, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // the loop sees it
        }
    }
}
