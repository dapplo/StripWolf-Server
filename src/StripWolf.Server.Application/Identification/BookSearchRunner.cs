namespace StripWolf.Server.Application.Identification;

/// <summary>
/// Runs a search over the books of a library (the barcode search, the OCR) the polite way, several books at the same time
/// (<see cref="IdentificationWorkers"/>): before every book it waits while conversions run, gives way as soon as other work is
/// queued, and pauses while someone reads. While someone reads the books are searched one at a time, each after a pause of at most
/// <see cref="MaxReaderPause"/>, whatever the number of workers: the reading never stops the work for good.
/// </summary>
public sealed class BookSearchRunner(ConversionService conversions, TaskQueue queue, ServerActivity activity, TimeProvider clock)
{
    /// <summary>The longest pause before one book while someone reads</summary>
    public static readonly TimeSpan MaxReaderPause = TimeSpan.FromSeconds(10);

    /// <summary>How often a run waiting for conversions checks the queues</summary>
    private static readonly TimeSpan ConversionPoll = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Searches <paramref name="books"/> in their order with <paramref name="workers"/> books at the same time; <paramref name="search"/>
    /// gets the worker (0 to <paramref name="workers"/> - 1, each searching one book at a time) and the book. False when the run
    /// stopped early because other work is queued or <paramref name="workersNow"/> no longer gives <paramref name="workers"/> (the
    /// setting changed): the books begun are finished, the caller queues its task again. An exception of a search stops the run
    /// (the other workers finish their book) and is thrown again.
    /// </summary>
    /// <param name="self">The search as a task, for <see cref="TaskQueue.HasWaitingAhead"/></param>
    /// <param name="ahead">
    /// Called with the book a worker will most likely search next when it starts on one (the book as many places further as there are
    /// workers), for reading it ahead (<see cref="BookReadAhead"/>); it must return at once
    /// </param>
    public Task<bool> RunAsync(ServerTask self, IReadOnlyList<string> books, int workers, Func<int> workersNow,
        Func<int, string, CancellationToken, Task> search, CancellationToken cancellationToken, Action<string>? ahead = null) =>
        RunAsync(self, new BookList(books), workers, workersNow, search, cancellationToken, ahead);

    /// <summary>
    /// As the search of a list, with the books taken from <paramref name="books"/>, whose order may change while the search runs
    /// (<see cref="EvidenceOrder"/>)
    /// </summary>
    public async Task<bool> RunAsync(ServerTask self, IBookQueue books, int workers, Func<int> workersNow,
        Func<int, string, CancellationToken, Task> search, CancellationToken cancellationToken, Action<string>? ahead = null)
    {
        // no more workers than books (the number asked for is what a changed setting is compared with)
        var count = Math.Clamp(workers, 1, Math.Max(1, books.Count));
        var stopped = 0;
        // while someone reads: one book at a time, the others wait their turn here
        using var readerTurn = new SemaphoreSlim(1, 1);

        // the next book of the list, null when all are taken
        string? Take()
        {
            var book = books.Take();
            // the other workers take the books before it
            if (book is not null && ahead is not null && books.Peek(count - 1) is { } later)
            {
                ahead(later);
            }
            return book;
        }

        async Task WorkAsync(int worker)
        {
            // off the caller's thread, so the workers start side by side
            await Task.Yield();
            try
            {
                while (Volatile.Read(ref stopped) == 0)
                {
                    if (queue.HasWaitingAhead(self) || workersNow() != workers || !await WaitForConversionsAsync(self, cancellationToken))
                    {
                        Volatile.Write(ref stopped, 1);
                        return;
                    }
                    if (!activity.IsInteractive)
                    {
                        if (Take() is { } book)
                        {
                            await search(worker, book, cancellationToken);
                            continue;
                        }
                        return;
                    }
                    await readerTurn.WaitAsync(cancellationToken);
                    try
                    {
                        if (Volatile.Read(ref stopped) != 0)
                        {
                            return;
                        }
                        if (!await WaitForReadersAsync(self, cancellationToken))
                        {
                            Volatile.Write(ref stopped, 1);
                            return;
                        }
                        if (Take() is { } book)
                        {
                            await search(worker, book, cancellationToken);
                            continue;
                        }
                        return;
                    }
                    finally
                    {
                        readerTurn.Release();
                    }
                }
            }
            catch
            {
                // the others finish their book and stop
                Volatile.Write(ref stopped, 2);
                throw;
            }
        }

        var tasks = new Task[count];
        for (var worker = 0; worker < count; worker++)
        {
            tasks[worker] = WorkAsync(worker);
        }
        await Task.WhenAll(tasks);
        return Volatile.Read(ref stopped) == 0;
    }

    /// <summary>Waits while conversions run or wait (not while they are paused for disk space); false when another task was queued meanwhile (the run gives way)</summary>
    public async Task<bool> WaitForConversionsAsync(ServerTask self, CancellationToken cancellationToken)
    {
        while (conversions.Busy)
        {
            if (queue.HasWaitingAhead(self))
            {
                return false;
            }
            await Task.Delay(ConversionPoll, clock, cancellationToken);
        }
        return true;
    }

    /// <summary>
    /// Pauses while someone reads (read requests in the last <c>InteractiveQuietMilliseconds</c>), at most <see cref="MaxReaderPause"/>;
    /// false when another task was queued meanwhile (the run gives way)
    /// </summary>
    private async Task<bool> WaitForReadersAsync(ServerTask self, CancellationToken cancellationToken)
    {
        var start = clock.GetTimestamp();
        while (activity.IsInteractive && clock.GetElapsedTime(start) < MaxReaderPause)
        {
            if (queue.HasWaitingAhead(self))
            {
                return false;
            }
            var wait = activity.InteractiveRemaining;
            await Task.Delay(wait < TimeSpan.FromMilliseconds(50) ? TimeSpan.FromMilliseconds(50) : wait > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait,
                clock, cancellationToken);
        }
        return !queue.HasWaitingAhead(self);
    }
}
