using System.Diagnostics;
using System.Text.Json;

namespace StripWolf.Server.Application.IsbnLookup;

/// <summary>The outcome of looking up one book</summary>
/// <param name="Result">One of <see cref="IsbnLookupResults"/> (<c>APPLIED</c>, <c>NONE</c>, <c>FAILED</c>), or null when the book has no ISBN</param>
/// <param name="Fields">The fields that were filled (<see cref="IsbnLookupFields"/>)</param>
/// <param name="Sources">The catalogues that knew the ISBN</param>
/// <param name="FieldSources">The catalogue each filled field came from</param>
public sealed record BookLookupResult(string? Result, IReadOnlyList<string> Fields, IReadOnlyList<string> Sources, IReadOnlyDictionary<string, string>? FieldSources = null)
{
    /// <summary>The catalogues that could not be asked (why the result is PARTIAL or FAILED)</summary>
    public IReadOnlyList<UnavailableCatalogue> Unavailable { get; init; } = [];
}

/// <summary>What the catalogues know about an ISBN (<see cref="IsbnLookupService.DetailsAsync"/>)</summary>
/// <param name="Record">The merged record, or null when no catalogue knows the ISBN</param>
/// <param name="Links">The record's pages in the catalogues that know it</param>
/// <param name="FieldSources">The catalogue each value came from (<see cref="BookRecordMerge.Origins"/>)</param>
/// <param name="Unavailable">The catalogues that could not be asked</param>
public sealed record CatalogueDetails(string Isbn, BookRecord? Record, IReadOnlyList<WebLink> Links, IReadOnlyDictionary<string, string> FieldSources,
    IReadOnlyList<UnavailableCatalogue> Unavailable);

/// <summary>A catalogue that cannot be asked about an ISBN now</summary>
/// <param name="Reason"><see cref="RateLimited"/> or <see cref="Failed"/></param>
/// <param name="Problem">What went wrong, when known</param>
/// <param name="Until">When it may be asked again (rate limits)</param>
public sealed record UnavailableCatalogue(string Source, string Reason, string? Problem, DateTimeOffset? Until)
{
    public const string RateLimited = "RATE_LIMITED";
    public const string Failed = "FAILED";
}

/// <summary>
/// Fills empty book and series metadata from online catalogues by the book's ISBN (library option <c>lookupIsbnMetadata</c>,
/// docs/isbn-lookup.md). Runs as a <see cref="LookupIsbnTask"/> on the worker's network lane, one book at a time, beside the scans and
/// the barcode and OCR searches (it only waits for catalogues); it stops for an admin's pause. Every catalogue answer is cached per ISBN (<c>isbn_lookup</c>), so books sharing an ISBN and later
/// runs do not ask again; a book is recorded with its ISBN (<c>book_isbn_lookup</c>) and looked up again only when the ISBN changes,
/// after a failure (<see cref="IsbnLookupSettings.FailedRetryHours"/>) or, when no catalogue knew it, after
/// <see cref="IsbnLookupSettings.NotFoundRetryDays"/>.
/// </summary>
public sealed class IsbnLookupService(
    ILibraryRepository libraries,
    IIsbnLookupRepository lookups,
    IBookCatalogues catalogues,
    TaskQueue queue,
    PlannedTasks planned,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<IsbnLookupService> logger)
{
    private static readonly IReadOnlyDictionary<string, string> LinkLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [LookupSources.Dnb] = "Deutsche Nationalbibliothek",
        [LookupSources.Bnf] = "Bibliothèque nationale de France",
        [LookupSources.Kb] = "KB, nationale bibliotheek",
        [LookupSources.Loc] = "Library of Congress",
        [LookupSources.OpenLibrary] = "Open Library",
        [LookupSources.GoogleBooks] = "Google Books",
        [LookupSources.Metron] = "Metron",
    };

    private IsbnLookupSettings Settings => options.IsbnLookup;

    private DateTime RetryFailedBefore => clock.GetUtcNow().UtcDateTime - TimeSpan.FromHours(Math.Max(0, Settings.FailedRetryHours));

    private DateTime RetryNoneBefore => clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(Math.Max(0, Settings.NotFoundRetryDays));

    /// <summary>Books that need a lookup per library with the option on</summary>
    public Task<Dictionary<string, int>> CountPendingAsync(CancellationToken cancellationToken) =>
        lookups.CountPendingAsync(RetryFailedBefore, RetryNoneBefore, catalogues.LooksUpUpcs, cancellationToken);

    /// <summary>Whether a run would find books to look up now (<see cref="Scanning.UnfinishedWork"/>)</summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken) =>
        library is { LookupIsbnMetadata: true } && catalogues.InUse.Count > 0
        && (await lookups.ListPendingAsync(library.Id, RetryFailedBefore, RetryNoneBefore, catalogues.LooksUpUpcs, cancellationToken)).Count > 0;

    /// <summary>
    /// Looks up the library's books that need it. The books are grouped by their list of catalogues (an English UPC asks Metron, a
    /// Dutch ISBN the KB, a German one the DNB, ...) and the groups run side by side, each one book at a time: every catalogue still
    /// gets one request at a time at its own pace (the client's gate per catalogue), but a book for the KB no longer waits for
    /// Metron's 3.1 s. A group whose catalogues are all blocked stops and plans the lookup for the end of the first block; all groups
    /// stop (queuing the task again) when an admin pauses the background work.
    /// </summary>
    public async Task RunAsync(string libraryId, CancellationToken cancellationToken)
    {
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        if (library is not { LookupIsbnMetadata: true } || catalogues.InUse.Count == 0)
        {
            return;
        }
        var pending = await lookups.ListPendingAsync(libraryId, RetryFailedBefore, RetryNoneBefore, catalogues.LooksUpUpcs, cancellationToken);
        if (pending.Count == 0)
        {
            return;
        }
        if (PlanAfterBlocks(libraryId, catalogues.InUse))
        {
            // queued again by a search or a scan while every catalogue still waits: it was planned already, nothing to log
            return;
        }
        var groups = pending.GroupBy(book => string.Join(",", catalogues.SourcesFor(book.Code)), StringComparer.Ordinal).ToList();
        logger.LogInformation("Looking up the ISBNs of {Count} books of library {Library}, {Groups} catalogue lists side by side", pending.Count, library.Name, groups.Count);
        var watch = Stopwatch.StartNew();
        var counts = new LookupCounts();
        var paused = 0;
        try
        {
            await Task.WhenAll(groups.Select(group => RunGroupAsync(library, group.Key, group.Select(book => book.Id).ToList(), counts, () => paused == 1,
                () => Interlocked.Exchange(ref paused, 1) == 0, cancellationToken)));
        }
        finally
        {
            if (paused == 1)
            {
                logger.LogInformation("ISBN lookup of library {Library} paused after {Done} books: the background work is paused", library.Name, counts.Done);
                queue.GiveWay(new LookupIsbnTask(libraryId));
            }
            if (counts.Done > 0)
            {
                logger.LogInformation("Looked up the ISBNs of {Done} books of library {Library} in {Seconds:0.0} s: {Filled} got metadata, {Partial} partly (a catalogue could not be asked, tried again later), {Failed} failed; catalogues: {Catalogues}",
                    counts.Done, library.Name, watch.Elapsed.TotalSeconds, counts.Filled, counts.Partial, counts.Failed,
                    string.Join(", ", catalogues.Health().Where(h => h.Asked > 0).Select(h => $"{h.Source} {CatalogueStatus.Status(h)} ({h.Found} found, {h.NotFound} unknown, {h.Failed} failed, {h.RateLimited} rate-limited)")));
            }
        }
    }

    /// <summary>The books of one list of catalogues (<paramref name="sources"/>, comma separated), one at a time</summary>
    private async Task RunGroupAsync(Library library, string sources, List<string> bookIds, LookupCounts counts, Func<bool> stopped, Func<bool> pause,
        CancellationToken cancellationToken)
    {
        var list = sources.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var done = 0;
        foreach (var bookId in bookIds)
        {
            if (stopped())
            {
                return;
            }
            if (queue.IsPaused)
            {
                pause();
                return;
            }
            if (PlanAfterBlocks(library.Id, list))
            {
                logger.LogInformation("ISBN lookup of library {Library} via {Sources} stopped after {Done} books: every catalogue it asks wants us to slow down; it goes on at {At:u}",
                    library.Name, sources, done, planned.PlannedAt(new LookupIsbnTask(library.Id).Key));
                return;
            }
            var result = await LookupBookAsync(bookId, cancellationToken);
            done++;
            counts.Add(result);
        }
    }

    /// <summary>The results of a run, counted by its groups side by side</summary>
    private sealed class LookupCounts
    {
        private int _done, _filled, _failed, _partial;

        public int Done => Volatile.Read(ref _done);
        public int Filled => Volatile.Read(ref _filled);
        public int Failed => Volatile.Read(ref _failed);
        public int Partial => Volatile.Read(ref _partial);

        public void Add(BookLookupResult result)
        {
            Interlocked.Increment(ref _done);
            if (result.Fields.Count > 0)
            {
                Interlocked.Increment(ref _filled);
            }
            if (result.Result == IsbnLookupResults.Failed)
            {
                Interlocked.Increment(ref _failed);
            }
            else if (result.Result == IsbnLookupResults.Partial)
            {
                Interlocked.Increment(ref _partial);
            }
        }
    }

    /// <summary>Looks up one book now (also for a library without the option: an admin asked for it) and fills its empty fields</summary>
    public async Task<BookLookupResult> LookupBookAsync(string bookId, CancellationToken cancellationToken)
    {
        if (await lookups.GetIsbnAsync(bookId, catalogues.LooksUpUpcs, cancellationToken) is not { } book)
        {
            return new BookLookupResult(null, [], []);
        }
        var (isbn, name, libraryId) = book;
        var (records, failed) = await GatherAsync(isbn, cancellationToken);
        if (await lookups.GetIsbnChoiceAsync(bookId, cancellationToken) is { } choice && choice.Isbns[0] == isbn)
        {
            // the OCR read several ISBNs on the page (a digital album's print and PDF edition): the one the catalogues describe best,
            // and that fits the book, becomes its ISBN (docs/isbn-lookup.md, "Several ISBNs")
            (isbn, records, failed) = await ChooseAsync(bookId, choice, records, failed, cancellationToken);
        }
        var sources = records.Select(r => r.Source).ToList();
        if (failed && records.Count == 0)
        {
            // asked again later, when every catalogue can answer (what was found is cached meanwhile)
            await lookups.RecordAsync(bookId, isbn, IsbnLookupResults.Failed, cancellationToken);
            return new BookLookupResult(IsbnLookupResults.Failed, [], sources) { Unavailable = await UnavailableAsync(isbn, cancellationToken) };
        }
        if (BookRecordMerge.Merge(records) is not { } merged)
        {
            await lookups.RecordAsync(bookId, isbn, IsbnLookupResults.None, cancellationToken);
            return new BookLookupResult(IsbnLookupResults.None, [], []);
        }
        var input = new IsbnMetadataInput
        {
            Title = merged.Title,
            Series = merged.Series,
            Number = merged.Number,
            Publisher = merged.Publisher,
            ReleaseDate = merged.ReleaseDate,
            Summary = merged.Summary,
            Language = merged.Language,
            Authors = merged.Authors.Select(a => new Author(a.Name, a.Role)).ToList(),
            Links = Links(records),
            FieldSources = BookRecordMerge.Origins(records),
        };
        // the title the scanner made from a file name without a title of its own ("Drachenritter 01") may be replaced; a title
        // read from the file name ("Drachenritter 01 - Jaina") stays (docs/file-names.md)
        var library = await libraries.GetAsync(libraryId, LibraryAccess.All, cancellationToken);
        var parsed = BookNameParser.Parse(name, NamingRules.For(library?.NamingLanguages));
        // what the catalogues that answered knew is filled now; when another could not be asked, the book is tried again later
        // (PARTIAL), and that run fills what is still empty
        var bookResult = failed ? IsbnLookupResults.Partial : IsbnLookupResults.Applied;
        var fields = await lookups.ApplyAsync(bookId, isbn, input, parsed.Title is null ? parsed.CleanName : null, bookResult, cancellationToken);
        var unavailable = failed ? await UnavailableAsync(isbn, cancellationToken) : [];
        return fields is null ? new BookLookupResult(null, [], sources)
            : new BookLookupResult(bookResult, fields, sources, fields.Where(input.FieldSources.ContainsKey).ToDictionary(f => f, f => input.FieldSources[f], StringComparer.Ordinal))
            {
                Unavailable = unavailable,
            };
    }

    /// <summary>
    /// Asks the catalogues about every ISBN of <paramref name="choice"/> (the first, the book's ISBN, was asked already) and makes the
    /// best one (<see cref="IsbnChoices.Best"/>) the book's ISBN. A catalogue that could not be asked about any of them makes the
    /// result PARTIAL, so the choice is made again when it answers.
    /// </summary>
    private async Task<(string Isbn, List<BookRecord> Records, bool Failed)> ChooseAsync(string bookId, IsbnChoice choice, List<BookRecord> records,
        bool failed, CancellationToken cancellationToken)
    {
        var gathered = new List<(List<BookRecord> Records, bool Failed)> { (records, failed) };
        foreach (var other in choice.Isbns.Skip(1))
        {
            gathered.Add(await GatherAsync(other, cancellationToken));
        }
        var anyFailed = gathered.Exists(g => g.Failed);
        var best = IsbnChoices.Best(gathered.ConvertAll(g => BookRecordMerge.Merge(g.Records)), choice.Number) ?? 0;
        if (best == 0)
        {
            return (choice.Isbns[0], records, anyFailed);
        }
        var isbn = choice.Isbns[best];
        if (!await lookups.SwitchIsbnAsync(bookId, choice.Isbns[0], isbn, cancellationToken))
        {
            // changed meanwhile (an edit, a lock): the book keeps its ISBN
            return (choice.Isbns[0], records, anyFailed);
        }
        logger.LogInformation("Book {BookId}: the catalogues know its other ISBN {Isbn} better than {Previous}; it is the book's ISBN now", bookId, isbn, choice.Isbns[0]);
        return (isbn, gathered[best].Records, anyFailed);
    }

    /// <summary>
    /// When every catalogue of <paramref name="sources"/> is blocked (rate limits, quotas, a refused Metron account): plans the
    /// library's lookup for the moment the first of them is free again (<see cref="PlannedTasks"/>) and returns true
    /// </summary>
    private bool PlanAfterBlocks(string libraryId, IReadOnlyList<string> sources)
    {
        DateTimeOffset? first = null;
        foreach (var source in sources)
        {
            if (catalogues.BlockedUntil(source) is not { } until)
            {
                return false;
            }
            first = first is null || until < first ? until : first;
        }
        if (first is null)
        {
            return false;
        }
        planned.Plan(new LookupIsbnTask(libraryId), first.Value);
        return true;
    }

    /// <summary>
    /// What the catalogues know about <paramref name="isbn"/> (ISBN-13 digits), merged as a lookup would fill it, without changing any
    /// book: for "Fetch details" (docs/isbn-lookup.md), where a person compares it with a book and picks what to take. Cached answers
    /// are used, new ones cached.
    /// </summary>
    public async Task<CatalogueDetails> DetailsAsync(string isbn, CancellationToken cancellationToken)
    {
        var (records, failed) = await GatherAsync(isbn, cancellationToken);
        var merged = BookRecordMerge.Merge(records);
        return new CatalogueDetails(isbn, merged, merged is null ? [] : Links(records), merged is null ? new Dictionary<string, string>() : BookRecordMerge.Origins(records),
            failed ? await UnavailableAsync(isbn, cancellationToken) : []);
    }

    /// <summary>The records of the catalogues of <paramref name="isbn"/>'s list, in order, until every value is known; and whether one could not be asked</summary>
    private async Task<(List<BookRecord> Records, bool Failed)> GatherAsync(string isbn, CancellationToken cancellationToken)
    {
        var records = new List<BookRecord>();
        var failed = false;
        foreach (var source in catalogues.SourcesFor(isbn))
        {
            if (Complete(records))
            {
                break;
            }
            var (outcome, record) = await AskAsync(source, isbn, cancellationToken);
            if (outcome == CatalogueOutcome.Found && record is not null)
            {
                records.Add(record);
            }
            else if (outcome is CatalogueOutcome.Failed or CatalogueOutcome.RateLimited)
            {
                failed = true;
            }
        }
        return (records, failed);
    }

    /// <summary>The catalogue pages of the records, as the book's links</summary>
    public static List<WebLink> Links(IEnumerable<BookRecord> records) =>
        records.Where(r => r.Url is not null).Select(r => new WebLink(LinkLabels.GetValueOrDefault(r.Source, r.Source), r.Url!)).ToList();

    /// <summary>
    /// The catalogues of <paramref name="isbn"/>'s list that cannot be asked about it now: blocked by a rate limit, or their last
    /// answer about it failed (cached until <see cref="IsbnLookupSettings.FailedRetryHours"/> pass). Catalogues that answered, and
    /// those not asked because the others already knew everything, are not listed.
    /// </summary>
    public async Task<IReadOnlyList<UnavailableCatalogue>> UnavailableAsync(string isbn, CancellationToken cancellationToken)
    {
        var health = catalogues.Health().ToDictionary(h => h.Source, StringComparer.Ordinal);
        var unavailable = new List<UnavailableCatalogue>();
        foreach (var source in catalogues.SourcesFor(isbn))
        {
            var cached = await lookups.GetCachedAsync(isbn, source, cancellationToken);
            if (cached is { Result: IsbnLookupResults.Found } || (cached is { Result: IsbnLookupResults.None } && cached.LookedUp >= RetryNoneBefore))
            {
                continue;
            }
            var problem = health.GetValueOrDefault(source)?.LastProblemReason;
            if (catalogues.BlockedUntil(source) is { } until)
            {
                unavailable.Add(new UnavailableCatalogue(source, UnavailableCatalogue.RateLimited, problem, until));
            }
            else if (cached is { Result: IsbnLookupResults.Failed } && cached.LookedUp >= RetryFailedBefore)
            {
                unavailable.Add(new UnavailableCatalogue(source, UnavailableCatalogue.Failed, problem, null));
            }
        }
        return unavailable;
    }

    /// <summary>Every value a book can get is known: no need to ask the next catalogue</summary>
    private static bool Complete(List<BookRecord> records) =>
        BookRecordMerge.Merge(records) is { Title: not null, Publisher: not null, ReleaseDate: not null, Summary: not null, Language: not null } merged
        && merged.Authors.Count > 0;

    /// <summary>The catalogue's answer from the cache when it is fresh, else asked (and cached)</summary>
    private async Task<(CatalogueOutcome Outcome, BookRecord? Record)> AskAsync(string source, string isbn, CancellationToken cancellationToken)
    {
        if (await lookups.GetCachedAsync(isbn, source, cancellationToken) is { } cached)
        {
            switch (cached.Result)
            {
                case IsbnLookupResults.Found when Deserialize(cached.Record) is { } record:
                    return (CatalogueOutcome.Found, record);
                case IsbnLookupResults.None when cached.LookedUp >= RetryNoneBefore:
                    return (CatalogueOutcome.NotFound, null);
                case IsbnLookupResults.Failed when cached.LookedUp >= RetryFailedBefore:
                    return (CatalogueOutcome.Failed, null);
            }
        }
        if (catalogues.BlockedUntil(source) is not null)
        {
            return (CatalogueOutcome.RateLimited, null);
        }
        var answer = await catalogues.LookupAsync(source, isbn, cancellationToken);
        switch (answer.Outcome)
        {
            case CatalogueOutcome.Found:
                await lookups.CacheAsync(isbn, source, IsbnLookupResults.Found, JsonSerializer.Serialize(answer.Record!, BookRecordJsonContext.Default.BookRecord), cancellationToken);
                break;
            case CatalogueOutcome.NotFound:
                await lookups.CacheAsync(isbn, source, IsbnLookupResults.None, null, cancellationToken);
                break;
            case CatalogueOutcome.Failed:
                await lookups.CacheAsync(isbn, source, IsbnLookupResults.Failed, null, cancellationToken);
                break;
            // a rate limit says nothing about the ISBN: not cached, the catalogue is blocked in memory
        }
        return (answer.Outcome, answer.Record);
    }

    private BookRecord? Deserialize(string? json)
    {
        if (json is null)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize(json, BookRecordJsonContext.Default.BookRecord);
        }
        catch (JsonException exception)
        {
            logger.LogDebug("A cached ISBN lookup could not be read: {Reason}", exception.Message);
            return null;
        }
    }
}
