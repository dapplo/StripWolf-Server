namespace StripWolf.Server.Application.IsbnLookup;

/// <summary>The answer of a catalogue search for a book</summary>
/// <param name="Query">What was searched for (the book's own values when the caller gave none)</param>
/// <param name="Catalogues">The catalogues searched, by the book's language</param>
/// <param name="Candidates">The best editions, best first</param>
/// <param name="Unavailable">The catalogues that could not be asked</param>
public sealed record CatalogueSearchResult(CatalogueSearchQuery Query, IReadOnlyList<string> Catalogues, IReadOnlyList<CatalogueCandidate> Candidates,
    IReadOnlyList<UnavailableCatalogue> Unavailable);

/// <summary>What a catalogue search for a book looks for, and where (<see cref="CatalogueSearchService.PlanAsync"/>)</summary>
/// <param name="Languages">The book's languages (ISO 639-1): its series' language, else its library's naming languages; empty when none is known</param>
/// <param name="Sources">The catalogues of these languages that can be searched now (every one when no language is known)</param>
public sealed record BookSearchPlan(Book Book, CatalogueSearchQuery Query, IReadOnlyList<string> Languages, IReadOnlyList<string> Sources);

/// <summary>
/// "Fetch details" (docs/isbn-lookup.md): finds a book's album in the national library of its language by the title from its name,
/// for a person to pick from. Never changes a book: the person's pick is saved as an edit (ISBN source <see cref="IsbnSources.Matched"/>).
/// </summary>
public sealed class CatalogueSearchService(IBookRepository books, ISeriesRepository series, ILibraryRepository libraries, IIsbnLookupRepository lookups,
    IBookCatalogues catalogues, ILogger<CatalogueSearchService> logger)
{
    /// <summary>Most candidates returned</summary>
    public const int MaxCandidates = 8;

    /// <summary>
    /// Searches for the book (null when the caller cannot see it). Without <paramref name="query"/>, the book's own values: its title
    /// (empty when it is only the file name without a title of its own: "Drachenritter 01", "Deel 02"), series title and number.
    /// </summary>
    public async Task<CatalogueSearchResult?> SearchAsync(string bookId, CatalogueSearchQuery? query, string userId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await PlanAsync(bookId, query, userId, access, cancellationToken) is not { } plan)
        {
            return null;
        }
        var (book, sources) = (plan.Book, plan.Sources.ToList());
        query = plan.Query;
        if (query.IsEmpty || sources.Count == 0)
        {
            return new CatalogueSearchResult(query, sources, [], []);
        }
        var answers = await Task.WhenAll(sources.Select(source => catalogues.SearchAsync(source, query, cancellationToken)));
        var unavailable = new List<UnavailableCatalogue>();
        var problems = catalogues.Health().ToDictionary(h => h.Source, h => h.LastProblemReason, StringComparer.Ordinal);
        for (var i = 0; i < sources.Count; i++)
        {
            switch (answers[i].Outcome)
            {
                case CatalogueOutcome.RateLimited:
                    unavailable.Add(new UnavailableCatalogue(sources[i], UnavailableCatalogue.RateLimited, answers[i].Problem ?? problems.GetValueOrDefault(sources[i]), answers[i].RetryAfter));
                    break;
                case CatalogueOutcome.Failed:
                    unavailable.Add(new UnavailableCatalogue(sources[i], UnavailableCatalogue.Failed, answers[i].Problem, null));
                    break;
            }
        }
        var candidates = await RankAsync(plan, answers.SelectMany(a => a.Hits), cancellationToken);
        logger.LogInformation("Catalogue search for book {Book} in {Catalogues}: {Hits} records, {Candidates} candidates",
            book.Id, string.Join(", ", sources), answers.Sum(a => a.Hits.Count), candidates.Count);
        return new CatalogueSearchResult(query, sources, candidates, unavailable);
    }

    /// <summary>
    /// What a search for the book would look for (<paramref name="query"/>, else the book's own values: <see cref="DefaultQuery"/>) and
    /// where: the catalogues of its language that can be searched now; null when the caller cannot see the book
    /// </summary>
    public async Task<BookSearchPlan?> PlanAsync(string bookId, CatalogueSearchQuery? query, string userId, LibraryAccess access, CancellationToken cancellationToken)
    {
        if (await books.GetAsync(bookId, userId, access, cancellationToken) is not { } book)
        {
            return null;
        }
        var library = await libraries.GetAsync(book.LibraryId, LibraryAccess.All, cancellationToken);
        var languages = await LanguagesAsync(book, library, userId, access, cancellationToken);
        var sources = CatalogueSearchSources.ForLanguages(languages).Where(catalogues.CanSearch).ToList();
        return new BookSearchPlan(book, Bounded(query ?? DefaultQuery(book, library)), languages, sources);
    }

    /// <summary>The candidates among <paramref name="hits"/> (the records the plan's catalogues found), best first (<see cref="CandidateScorer"/>)</summary>
    public async Task<IReadOnlyList<CatalogueCandidate>> RankAsync(BookSearchPlan plan, IEnumerable<CatalogueHit> hits, CancellationToken cancellationToken)
    {
        var seriesIsbns = await lookups.SeriesIsbnsAsync(plan.Book.SeriesId, plan.Book.Id, cancellationToken);
        return CandidateScorer.Rank(plan.Query, hits, plan.Languages, seriesIsbns, MaxCandidates);
    }

    /// <summary>
    /// The details of a candidate known by its catalogue's own id (<see cref="CatalogueCandidate.RecordId"/>: a Metron issue), as
    /// "Fetch details" shows a picked ISBN's: the record, its page, the catalogue of every value. The ISBN is the record's (empty for a
    /// single issue). Changes nothing.
    /// </summary>
    public async Task<CatalogueDetails> RecordAsync(string source, string recordId, CancellationToken cancellationToken)
    {
        var answer = await catalogues.RecordAsync(source, recordId, cancellationToken);
        var hit = answer.Hits.FirstOrDefault();
        var isbn = hit?.Isbns.FirstOrDefault() ?? "";
        if (answer.Outcome is CatalogueOutcome.Failed or CatalogueOutcome.RateLimited)
        {
            var reason = answer.Outcome == CatalogueOutcome.RateLimited ? UnavailableCatalogue.RateLimited : UnavailableCatalogue.Failed;
            return new CatalogueDetails(isbn, null, [], new Dictionary<string, string>(), [new UnavailableCatalogue(source, reason, answer.Problem, answer.RetryAfter)]);
        }
        if (hit is null || hit.Record.IsEmpty)
        {
            return new CatalogueDetails(isbn, null, [], new Dictionary<string, string>(), []);
        }
        List<BookRecord> records = [hit.Record];
        return new CatalogueDetails(isbn, hit.Record, IsbnLookupService.Links(records), BookRecordMerge.Origins(records), []);
    }

    /// <summary>The book's own values to search for</summary>
    public static CatalogueSearchQuery DefaultQuery(Book book, Library? library)
    {
        var m = book.Metadata;
        var parsed = BookNameParser.Parse(book.Name, NamingRules.For(library?.NamingLanguages));
        // the scanner's title for a file name without one is the readable name ("Drachenritter 01"): nothing to search for
        var title = parsed.Title is null && (m.Title == parsed.CleanName || m.Title == book.Name) ? "" : m.Title;
        var words = SearchText.Tokens(title);
        if (words.Count == 0 || words.SetEquals(SearchText.Tokens(book.SeriesTitle)))
        {
            // no title of its own ("Deel 02"), or the series name (and a number): a search by it would list every album of the series
            title = "";
        }
        return new CatalogueSearchQuery(title.Trim(), book.SeriesTitle.Trim() is { Length: > 0 } s ? s : null, m.Number.Trim() is { Length: > 0 } n ? n : null);
    }

    private static CatalogueSearchQuery Bounded(CatalogueSearchQuery query) => new(
        Cut(query.Title) ?? "",
        Cut(query.Series),
        Cut(query.Number) is { } number && number.Length <= 20 ? number : null);

    private static string? Cut(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed.Length > CatalogueSearchQuery.MaxLength ? trimmed[..CatalogueSearchQuery.MaxLength] : trimmed;
    }

    /// <summary>The book's languages: its series' language, else the library's naming languages, else none known (every catalogue)</summary>
    private async Task<IReadOnlyList<string>> LanguagesAsync(Book book, Library? library, string userId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var seriesLanguage = (await series.GetAsync(book.SeriesId, userId, access, cancellationToken))?.Metadata.Language;
        if (CatalogueSearchSources.Normalize(seriesLanguage) is { } language)
        {
            return [language];
        }
        return [.. (library?.NamingLanguages ?? []).Select(CatalogueSearchSources.Normalize).OfType<string>().Distinct()];
    }
}
