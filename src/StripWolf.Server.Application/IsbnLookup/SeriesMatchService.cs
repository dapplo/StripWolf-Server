using System.Diagnostics;
using System.Text.Json;

namespace StripWolf.Server.Application.IsbnLookup;

/// <summary>The volumes a catalogue knows by a series' name (<see cref="SeriesMatchService.VolumesAsync"/>)</summary>
/// <param name="Source">The catalogue searched</param>
/// <param name="Sources">The catalogues a series can be matched in now</param>
/// <param name="Name">The name searched for (the series title without its year, or the caller's)</param>
/// <param name="Year">The year in the series title ("Batman (2016)"), which picks the volume that began then</param>
/// <param name="Volumes">Best first (<see cref="IssueLineUp.Rank"/>)</param>
/// <param name="Suggested">The volume that fits by name and year or issue numbers, or null</param>
/// <param name="Matched">The volume the series is matched to, or null</param>
/// <param name="CanSearch">The catalogue can be asked (Metron: an account is configured)</param>
public sealed record SeriesVolumes(string Source, IReadOnlyList<string> Sources, string Name, int? Year, IReadOnlyList<CatalogueVolume> Volumes, CatalogueVolume? Suggested, SeriesCatalogueMatch? Matched,
    bool CanSearch, IReadOnlyList<UnavailableCatalogue> Unavailable);

/// <summary>A book of the overview: the issue it would get, and the fields that would be filled</summary>
/// <param name="Fills">The book's fields a match would fill (<see cref="IsbnLookupFields"/>: those that are empty or still the file
/// name's, and not locked); what the issue has of them is known only once its details are fetched</param>
/// <param name="Ticked">Matched when the overview is applied as it is: a sure issue the book does not have yet, not skipped before</param>
/// <param name="Current">The book's match now, or null</param>
public sealed record SeriesMatchRow(Book Book, CatalogueIssue? Issue, string? Reason, IReadOnlyList<string> Fills, bool Ticked, BookCatalogueMatch? Current);

/// <summary>The overview of a series lined up with a volume (<see cref="SeriesMatchService.PreviewAsync"/>)</summary>
/// <param name="Missing">The volume's issues no book of the series has (by number)</param>
/// <param name="IssueCount">How many issues the volume has</param>
public sealed record SeriesMatchPreview(string Source, string VolumeId, IReadOnlyList<SeriesMatchRow> Rows, IReadOnlyList<CatalogueIssue> Missing, int IssueCount,
    SeriesCatalogueMatch? Matched, IReadOnlyList<UnavailableCatalogue> Unavailable);

/// <summary>What <see cref="SeriesMatchService.ApplyAsync"/> did</summary>
/// <param name="Matched">Books matched to an issue</param>
/// <param name="Pending">Of those, the books whose details are fetched now (the others had their issue's details already)</param>
/// <param name="Skipped">Books left unticked: they are never matched by themselves</param>
public sealed record SeriesMatchResult(int Matched, int Pending, int Skipped);

/// <summary>
/// The books of a German, French or Dutch series with what the background title search found for each (<see cref="SeriesMatchService.TitlesAsync"/>)
/// </summary>
/// <param name="Languages">The series' languages (its own, else its library's naming languages)</param>
/// <param name="Catalogues">The national libraries searched for them (DNB, BnF, KB); empty when the series is in another language</param>
/// <param name="SearchesInBackground">The library searches its books by title in the background (option matchIsbnByTitle)</param>
/// <param name="LooksUpDetails">The library fills details by ISBN (option lookupIsbnMetadata): an ISBN taken here brings its details</param>
public sealed record SeriesTitleReview(IReadOnlyList<string> Languages, IReadOnlyList<string> Catalogues, bool SearchesInBackground, bool LooksUpDetails,
    IReadOnlyList<(Book Book, BookTitleMatch? Search)> Rows);

/// <summary>
/// "Find in catalogue" for a series (docs/isbn-lookup.md): finds the volumes of the series' name in Metron or the
/// Grand Comics Database, lines up the series' books
/// with the issues of the volume an admin picks by number (an overview; changes nothing), and on the admin's word matches the ticked
/// books. The series remembers its volume. The matched issues' details (title, date, summary, credits; an ISBN for a collected
/// edition) fill the books' empty fields at the catalogue's pace (<see cref="FillMatchedIssuesTask"/>); books that come to the series later
/// are lined up with the volume by their number by themselves. A barcode, the OCR or an edit still win: only empty fields are filled.
/// </summary>
public sealed class SeriesMatchService(
    IBookRepository books,
    ISeriesRepository series,
    ILibraryRepository libraries,
    ICatalogueMatchRepository matches,
    ITitleMatchRepository titleMatches,
    IBookCatalogues catalogues,
    IImageProcessor images,
    TaskQueue queue,
    PlannedTasks planned,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<SeriesMatchService> logger)
{
    /// <summary>The catalogues a series can be matched in: those that list a series' numbered issues</summary>
    public static IReadOnlyList<string> Sources { get; } = [LookupSources.Metron, LookupSources.Gcd];

    /// <summary>The most books of a series lined up in one overview</summary>
    public const int MaxBooks = PageRequest.MaxSize;

    /// <summary>A volume without an issue for a book's number is asked again after this many days (new issues come out)</summary>
    public const int NoneRetryDays = 30;

    /// <summary>The stored issue list of a matched volume is fetched again after this many days (new issues come out)</summary>
    public const int ListRetryDays = 7;

    /// <summary>That of a volume the server found by itself: there can be thousands, and a catalogue allows only so many requests a day</summary>
    public const int ListOnlyRetryDays = 30;

    /// <summary>The size of a catalogue cover in the overview</summary>
    public const int CoverWidth = 150, CoverHeight = 225;

    private DateTime RetryFailedBefore => clock.GetUtcNow().UtcDateTime - TimeSpan.FromHours(Math.Max(0, options.IsbnLookup.FailedRetryHours));

    private DateTime RetryNoneBefore => clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(NoneRetryDays);

    private DateTime ListsBefore => clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(ListRetryDays);

    private DateTime ListOnlyBefore => clock.GetUtcNow().UtcDateTime - TimeSpan.FromDays(ListOnlyRetryDays);

    /// <summary>The catalogues a series can be matched in now (Metron: with an account)</summary>
    private List<string> Searchable() => [.. Sources.Where(catalogues.CanSearch)];

    /// <summary>
    /// The catalogue to look in first: the one the series is matched in, else Metron for English series and those of no known language
    /// (its details are richer; it has no others), else, and without a Metron account, the Grand Comics Database
    /// </summary>
    private string FirstSource(SeriesCatalogueMatch? matched, IReadOnlyList<string> languages) =>
        matched?.Source ?? (catalogues.CanSearch(LookupSources.Metron) && languages.All(l => l == "en") ? LookupSources.Metron : LookupSources.Gcd);

    /// <summary>The languages of a series (ISO 639-1): its own, else its library's naming languages</summary>
    internal static List<string> Languages(string? own, Library? library) => CatalogueSearchSources.Normalize(own) is { } language
        ? [language]
        : (library?.NamingLanguages ?? []).Select(CatalogueSearchSources.Normalize).OfType<string>().Distinct().ToList();

    /// <summary>
    /// The volumes of <paramref name="name"/> (else the series title without its year) in <paramref name="source"/> (one of
    /// <see cref="Sources"/>, null: the one that suits the series), ranked; null when the caller cannot see the series
    /// </summary>
    public async Task<SeriesVolumes?> VolumesAsync(string seriesId, string? source, string? name, string userId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await series.GetAsync(seriesId, userId, access, cancellationToken) is not { } found)
        {
            return null;
        }
        // the year as the title or, when the title leaves it out, the folder name gives it ("Batman (2016)")
        var (titleName, year) = IssueLineUp.SplitYear(found.Metadata.Title);
        year ??= IssueLineUp.SplitYear(found.Name).Year;
        var searched = string.IsNullOrWhiteSpace(name) ? titleName : name.Trim()[..Math.Min(name.Trim().Length, CatalogueSearchQuery.MaxLength)];
        var (searchedName, searchedYear) = IssueLineUp.SplitYear(searched);
        year = searchedYear ?? (string.IsNullOrWhiteSpace(name) ? year : null);
        var matched = await matches.GetSeriesAsync(seriesId, cancellationToken);
        var languages = Languages(found.Metadata.Language, await libraries.GetAsync(found.LibraryId, LibraryAccess.All, cancellationToken));
        source ??= FirstSource(matched, languages);
        if (!catalogues.CanSearch(source))
        {
            return new SeriesVolumes(source, Searchable(), searchedName, year, [], null, matched, false, []);
        }
        // the Grand Comics Database finds the name as it is written, so without the article that may stand elsewhere there
        var answer = await catalogues.SearchVolumesAsync(source, source == LookupSources.Gcd ? MissingBooks.MissingBooksService.SearchName(searchedName) : searchedName,
            new CatalogueVolumeFilter(languages, year), cancellationToken);
        var lineUp = await LineUpBooksAsync(seriesId, userId, access, cancellationToken);
        var (volumes, suggested) = IssueLineUp.Rank(answer.Items, searchedName, year, [.. lineUp.Select(b => new IssueLineUpBook(b.Id, b.Metadata.Number))]);
        logger.LogInformation("Find in catalogue for series {Series}: {Count} volumes of {Source} named like \"{Name}\"", seriesId, volumes.Count, source, searchedName);
        return new SeriesVolumes(source, Searchable(), searchedName, year, volumes.Take(50).ToList(), suggested, matched, true, Unavailable(source, answer));
    }

    /// <summary>
    /// The series' books lined up with the volume's issues (the volume's issue list: one request per 100 issues); changes nothing.
    /// Null when the caller cannot see the series.
    /// </summary>
    public async Task<SeriesMatchPreview?> PreviewAsync(string seriesId, string source, string volumeId, string userId, LibraryAccess access,
        CancellationToken cancellationToken)
    {
        if (await series.GetAsync(seriesId, userId, access, cancellationToken) is not { } found)
        {
            return null;
        }
        var matched = await matches.GetSeriesAsync(seriesId, cancellationToken);
        if (!catalogues.CanSearch(source))
        {
            return new SeriesMatchPreview(source, volumeId, [], [], 0, matched, []);
        }
        var answer = await catalogues.IssuesAsync(source, volumeId, cancellationToken);
        var bookList = await LineUpBooksAsync(seriesId, userId, access, cancellationToken);
        var current = await matches.BooksAsync(seriesId, cancellationToken);
        var library = await libraries.GetAsync(found.LibraryId, LibraryAccess.All, cancellationToken);
        var lineUp = bookList.Select(b => new IssueLineUpBook(b.Id, b.Metadata.Number)).ToList();
        var places = IssueLineUp.Place(lineUp, answer.Items);
        var rows = new List<SeriesMatchRow>(bookList.Count);
        for (var i = 0; i < bookList.Count; i++)
        {
            var book = bookList[i];
            var place = places[i];
            var now = current.GetValueOrDefault(book.Id);
            var sameVolume = now is not null && now.Source == source && now.VolumeId == volumeId;
            var ticked = place.Issue is not null && place.Reason is null
                && !(sameVolume && now!.State == CatalogueMatchStates.Skipped && now.Number == book.Metadata.Number);
            rows.Add(new SeriesMatchRow(book, place.Issue, place.Reason, Fills(book, library, place.Issue), ticked, now));
        }
        return new SeriesMatchPreview(source, volumeId, rows, IssueLineUp.Missing(lineUp, answer.Items), answer.Items.Count, matched, Unavailable(source, answer));
    }

    /// <summary>
    /// Matches the series to the volume and the books to the issues given (null: the book is left out, and never matched by itself);
    /// the details of the matched issues are fetched and filled in at once, at the catalogue's pace. Null when the caller cannot see the
    /// series. Books of another series are ignored.
    /// </summary>
    public async Task<SeriesMatchResult?> ApplyAsync(string seriesId, CatalogueVolume volume, IReadOnlyList<(string BookId, string? IssueId)> picks, string userId,
        LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await series.GetAsync(seriesId, userId, access, cancellationToken) is not { } found)
        {
            return null;
        }
        var numbers = (await LineUpBooksAsync(seriesId, userId, access, cancellationToken)).ToDictionary(b => b.Id, b => b.Metadata.Number, StringComparer.Ordinal);
        var list = picks.Where(p => numbers.ContainsKey(p.BookId)).DistinctBy(p => p.BookId).Select(p => (p.BookId, numbers[p.BookId], p.IssueId)).ToList();
        var pending = await matches.SaveAsync(new SeriesCatalogueMatch(seriesId, volume.Source, volume.Id, volume.Name, volume.YearBegan, clock.GetUtcNow().UtcDateTime),
            list, userId, cancellationToken);
        if (pending > 0 || await matches.IssueListAsync(seriesId, cancellationToken) is null)
        {
            // a person's action on one series: at once, not after the library's background work
            queue.Enqueue(new FillMatchedIssuesTask(found.LibraryId, seriesId));
        }
        var matchedCount = list.Count(p => p.IssueId is not null);
        logger.LogInformation("Series {Series} matched to {Source} volume {Volume} ({Name}): {Matched} books, {Pending} to fill in, {Skipped} left out",
            seriesId, volume.Source, volume.Id, volume.Name, matchedCount, pending, list.Count - matchedCount);
        return new SeriesMatchResult(matchedCount, pending, list.Count - matchedCount);
    }

    /// <summary>Forgets the series' volume and its books' matches; what was filled in stays. False when the series is not visible or not matched.</summary>
    public async Task<bool> ForgetAsync(string seriesId, string userId, LibraryAccess access, CancellationToken cancellationToken) =>
        await series.GetAsync(seriesId, userId, access, cancellationToken) is not null && await matches.ForgetAsync(seriesId, cancellationToken);

    /// <summary>
    /// Writes a catalogue cover (an issue's <see cref="CatalogueIssue.ImageUrl"/>) as a small JPEG into <paramref name="destination"/>;
    /// false for another host or an image that cannot be read
    /// </summary>
    public async Task<bool> WriteCoverAsync(string url, Stream destination, CancellationToken cancellationToken)
    {
        if (await catalogues.CoverImageAsync(LookupSources.Metron, url, cancellationToken) is not { } bytes)
        {
            return false;
        }
        try
        {
            using var source = new MemoryStream(bytes, writable: false);
            await images.CreateThumbnailAsync(source, destination, CoverWidth, CoverHeight, cancellationToken);
            return true;
        }
        catch (Exception exception) when (exception is InvalidDataException or ImageTooLargeException)
        {
            logger.LogDebug("A catalogue cover could not be read: {Reason}", exception.Message);
            return false;
        }
    }

    /// <summary>
    /// The series' books with the best album the background title search found for each, also the unsure ones (score below
    /// <see cref="TitleMatchService.MinScore"/>), for a person to take (docs/isbn-lookup.md, "Find in catalogue"). Only for a series in
    /// German, French or Dutch (<see cref="SeriesTitleReview.Catalogues"/> is empty otherwise: English series are matched by volume).
    /// Null when the caller cannot see the series.
    /// </summary>
    public async Task<SeriesTitleReview?> TitlesAsync(string seriesId, string userId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await series.GetAsync(seriesId, userId, access, cancellationToken) is not { } found)
        {
            return null;
        }
        var library = await libraries.GetAsync(found.LibraryId, LibraryAccess.All, cancellationToken);
        var languages = Languages(found.Metadata.Language, library);
        var sources = languages.Count == 0 || languages.Any(l => !TitleMatchService.Catalogues.Any(CatalogueSearchSources.For(l).Contains))
            ? [] : CatalogueSearchSources.ForLanguages(languages).Where(TitleMatchService.Catalogues.Contains).ToList();
        var searched = sources.Count == 0 ? [] : await titleMatches.SeriesResultsAsync(seriesId, cancellationToken);
        var rows = sources.Count == 0 ? [] : (await LineUpBooksAsync(seriesId, userId, access, cancellationToken))
            .Select(book => (book, searched.GetValueOrDefault(book.Id))).ToList();
        return new SeriesTitleReview(languages, sources, library?.MatchIsbnByTitle == true, library?.LookupIsbnMetadata == true, rows);
    }

    /// <summary>
    /// Takes the ISBNs a person ticked in <see cref="TitlesAsync"/> as the books' ISBNs (source <c>MATCHED</c>, as a sure match of the
    /// title search: only while a book has none and no code from its file or barcode, so a barcode or the OCR still replace it); the
    /// library's ISBN lookup then fills their details. Returns how many were taken; null when the caller cannot see the series.
    /// </summary>
    public async Task<int?> ApplyTitlesAsync(string seriesId, IReadOnlyList<(string BookId, string Isbn)> picks, string userId, LibraryAccess access,
        CancellationToken cancellationToken)
    {
        if (await TitlesAsync(seriesId, userId, access, cancellationToken) is not { } review)
        {
            return null;
        }
        var rows = review.Rows.ToDictionary(r => r.Book.Id, StringComparer.Ordinal);
        var applied = 0;
        foreach (var (bookId, isbn) in picks.DistinctBy(p => p.BookId))
        {
            if (rows.TryGetValue(bookId, out var row) && StripWolf.Formats.Identifiers.Isbn.Normalize(isbn) is { } code
                && await titleMatches.ApplyAsync(bookId, code, row.Search?.Isbn == code ? row.Search.Score ?? 0 : 0, cancellationToken))
            {
                applied++;
            }
        }
        if (applied > 0 && review.LooksUpDetails && rows.Values.FirstOrDefault().Book is { } any)
        {
            queue.Enqueue(new LookupIsbnTask(any.LibraryId));
        }
        logger.LogInformation("Find in catalogue: {Applied} of {Picked} albums of series {Series} took the ISBN a person picked", applied, picks.Count, seriesId);
        return applied;
    }

    /// <summary>Whether a run would find matches to fill in or new books of matched series (<see cref="Scanning.UnfinishedWork"/>)</summary>
    public async Task<bool> HasWorkAsync(Library library, CancellationToken cancellationToken) =>
        await matches.HasWorkAsync(library.Id, Searchable(), RetryFailedBefore, RetryNoneBefore, ListsBefore, ListOnlyBefore, cancellationToken);

    /// <summary>
    /// A run (<see cref="FillMatchedIssuesTask"/>): lines up the new books of the library's matched series (or of one series) with their
    /// volume's issues, stores the issue lists that are missing or old (the series page shows which issues are missing,
    /// docs/missing-books.md), then fetches the details of every matched issue still to fill in, one at a time at the catalogue's pace, and fills the
    /// books' empty fields. A catalogue that asks to slow down is left out for the rest of the run (planned again for the end of the block) and, for the library's run,
    /// when an admin pauses the background work.
    /// </summary>
    public async Task RunAsync(FillMatchedIssuesTask task, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        foreach (var (volume, newBooks) in await matches.ListNewBooksAsync(task.LibraryId, Searchable(), RetryNoneBefore, cancellationToken))
        {
            if (task.SeriesId is not null && volume.SeriesId != task.SeriesId)
            {
                continue;
            }
            if (Blocked(task, volume.Source))
            {
                continue;
            }
            var issues = await catalogues.IssuesAsync(volume.Source, volume.VolumeId, cancellationToken);
            if (issues.Outcome is CatalogueOutcome.Failed or CatalogueOutcome.RateLimited)
            {
                logger.LogInformation("Find in catalogue: the issues of {Source} volume {Volume} could not be read ({Problem}); tried again later",
                    volume.Source, volume.VolumeId, issues.Problem ?? issues.Outcome.ToString());
                Blocked(task, volume.Source);
                continue;
            }
            await matches.SaveIssueListAsync(volume, issues.Items, cancellationToken);
            var places = IssueLineUp.Place([.. newBooks.Select(b => new IssueLineUpBook(b.BookId, b.Number))], issues.Items);
            // two books with one number: neither is matched by itself (an admin decides in the overview)
            await matches.RecordLinedUpAsync(volume, [.. newBooks.Select((b, i) => (b.BookId, b.Number, places[i].Reason is null ? places[i].Issue?.Id : null))],
                cancellationToken);
            logger.LogInformation("Find in catalogue: {Count} new books of series {Series} lined up with {Source} volume {Volume}, {Matched} matched",
                newBooks.Count, volume.SeriesId, volume.Source, volume.VolumeId, places.Count(p => p.Reason is null && p.Issue is not null));
        }
        foreach (var volume in await matches.ListDueIssueListsAsync(task.LibraryId, task.SeriesId, Searchable(), ListsBefore, ListOnlyBefore, cancellationToken))
        {
            if (task.SeriesId is null && queue.IsPaused)
            {
                queue.GiveWay(task);
                return;
            }
            if (Blocked(task, volume.Source))
            {
                continue;
            }
            var issues = await catalogues.IssuesAsync(volume.Source, volume.VolumeId, cancellationToken);
            if (issues.Outcome is CatalogueOutcome.Failed or CatalogueOutcome.RateLimited)
            {
                logger.LogInformation("Find in catalogue: the issues of {Source} volume {Volume} could not be read ({Problem}); tried again later",
                    volume.Source, volume.VolumeId, issues.Problem ?? issues.Outcome.ToString());
                continue;
            }
            await matches.SaveIssueListAsync(volume, issues.Items, cancellationToken);
        }
        var done = 0;
        var filled = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            // a book whose match changed meanwhile is listed again with its new issue; one that is not filled is not asked twice
            // after the first round a blocked catalogue is left to its planned run, so that the other one's matches come up
            var open = Searchable().Where(source => catalogues.BlockedUntil(source) is null || seen.Count == 0).ToList();
            var pending = (await matches.ListPendingAsync(task.LibraryId, task.SeriesId, open, RetryFailedBefore, 50, cancellationToken))
                .Where(p => seen.Add(p.BookId + "\n" + p.IssueId)).ToList();
            if (pending.Count == 0)
            {
                break;
            }
            foreach (var match in pending)
            {
                if (task.SeriesId is null && queue.IsPaused)
                {
                    queue.GiveWay(task);
                    return;
                }
                if (Blocked(task, match.Source))
                {
                    continue;
                }
                if (await FillAsync(match, cancellationToken) is { Count: > 0 })
                {
                    filled++;
                }
                // plans the rest when this was the request that met the limit
                Blocked(task, match.Source);
                done++;
            }
        }
        if (done > 0)
        {
            logger.LogInformation("Find in catalogue: fetched the details of {Done} matched issues in library {Library} in {Seconds:0.0} s, {Filled} books got details",
                done, task.LibraryId, watch.Elapsed.TotalSeconds, filled);
        }
    }

    /// <summary>Fetches the details of one matched issue (unless fetched before) and fills the book's empty fields; null when it failed</summary>
    private async Task<List<string>?> FillAsync(PendingCatalogueMatch match, CancellationToken cancellationToken)
    {
        var record = Deserialize(match.Record);
        string? isbn = null;
        if (record is null)
        {
            var answer = await catalogues.RecordAsync(match.Source, match.IssueId, cancellationToken);
            if (answer.Outcome != CatalogueOutcome.Found || answer.Hits.FirstOrDefault() is not { } hit || hit.Record.IsEmpty)
            {
                await matches.MarkFailedAsync(match.BookId, match.IssueId, cancellationToken);
                return null;
            }
            record = hit.Record;
            isbn = hit.Isbns.FirstOrDefault();
        }
        List<BookRecord> records = [record];
        var input = new IsbnMetadataInput
        {
            Title = record.Title,
            Series = record.Series,
            Number = record.Number,
            Publisher = record.Publisher,
            ReleaseDate = record.ReleaseDate,
            Summary = record.Summary,
            Language = record.Language,
            Authors = record.Authors.Select(a => new Author(CreatorNames.Clean(a.Name), a.Role)).ToList(),
            Links = IsbnLookupService.Links(records),
            FieldSources = BookRecordMerge.Origins(records),
        };
        var placeholder = await PlaceholderTitleAsync(match.BookId, cancellationToken);
        return await matches.ApplyAsync(match.BookId, match.IssueId, input, JsonSerializer.Serialize(record, BookRecordJsonContext.Default.BookRecord), isbn,
            placeholder, cancellationToken);
    }

    /// <summary>The readable file name the scanner made the title of a book whose name holds no title of its own, else null</summary>
    private async Task<string?> PlaceholderTitleAsync(string bookId, CancellationToken cancellationToken)
    {
        if ((await books.GetManyAsync([bookId], "", LibraryAccess.All, cancellationToken)).FirstOrDefault() is not { } book)
        {
            return null;
        }
        var library = await libraries.GetAsync(book.LibraryId, LibraryAccess.All, cancellationToken);
        var parsed = BookNameParser.Parse(book.Name, NamingRules.For(library?.NamingLanguages));
        return parsed.Title is null ? parsed.CleanName : null;
    }

    /// <summary>When the catalogue asks to slow down: plans the run for the end of the block and returns true</summary>
    private bool Blocked(FillMatchedIssuesTask task, string source)
    {
        if (catalogues.BlockedUntil(source) is not { } until)
        {
            return false;
        }
        planned.Plan(task, until);
        logger.LogInformation("Find in catalogue: {Source} asked us to slow down; matched issues are filled in from {At:u}", source, until);
        return true;
    }

    /// <summary>
    /// The fields a match would fill (<see cref="IIsbnLookupRepository.ApplyAsync"/>'s rules, without the PDF details): the title while
    /// it is the file name's, the release date while unset (and the issue has one), the summary while empty, the credits while there
    /// are none; none of them locked
    /// </summary>
    internal static List<string> Fills(Book book, Library? library, CatalogueIssue? issue)
    {
        var m = book.Metadata;
        var fills = new List<string>();
        if (issue is null)
        {
            return fills;
        }
        var parsed = BookNameParser.Parse(book.Name, NamingRules.For(library?.NamingLanguages));
        if (!m.TitleLock && (m.Title == book.Name || (parsed.Title is null && m.Title == parsed.CleanName)))
        {
            fills.Add(IsbnLookupFields.Title);
        }
        if (!m.ReleaseDateLock && m.ReleaseDate is null && issue.CoverDate is not null)
        {
            fills.Add(IsbnLookupFields.ReleaseDate);
        }
        if (!m.SummaryLock && m.Summary.Length == 0)
        {
            fills.Add(IsbnLookupFields.Summary);
        }
        if (!m.AuthorsLock && m.Authors.Count == 0)
        {
            fills.Add(IsbnLookupFields.Authors);
        }
        return fills;
    }

    private async Task<List<Book>> LineUpBooksAsync(string seriesId, string userId, LibraryAccess access, CancellationToken cancellationToken) =>
        [.. (await books.OfSeriesAsync(seriesId, null, userId, access, PageRequest.Of(0, MaxBooks), cancellationToken)).Content];

    private static List<UnavailableCatalogue> Unavailable<T>(string source, CatalogueListAnswer<T> answer) => answer.Outcome switch
    {
        CatalogueOutcome.RateLimited => [new UnavailableCatalogue(source, UnavailableCatalogue.RateLimited, answer.Problem, answer.RetryAfter)],
        CatalogueOutcome.Failed => [new UnavailableCatalogue(source, UnavailableCatalogue.Failed, answer.Problem, null)],
        _ => [],
    };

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
            logger.LogDebug("A stored catalogue record could not be read: {Reason}", exception.Message);
            return null;
        }
    }
}
