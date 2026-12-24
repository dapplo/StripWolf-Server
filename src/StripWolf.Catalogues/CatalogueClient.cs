using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml;

namespace StripWolf.Catalogues;

/// <summary>The HTTP connection to the catalogues (replaceable in tests)</summary>
public sealed class CatalogueTransport(HttpMessageHandler handler) : IDisposable
{
    /// <summary>The real network: pooled connections renewed every few minutes (DNS changes), compressed answers, the system proxy</summary>
    public CatalogueTransport() : this(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
        AutomaticDecompression = DecompressionMethods.All,
        // Redirects are followed by CatalogueClient, only within the catalogue's own host (no request ever leaves for another one,
        // e.g. an address on the local network named by a tampered answer of the plain-HTTP Library of Congress)
        AllowAutoRedirect = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    })
    {
    }

    public HttpClient Http { get; } = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    public void Dispose() => Http.Dispose();
}

/// <summary>
/// Asks one catalogue about one ISBN (docs/isbn-lookup.md): Deutsche Nationalbibliothek (SRU, MARC21-xml), Bibliothèque nationale
/// de France (SRU, UNIMARC), Library of Congress (SRU, MARCXML), Open Library (Books API) or Google Books (volumes API); or Metron about
/// the UPC of a single issue (<see cref="IssueCodes"/>, with the configured account, docs/isbn-lookup.md "UPC lookup"). Which ones,
/// and in which order, depends on the ISBN's registration group (<see cref="IsbnSourceGroups"/>). One request at a time per catalogue, at least <see cref="ICatalogueSettings.RequestIntervalMilliseconds"/>
/// apart; a catalogue that answered 429 or 503 is not asked again before its Retry-After (at least a minute). Answers are bounded
/// (<see cref="MaxAnswerBytes"/>) and parsed without DTDs or reflection. The User-Agent names the program and, when configured, a
/// contact address (Open Library asks for one); nothing else about the program or its users is sent, only the ISBN.
/// </summary>
/// <param name="transport">The HTTP connection; its owner disposes it</param>
/// <param name="settings">Read anew for every request, so a key or account entered later is used at once</param>
/// <param name="product">The program the User-Agent names</param>
/// <param name="clock">Paces the requests and times the blocks</param>
/// <param name="log">Gets what goes wrong with a catalogue, as a level and a message without keys or passwords; null: nothing is logged</param>
public sealed class CatalogueClient(CatalogueTransport transport, ICatalogueSettings settings, CatalogueProduct product, TimeProvider clock,
    Action<TraceLevel, string>? log = null) : IBookCatalogues
{
    /// <summary>Larger answers are refused (a catalogue record is a few KiB)</summary>
    public const int MaxAnswerBytes = 2 * 1024 * 1024;

    private static readonly TimeSpan MinBackoff = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(6);

    private readonly ICatalogueSettings _settings = settings;
    private readonly Dictionary<string, SourceState> _sources = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    private sealed class SourceState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public long LastRequest;
        public bool AskedBefore;
        public DateTimeOffset BlockedUntil;

        // the Metron account or Google Books API key that was refused (the block ends when another one is configured)
        public string? BlockedFor;

        // why the catalogue is blocked ("daily quota used up", a refused account or key), told to everyone who meets the block
        public string? BlockedProblem;

        // health, guarded by the client's lock
        public int Asked, Found, NotFound, Failed, Unreadable, RateLimited, ProblemsInARow;
        public DateTimeOffset? LastAsked, LastFound, LastProblem;
        public string? LastProblemReason;
    }

    /// <summary>Unreadable answers in a row after which the log warns that the catalogue's format may have changed</summary>
    private const int UnreadableWarningThreshold = 3;

    /// <summary>The health of every catalogue in use (also those not asked yet)</summary>
    public IReadOnlyList<CatalogueHealth> Health()
    {
        var now = clock.GetUtcNow();
        lock (_lock)
        {
            return InUse.Select(source =>
            {
                if (!_sources.TryGetValue(source, out var s))
                {
                    return new CatalogueHealth(source, 0, 0, 0, 0, 0, 0, 0, null, null, null, null, null);
                }
                return new CatalogueHealth(source, s.Asked, s.Found, s.NotFound, s.Failed, s.Unreadable, s.RateLimited, s.ProblemsInARow,
                    s.LastAsked, s.LastFound, s.LastProblem, s.LastProblemReason, s.BlockedUntil > now ? s.BlockedUntil : null);
            }).ToList();
        }
    }

    private void Count(string source, SourceState state, CatalogueAnswer answer)
    {
        var now = clock.GetUtcNow();
        var warn = false;
        lock (_lock)
        {
            state.Asked++;
            state.LastAsked = now;
            switch (answer.Outcome)
            {
                case CatalogueOutcome.Found:
                    state.Found++;
                    state.LastFound = now;
                    state.ProblemsInARow = 0;
                    break;
                case CatalogueOutcome.NotFound:
                    state.NotFound++;
                    state.ProblemsInARow = 0;
                    break;
                case CatalogueOutcome.RateLimited:
                    state.RateLimited++;
                    if (answer.Problem is not null)
                    {
                        state.LastProblem = now;
                        state.LastProblemReason = answer.Problem;
                    }
                    break;
                default:
                    state.Failed++;
                    state.ProblemsInARow++;
                    state.LastProblem = now;
                    state.LastProblemReason = answer.Problem;
                    if (answer.Unreadable)
                    {
                        state.Unreadable++;
                        warn = state.ProblemsInARow == UnreadableWarningThreshold;
                    }
                    break;
            }
        }
        if (warn)
        {
            Log(TraceLevel.Warning, $"ISBN lookup: {source} gave {UnreadableWarningThreshold} answers in a row that could not be read ({answer.Problem}); its interface may have changed, see docs/isbn-lookup.md");
        }
    }

    // one object, so a reader on another thread never sees the lists of one configuration with the groups of another
    private sealed record CachedGroups(List<string> Sources, Dictionary<string, List<string>> ByGroup, IsbnSourceGroups Groups);

    private CachedGroups? _groups;

    /// <summary>
    /// The configured catalogue lists by ISBN registration group (unknown names left out, logged once per configuration). Made again
    /// when an admin replaces a list in the browser (ServerSettings puts new list instances into the settings, never changes one).
    /// </summary>
    public IsbnSourceGroups Groups
    {
        get
        {
            var (sources, byGroup) = (_settings.Sources, _settings.SourcesByGroup);
            if (Volatile.Read(ref _groups) is { } cached && ReferenceEquals(cached.Sources, sources) && ReferenceEquals(cached.ByGroup, byGroup))
            {
                return cached.Groups;
            }
            var groups = Configured(sources, byGroup);
            Volatile.Write(ref _groups, new CachedGroups(sources, byGroup, groups));
            return groups;
        }
    }

    /// <summary>
    /// The catalogues to ask about <paramref name="code"/>, in order: an ISBN's list by its registration group, Metron for an issue UPC;
    /// Metron only while an account is configured
    /// </summary>
    public IReadOnlyList<string> SourcesFor(string code)
    {
        var metron = HasMetronAccount(_settings);
        if (IssueCodes.IsUpc(code))
        {
            return metron ? [LookupSources.Metron] : [];
        }
        var sources = Groups.For(code);
        return metron || !sources.Contains(LookupSources.Metron) ? sources : [.. sources.Where(s => s != LookupSources.Metron)];
    }

    /// <summary>Every catalogue that may be asked: those of the ISBN lists, and Metron while an account is configured</summary>
    public IReadOnlyList<string> InUse
    {
        get
        {
            var metron = HasMetronAccount(_settings);
            var inUse = Groups.InUse.Where(s => metron || s != LookupSources.Metron);
            return [.. metron ? inUse.Append(LookupSources.Metron).Distinct() : inUse];
        }
    }

    /// <summary>Whether books without an ISBN are looked up by the UPC of their barcode (a Metron account is configured)</summary>
    public bool LooksUpUpcs => HasMetronAccount(_settings);

    /// <summary>Whether a Metron account (user name and password) is configured</summary>
    public static bool HasMetronAccount(ICatalogueSettings settings) =>
        HasMetronToken(settings) || (!string.IsNullOrWhiteSpace(settings.MetronUsername) && !string.IsNullOrEmpty(settings.MetronPassword));

    /// <summary>Whether Metron is signed in to with an API token (preferred over user name and password)</summary>
    public static bool HasMetronToken(ICatalogueSettings settings) => !string.IsNullOrWhiteSpace(settings.MetronApiToken);

    /// <summary>Metron allows 20 requests a minute per account (docs/isbn-lookup.md, "UPC lookup")</summary>
    public static readonly TimeSpan MetronInterval = TimeSpan.FromMilliseconds(3100);

    private IsbnSourceGroups Configured(List<string> configuredSources, Dictionary<string, List<string>> byGroup)
    {
        var fallback = configuredSources.Count == 0 ? LookupSources.Default : Known(configuredSources, "Sources");
        var overrides = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (prefix, sources) in byGroup)
        {
            if (IsbnSourceGroups.NormalizePrefix(prefix) is null)
            {
                Log(TraceLevel.Warning, $"Ignoring the catalogue list SourcesByGroup:{prefix}: not an ISBN prefix (like 9783 or 978-3)");
                continue;
            }
            overrides[prefix] = Known(sources, "SourcesByGroup:" + prefix);
        }
        return new IsbnSourceGroups(fallback, overrides);
    }

    private List<string> Known(IEnumerable<string> values, string key)
    {
        var list = new List<string>();
        foreach (var value in values)
        {
            if (string.Equals(value?.Trim(), "NONE", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (LookupSources.Parse(value) is not { } source || !LookupSources.All.Contains(source))
            {
                Log(TraceLevel.Warning, $"Unknown ISBN lookup source {value} in the catalogue list {key} (known: {string.Join(", ", LookupSources.All)})");
            }
            else if (!list.Contains(source))
            {
                list.Add(source);
            }
        }
        return list;
    }

    /// <summary>When the catalogue may be asked again after a rate limit, or null when it may be asked now</summary>
    public DateTimeOffset? BlockedUntil(string source)
    {
        lock (_lock)
        {
            // a refused account or key no longer blocks once another one is entered (the next request ends the block)
            return _sources.TryGetValue(source, out var state) && state.BlockedUntil > clock.GetUtcNow()
                && (state.BlockedFor is null || state.BlockedFor == Credential(source)) ? state.BlockedUntil : null;
        }
    }

    /// <summary>Asks <paramref name="source"/> about <paramref name="isbn"/> (ISBN-13 digits, or an issue UPC for Metron)</summary>
    public async Task<CatalogueAnswer> LookupAsync(string source, string isbn, CancellationToken cancellationToken)
    {
        var metron = source == LookupSources.Metron;
        if (metron ? !HasMetronAccount(_settings) || !(Isbn.IsIsbn13(isbn) || IssueCodes.IsUpc(isbn))
            : !Isbn.IsIsbn13(isbn) || Url(source, isbn) is null)
        {
            return new CatalogueAnswer(CatalogueOutcome.NotFound);
        }
        SourceState state;
        lock (_lock)
        {
            if (!_sources.TryGetValue(source, out state!))
            {
                state = _sources[source] = new SourceState();
            }
        }
        await state.Gate.WaitAsync(cancellationToken);
        try
        {
            UnblockForNewCredential(state, source);
            if (state.BlockedUntil > clock.GetUtcNow())
            {
                return new CatalogueAnswer(CatalogueOutcome.RateLimited, RetryAfter: state.BlockedUntil, Problem: state.BlockedProblem);
            }
            var answer = metron ? await MetronAsync(state, isbn, cancellationToken) : await RequestAsync(state, source, isbn, Url(source, isbn)!, cancellationToken);
            Count(source, state, answer);
            if (answer.Outcome == CatalogueOutcome.RateLimited)
            {
                Block(state, source, answer.RetryAfter, answer.Problem);
                Log(TraceLevel.Warning, $"ISBN lookup: {source} asked to slow down ({answer.Problem ?? "rate limit"}); not asked again before {state.BlockedUntil:u}");
                answer = answer with { RetryAfter = state.BlockedUntil };
            }
            return answer;
        }
        finally
        {
            state.LastRequest = clock.GetTimestamp();
            state.Gate.Release();
        }
    }

    /// <summary>Least time a title search may take: the catalogues take several seconds to search titles (the BnF up to 15)</summary>
    public const int SearchTimeoutSeconds = 45;

    /// <summary>Whether a Grand Comics Database (comics.org) account is configured</summary>
    public static bool HasGcdAccount(ICatalogueSettings settings) => !string.IsNullOrWhiteSpace(settings.GcdUsername) && !string.IsNullOrEmpty(settings.GcdPassword);

    /// <inheritdoc />
    public bool CanSearchInBackground(string source) => source == LookupSources.Gcd ? HasGcdAccount(_settings) : CanSearch(source);

    /// <summary>Whether <paramref name="source"/> can be searched now: Metron only while an account is configured</summary>
    public bool CanSearch(string source) => source != LookupSources.Metron || HasMetronAccount(_settings);

    /// <summary>
    /// Searches Metron for the issue with the book's series and number (docs/isbn-lookup.md, "Fetch details"): one request, the issue
    /// list filtered by every series word (<see cref="CatalogueSearchSources.MetronSeriesWords"/>) and the exact number; nothing
    /// without both. Metron has no title search: its issues are only found by series and number.
    /// </summary>
    private async Task<CatalogueSearchAnswer> SearchMetronAsync(CatalogueSearchQuery query, CancellationToken cancellationToken)
    {
        var words = CatalogueSearchSources.MetronSeriesWords(query.Series);
        if (!HasMetronAccount(_settings) || words.Count == 0 || CatalogueSearchSources.MetronNumber(query.Number) is not { } number)
        {
            return new CatalogueSearchAnswer(CatalogueOutcome.NotFound, []);
        }
        return await SearchOneAsync(LookupSources.Metron, LookupSources.Metron,
            "https://metron.cloud/api/issue/?series_name=" + Uri.EscapeDataString(string.Join(' ', words)) + "&number=" + Uri.EscapeDataString(number),
            "application/json", body => MetronParser.ParseSearch(body), cancellationToken);
    }

    /// <summary>
    /// The full record of a hit known by the catalogue's own id: a Metron issue (<c>/api/issue/{id}/</c>) or one of the Grand Comics
    /// Database (<c>/api/v2/issues/{id}/</c>), one request paced and rate limited with the catalogue's others. Not counted in the catalogue's health, like the searches.
    /// </summary>
    public async Task<CatalogueSearchAnswer> RecordAsync(string source, string recordId, CancellationToken cancellationToken)
    {
        if (!IsId(recordId) || (source == LookupSources.Metron ? !HasMetronAccount(_settings) : source != LookupSources.Gcd))
        {
            return new CatalogueSearchAnswer(CatalogueOutcome.NotFound, []);
        }
        if (source == LookupSources.Gcd)
        {
            return await SearchOneAsync(source, source, GcdParser.Api + "issues/" + recordId + "/", "application/json", GcdParser.ParseIssueHit, cancellationToken);
        }
        return await SearchOneAsync(LookupSources.Metron, LookupSources.Metron, "https://metron.cloud/api/issue/" + recordId + "/", "application/json",
            MetronParser.ParseIssueHit, cancellationToken);
    }

    /// <summary>The state of the KB's SRU interface (another host than its linked data), used by title searches only</summary>
    private const string KbSru = "KB_SRU";

    /// <summary>
    /// Searches a catalogue by title (docs/isbn-lookup.md, "Fetch details"): the DNB's, the BnF's and the Library of Congress' SRU
    /// interfaces; for the KB both its linked data and its SRU interface, at the same time, their records together; Metron by series
    /// and number (<see cref="SearchMetronAsync"/>). Unscored; the answers are not counted in the
    /// catalogues' health (a search finding nothing says nothing about the catalogue).
    /// </summary>
    public async Task<CatalogueSearchAnswer> SearchAsync(string source, CatalogueSearchQuery query, CancellationToken cancellationToken)
    {
        if (source == LookupSources.Metron)
        {
            return await SearchMetronAsync(query, cancellationToken);
        }
        var words = query.SearchWords();
        if (words.Count == 0)
        {
            return new CatalogueSearchAnswer(CatalogueOutcome.NotFound, []);
        }
        switch (source)
        {
            case LookupSources.Loc:
            {
                // the Library of Congress serves SRU over plain HTTP only (port 210): only the title words are sent, the answer is
                // parsed as untrusted
                var cql = string.Join(" and ", words.Select(w => "dc.title=" + w));
                return await SearchOneAsync(LookupSources.Loc, LookupSources.Loc,
                    "http://lx2.loc.gov:210/LCDB?version=1.1&operation=searchRetrieve&recordSchema=marcxml&maximumRecords=50&query=" + Uri.EscapeDataString(cql),
                    "application/xml", body => Marc21Parser.ParseAll(body, LookupSources.Loc), cancellationToken);
            }
            case LookupSources.Dnb:
            {
                var cql = string.Join(" and ", words.Select(w => "tit=" + w)) + " and mat=books";
                return await SearchOneAsync(LookupSources.Dnb, LookupSources.Dnb,
                    "https://services.dnb.de/sru/dnb?version=1.1&operation=searchRetrieve&recordSchema=MARC21-xml&maximumRecords=50&query=" + Uri.EscapeDataString(cql),
                    "application/xml", body => Marc21Parser.ParseAll(body), cancellationToken);
            }
            case LookupSources.Bnf:
            {
                var cql = $"bib.title all \"{string.Join(' ', words)}\" and bib.doctype any \"a\"";
                return await SearchOneAsync(LookupSources.Bnf, LookupSources.Bnf,
                    "https://catalogue.bnf.fr/api/SRU?version=1.2&operation=searchRetrieve&recordSchema=unimarcxchange&maximumRecords=50&query=" + Uri.EscapeDataString(cql),
                    "application/xml", UnimarcParser.ParseAll, cancellationToken);
            }
            case LookupSources.Kb:
            {
                // the linked data's filter runs over every title: only the three longest words, at least three letters long
                var linkedWords = words.Where(w => w.Length >= 3).Take(3).ToList();
                var linked = linkedWords.Count == 0 ? Task.FromResult(new CatalogueSearchAnswer(CatalogueOutcome.NotFound, []))
                    : SearchOneAsync(LookupSources.Kb, LookupSources.Kb, KbSparqlParser.Endpoint + "?query=" + Uri.EscapeDataString(KbSparqlParser.SearchQuery(linkedWords)),
                        "application/sparql-results+json", KbSparqlParser.ParseAll, cancellationToken);
                var sru = SearchOneAsync(KbSru, LookupSources.Kb, KbSruParser.SearchUrl(words), "application/xml", KbSruParser.ParseAll, cancellationToken);
                var answers = await Task.WhenAll(linked, sru);
                var hits = answers.SelectMany(a => a.Hits).ToList();
                if (hits.Count > 0 || answers.All(a => a.Outcome == CatalogueOutcome.NotFound))
                {
                    return new CatalogueSearchAnswer(hits.Count > 0 ? CatalogueOutcome.Found : CatalogueOutcome.NotFound, hits);
                }
                return answers.First(a => a.Outcome != CatalogueOutcome.NotFound);
            }
            default:
                return new CatalogueSearchAnswer(CatalogueOutcome.NotFound, []);
        }
    }

    /// <summary>One search request, paced and rate limited under <paramref name="stateName"/> like the ISBN lookups</summary>
    private async Task<CatalogueSearchAnswer> SearchOneAsync(string stateName, string source, string url, string accept, Func<Stream, List<CatalogueHit>> parse,
        CancellationToken cancellationToken)
    {
        var answer = await ListOneAsync(stateName, source, url, accept, parse, cancellationToken);
        return new CatalogueSearchAnswer(answer.Outcome, answer.Items, answer.RetryAfter, answer.Problem);
    }

    /// <summary>
    /// One request for a list (search hits, Metron's series or issues), paced and rate limited under <paramref name="stateName"/> like
    /// the ISBN lookups; not counted in the catalogue's health (an empty list says nothing about the catalogue)
    /// </summary>
    private async Task<CatalogueListAnswer<T>> ListOneAsync<T>(string stateName, string source, string url, string accept, Func<Stream, List<T>> parse,
        CancellationToken cancellationToken)
    {
        SourceState state;
        lock (_lock)
        {
            if (!_sources.TryGetValue(stateName, out state!))
            {
                state = _sources[stateName] = new SourceState();
            }
        }
        await state.Gate.WaitAsync(cancellationToken);
        try
        {
            UnblockForNewCredential(state, source);
            if (state.BlockedUntil > clock.GetUtcNow())
            {
                return new CatalogueListAnswer<T>(CatalogueOutcome.RateLimited, [], state.BlockedUntil, state.BlockedProblem);
            }
            List<T> items = [];
            var answer = await RequestAsync(state, source, "a search", url, cancellationToken, body =>
            {
                items = parse(body);
                return null;
            }, accept, Math.Max(_settings.TimeoutSeconds, SearchTimeoutSeconds));
            if (answer.Outcome == CatalogueOutcome.RateLimited)
            {
                Block(state, source, answer.RetryAfter, answer.Problem);
                Log(TraceLevel.Warning, $"Catalogue search: {source} asked to slow down ({answer.Problem ?? "rate limit"}); not asked again before {state.BlockedUntil:u}");
                return new CatalogueListAnswer<T>(CatalogueOutcome.RateLimited, [], state.BlockedUntil, answer.Problem);
            }
            if (answer.Outcome == CatalogueOutcome.Failed)
            {
                return new CatalogueListAnswer<T>(CatalogueOutcome.Failed, [], Problem: answer.Problem);
            }
            return new CatalogueListAnswer<T>(items.Count > 0 ? CatalogueOutcome.Found : CatalogueOutcome.NotFound, items);
        }
        finally
        {
            state.LastRequest = clock.GetTimestamp();
            state.Gate.Release();
        }
    }

    /// <summary>Most pages of a Metron list read for one answer (100 entries each)</summary>
    public const int MaxMetronPages = 10;

    /// <summary>Most pages of a Grand Comics Database issue list read for one answer (<see cref="GcdParser.PageSize"/> entries each: a weekly has thousands)</summary>
    public const int MaxGcdPages = 25;

    /// <summary>The most languages one volume search asks for (one request each)</summary>
    private const int MaxLanguages = 3;

    private static bool IsId(string id) => id.Length is > 0 and <= 12 && id.All(char.IsAsciiDigit);

    /// <summary>
    /// Searches Metron's series by name (docs/isbn-lookup.md, "Find in catalogue"): <c>/api/series/?name=</c> with the name's words
    /// (<see cref="CatalogueSearchSources.MetronSeriesWords"/>), at most 3 pages (300 volumes; the list is sorted by name, so the
    /// volumes named exactly like the series come early); nothing without a Metron account or a word to search
    /// </summary>
    public Task<CatalogueListAnswer<CatalogueVolume>> SearchVolumesAsync(string source, string name, CancellationToken cancellationToken) =>
        SearchVolumesAsync(source, name, CatalogueVolumeFilter.None, cancellationToken);

    /// <inheritdoc cref="SearchVolumesAsync(string, string, CancellationToken)" />
    /// <remarks>
    /// The Grand Comics Database (<c>/api/v2/series/?name=</c>) finds the name as part of a series' name, accents and case ignored, so
    /// it is asked for the name as written; one search per language of the filter, at most 3 pages each
    /// </remarks>
    public async Task<CatalogueListAnswer<CatalogueVolume>> SearchVolumesAsync(string source, string name, CatalogueVolumeFilter filter, CancellationToken cancellationToken)
    {
        if (source == LookupSources.Gcd)
        {
            return await SearchGcdVolumesAsync(name, filter, cancellationToken);
        }
        var words = CatalogueSearchSources.MetronSeriesWords(name);
        if (source != LookupSources.Metron || !HasMetronAccount(_settings) || words.Count == 0)
        {
            return new CatalogueListAnswer<CatalogueVolume>(CatalogueOutcome.NotFound, []);
        }
        return await PagesAsync(LookupSources.Metron, "https://metron.cloud/api/series/?name=" + Uri.EscapeDataString(string.Join(' ', words)), 3, body =>
        {
            var page = MetronParser.ParseSeriesList(body);
            return (page.Items, page.HasNext);
        }, cancellationToken);
    }

    private async Task<CatalogueListAnswer<CatalogueVolume>> SearchGcdVolumesAsync(string name, CatalogueVolumeFilter filter, CancellationToken cancellationToken)
    {
        var searched = BookRecords.Clean(name, CatalogueSearchQuery.MaxLength);
        if (searched is null || !searched.Any(char.IsLetterOrDigit))
        {
            return new CatalogueListAnswer<CatalogueVolume>(CatalogueOutcome.NotFound, []);
        }
        var url = $"{GcdParser.Api}series/?name={Uri.EscapeDataString(searched)}&page_size={GcdParser.PageSize}";
        var languages = filter.Languages.Where(l => l.Length == 2 && l.All(char.IsAsciiLetterLower)).Distinct().Take(MaxLanguages).Select(l => "&language=" + l).ToList();
        foreach (var year in filter.YearBegan is { } began ? new[] { "&year_began=" + began.ToString(CultureInfo.InvariantCulture), "" } : [""])
        {
            var volumes = new List<CatalogueVolume>();
            foreach (var language in languages.Count == 0 ? [""] : languages)
            {
                var answer = await PagesAsync(LookupSources.Gcd, url + language + year, 3, GcdParser.ParseSeriesList, cancellationToken);
                if (answer.Outcome is CatalogueOutcome.Failed or CatalogueOutcome.RateLimited)
                {
                    return answer;
                }
                volumes.AddRange(answer.Items);
            }
            if (volumes.Count > 0)
            {
                return new CatalogueListAnswer<CatalogueVolume>(CatalogueOutcome.Found, volumes);
            }
        }
        return new CatalogueListAnswer<CatalogueVolume>(CatalogueOutcome.NotFound, []);
    }

    /// <summary>
    /// The issues of a Metron series (<c>/api/issue/?series_id=</c>, docs/isbn-lookup.md "Find in catalogue"): 100 per request, at
    /// most <see cref="MaxMetronPages"/> requests; or of a Grand Comics Database series (<c>/api/v2/issues/?series=</c>), without its
    /// variants (reprints and other covers), <see cref="GcdParser.PageSize"/> per request, at most <see cref="MaxGcdPages"/>
    /// </summary>
    public async Task<CatalogueListAnswer<CatalogueIssue>> IssuesAsync(string source, string volumeId, CancellationToken cancellationToken)
    {
        if (!IsId(volumeId) || (source == LookupSources.Metron ? !HasMetronAccount(_settings) : source != LookupSources.Gcd))
        {
            return new CatalogueListAnswer<CatalogueIssue>(CatalogueOutcome.NotFound, []);
        }
        if (source == LookupSources.Gcd)
        {
            return await PagesAsync(source, $"{GcdParser.Api}issues/?series={volumeId}&variant_of=false&page_size={GcdParser.PageSize}", MaxGcdPages, GcdParser.ParseIssueList,
                cancellationToken);
        }
        return await PagesAsync(source, "https://metron.cloud/api/issue/?series_id=" + volumeId, MaxMetronPages, body =>
        {
            var page = MetronParser.ParseIssueList(body);
            return (page.Items, page.HasNext);
        }, cancellationToken);
    }

    /// <summary>The pages of a list of <paramref name="source"/>, one request each, while the answer says there is a next one (at most <paramref name="maxPages"/>)</summary>
    private async Task<CatalogueListAnswer<T>> PagesAsync<T>(string source, string url, int maxPages, Func<Stream, (List<T> Items, bool HasNext)> parse, CancellationToken cancellationToken)
    {
        var items = new List<T>();
        for (var page = 1; page <= maxPages; page++)
        {
            var more = false;
            var answer = await ListOneAsync(source, source, page == 1 ? url : url + "&page=" + page.ToString(CultureInfo.InvariantCulture),
                "application/json", body =>
                {
                    (var read, more) = parse(body);
                    return read;
                }, cancellationToken);
            if (answer.Outcome is CatalogueOutcome.Failed or CatalogueOutcome.RateLimited)
            {
                // half a list would place books wrongly or call issues missing: all or nothing
                return answer with { Items = [] };
            }
            items.AddRange(answer.Items);
            if (!more)
            {
                break;
            }
        }
        return new CatalogueListAnswer<T>(items.Count > 0 ? CatalogueOutcome.Found : CatalogueOutcome.NotFound, items);
    }

    /// <summary>Largest cover image read (Metron's are about 100 to 500 KiB)</summary>
    public const int MaxCoverBytes = 4 * 1024 * 1024;

    // cover images come from a CDN, not the API: not paced with the API, but only two at a time
    private readonly SemaphoreSlim _coverGate = new(2, 2);

    /// <summary>
    /// A catalogue's cover image (docs/isbn-lookup.md, "Find in catalogue"): only an https URL on Metron's image host
    /// (<see cref="MetronParser.ImageHost"/>), no redirects to another host, at most <see cref="MaxCoverBytes"/>; null otherwise or
    /// when it cannot be read. Not paced with the API (the images are on a CDN), two at a time.
    /// </summary>
    public async Task<byte[]?> CoverImageAsync(string source, string url, CancellationToken cancellationToken)
    {
        if (source != LookupSources.Metron || !MetronParser.IsImageUrl(url))
        {
            return null;
        }
        await _coverGate.WaitAsync(cancellationToken);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_settings.TimeoutSeconds, 1, 300)));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent());
            using var response = await SendFollowingRedirectsAsync(request, timeout.Token);
            if (response is null || !response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxCoverBytes)
            {
                return null;
            }
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var memory = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                if (memory.Length + read > MaxCoverBytes)
                {
                    return null;
                }
                memory.Write(buffer, 0, read);
            }
            return memory.ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            Log(TraceLevel.Verbose, $"A catalogue cover could not be read: {exception.Message}");
            return null;
        }
        finally
        {
            _coverGate.Release();
        }
    }

    private string? Url(string source, string isbn) => source switch
    {
        LookupSources.Dnb => $"https://services.dnb.de/sru/dnb?version=1.1&operation=searchRetrieve&query=num%3D{isbn}&recordSchema=MARC21-xml&maximumRecords=5",
        LookupSources.Kb => KbSparqlParser.Endpoint + "?query=" + Uri.EscapeDataString(KbSparqlParser.Query(isbn)),
        LookupSources.Bnf => $"https://catalogue.bnf.fr/api/SRU?version=1.2&operation=searchRetrieve&query=bib.isbn%20all%20%22{isbn}%22&recordSchema=unimarcxchange&maximumRecords=5",
        // the Library of Congress serves SRU over plain HTTP only (port 210): only the ISBN is sent, the answer is parsed as untrusted
        LookupSources.Loc => $"http://lx2.loc.gov:210/LCDB?version=1.1&operation=searchRetrieve&query=bath.isbn%3D{isbn}&recordSchema=marcxml&maximumRecords=5",
        // with the ISBN-10 too: editions imported from older sources often hold only that
        LookupSources.OpenLibrary => $"https://openlibrary.org/api/books?bibkeys=ISBN:{isbn}"
            + (KbSparqlParser.Isbn10(isbn) is { } ten ? ",ISBN:" + ten : "") + "&jscmd=data&format=json",
        LookupSources.GoogleBooks => $"https://www.googleapis.com/books/v1/volumes?q=isbn:{isbn}&maxResults=5"
            + (string.IsNullOrWhiteSpace(_settings.GoogleBooksApiKey) ? "" : "&key=" + Uri.EscapeDataString(_settings.GoogleBooksApiKey.Trim())),
        _ => null,
    };

    /// <summary>Waits until the catalogue's least interval between two requests has passed since its last one</summary>
    private async Task PaceAsync(SourceState state, string source, CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(0, _settings.RequestIntervalMilliseconds));
        if (source == LookupSources.Metron && interval < MetronInterval)
        {
            interval = MetronInterval;
        }
        if (state.AskedBefore && clock.GetElapsedTime(state.LastRequest) is var since && since < interval)
        {
            await Task.Delay(interval - since, clock, cancellationToken);
        }
        state.AskedBefore = true;
        state.LastRequest = clock.GetTimestamp();
    }

    /// <summary>Why Metron is blocked when it refused the account (401, 403)</summary>
    public const string MetronSignInRefused = "sign-in refused: check the Metron API token";

    /// <summary>Why the Grand Comics Database is blocked when it refused the account (401)</summary>
    public const string GcdSignInRefused = "sign-in refused: check the comics.org account";

    /// <summary>Why the Grand Comics Database asks to wait while no account is configured: its few requests an hour are used up</summary>
    public const string GcdNeedsAccount = "hourly limit without an account used up";

    /// <summary>Why Google Books is blocked when it refused the configured API key (400 "API key not valid", 403 for a restricted key)</summary>
    public const string GoogleKeyRefused = "API key refused: check the Google Books API key";

    /// <summary>
    /// The account or key a catalogue is asked with, when a refusal of it blocks the catalogue until another one is entered
    /// (Metron's and comics.org's account, the Google Books API key); null for the other catalogues
    /// </summary>
    private string? Credential(string source) => source switch
    {
        LookupSources.Metron => MetronAccount(),
        LookupSources.Gcd => _settings.GcdUsername?.Trim() + "\n" + _settings.GcdPassword,
        LookupSources.GoogleBooks => "key\n" + (_settings.GoogleBooksApiKey?.Trim() ?? ""),
        _ => null,
    };

    /// <summary>Blocks the catalogue (guarded by its gate); a refused account or key is remembered, so that entering another one ends the block</summary>
    private void Block(SourceState state, string source, DateTimeOffset? until, string? problem)
    {
        state.BlockedUntil = until ?? clock.GetUtcNow() + MinBackoff;
        state.BlockedProblem = problem;
        state.BlockedFor = problem is MetronSignInRefused or GcdSignInRefused or GcdNeedsAccount or GoogleKeyRefused ? Credential(source) : null;
    }

    /// <summary>Ends the block of a refused account or key once an admin has entered another one (guarded by the catalogue's gate)</summary>
    private void UnblockForNewCredential(SourceState state, string source)
    {
        if (state.BlockedFor is { } blockedFor && blockedFor != Credential(source))
        {
            state.BlockedUntil = default;
            state.BlockedFor = null;
            state.BlockedProblem = null;
        }
    }

    private string MetronAccount() => HasMetronToken(_settings)
        ? "token\n" + _settings.MetronApiToken!.Trim()
        : (_settings.MetronUsername?.Trim() ?? "") + "\n" + _settings.MetronPassword;

    /// <summary>
    /// Asks Metron about an issue UPC (or an ISBN): the issue list by the exact code (<c>upc</c>, or <c>isbn</c>); for a UPC that it
    /// does not know, by the code without the add-on's cover and printing digits (<c>upc_starts_with</c>: another cover or printing of
    /// the same issue); then the first issue found. Two or three requests, each paced like any other.
    /// </summary>
    private async Task<CatalogueAnswer> MetronAsync(SourceState state, string code, CancellationToken cancellationToken)
    {
        const string api = "https://metron.cloud/api/issue/";
        var upc = IssueCodes.Upc(code);
        List<string> searches = upc is null ? [api + "?isbn=" + code] : [api + "?upc=" + upc, api + "?upc_starts_with=" + IssueCodes.IssuePrefix(code)];
        foreach (var search in searches)
        {
            long? id = null;
            var list = await RequestAsync(state, LookupSources.Metron, code, search, cancellationToken, body =>
            {
                id = MetronParser.ParseList(body);
                return null;
            });
            if (list.Outcome is CatalogueOutcome.Failed or CatalogueOutcome.RateLimited)
            {
                return list;
            }
            if (id is { } issue)
            {
                return await RequestAsync(state, LookupSources.Metron, code, api + issue.ToString(CultureInfo.InvariantCulture) + "/", cancellationToken,
                    MetronParser.ParseIssue);
            }
        }
        return new CatalogueAnswer(CatalogueOutcome.NotFound);
    }

    private async Task<CatalogueAnswer> RequestAsync(SourceState state, string source, string isbn, string url, CancellationToken cancellationToken,
        Func<Stream, BookRecord?>? parse = null, string? accept = null, int? timeoutSeconds = null)
    {
        await PaceAsync(state, source, cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds ?? _settings.TimeoutSeconds, 1, 300)));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent());
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept ?? source switch
            {
                LookupSources.Dnb or LookupSources.Bnf or LookupSources.Loc => "application/xml",
                LookupSources.Kb => "application/sparql-results+json",
                _ => "application/json",
            }));
            if (source == LookupSources.Metron)
            {
                // an API token as a Bearer header (what Metron's own client sends), else the older HTTP Basic authentication;
                // only to metron.cloud over HTTPS (redirects stay on the host)
                request.Headers.Authorization = HasMetronToken(_settings)
                    ? new AuthenticationHeaderValue("Bearer", _settings.MetronApiToken!.Trim())
                    : new AuthenticationHeaderValue("Basic",
                        Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(_settings.MetronUsername!.Trim() + ":" + _settings.MetronPassword)));
            }
            else if (source == LookupSources.Gcd && HasGcdAccount(_settings))
            {
                // only to www.comics.org over HTTPS (redirects stay on the host); a token would have to be made with the password as well
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(_settings.GcdUsername!.Trim() + ":" + _settings.GcdPassword)));
            }
            using var response = await SendFollowingRedirectsAsync(request, timeout.Token);
            if (response is null)
            {
                Log(TraceLevel.Info, $"ISBN lookup: {source} redirected the request for {isbn} to another host; not followed");
                return new CatalogueAnswer(CatalogueOutcome.Failed, Problem: "redirected to another host");
            }
            if (source == LookupSources.Metron && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                // every further request would be refused too: not asked again before another account is entered (or 6 hours pass)
                return new CatalogueAnswer(CatalogueOutcome.RateLimited, RetryAfter: clock.GetUtcNow() + MaxBackoff, Problem: MetronSignInRefused);
            }
            if (source == LookupSources.Gcd && response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new CatalogueAnswer(CatalogueOutcome.RateLimited, RetryAfter: clock.GetUtcNow() + MaxBackoff, Problem: GcdSignInRefused);
            }
            if (source == LookupSources.GoogleBooks && response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden
                && !string.IsNullOrWhiteSpace(_settings.GoogleBooksApiKey) && RefusesKey(await ReadStartAsync(response, timeout.Token)))
            {
                // a wrong API key (400 "API key not valid", reason API_KEY_INVALID) or one that may not use the Books API (403): every
                // further request would be refused too, so Google is not asked again before another key is entered (or 6 hours pass)
                return new CatalogueAnswer(CatalogueOutcome.RateLimited, RetryAfter: clock.GetUtcNow() + MaxBackoff, Problem: GoogleKeyRefused);
            }
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable
                || (source == LookupSources.GoogleBooks && response.StatusCode == HttpStatusCode.Forbidden))
            {
                // Google Books answers its daily quota with 429 "Quota exceeded ... 'Queries per day'" and no Retry-After: asking
                // again in minutes only spends requests (without an API key the shared quota is often 0)
                var daily = source == LookupSources.GoogleBooks
                    && (response.StatusCode == HttpStatusCode.Forbidden || SaysPerDay(await ReadStartAsync(response, timeout.Token)));
                return new CatalogueAnswer(CatalogueOutcome.RateLimited, RetryAfter: RetryAfter(response, daily),
                    Problem: daily ? "daily quota used up"
                        : source == LookupSources.Gcd && response.StatusCode == HttpStatusCode.TooManyRequests && !HasGcdAccount(_settings) ? GcdNeedsAccount : null);
            }
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new CatalogueAnswer(CatalogueOutcome.NotFound);
            }
            if (!response.IsSuccessStatusCode)
            {
                Log(TraceLevel.Info, $"ISBN lookup: {source} answered {(int)response.StatusCode} for {isbn}");
                return new CatalogueAnswer(CatalogueOutcome.Failed, Problem: $"HTTP {(int)response.StatusCode}");
            }
            if (response.Content.Headers.ContentLength > MaxAnswerBytes)
            {
                return new CatalogueAnswer(CatalogueOutcome.Failed, Problem: "answer too large", Unreadable: true);
            }
            await using var body = new MemoryStream();
            await using (var stream = await response.Content.ReadAsStreamAsync(timeout.Token))
            {
                var buffer = new byte[16 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    if (body.Length + read > MaxAnswerBytes)
                    {
                        Log(TraceLevel.Info, $"ISBN lookup: the answer of {source} for {isbn} is too large");
                        return new CatalogueAnswer(CatalogueOutcome.Failed, Problem: "answer too large", Unreadable: true);
                    }
                    body.Write(buffer, 0, read);
                }
            }
            body.Position = 0;
            var record = parse is not null ? parse(body) : source switch
            {
                LookupSources.Dnb or LookupSources.Loc => Marc21Parser.Parse(body, isbn, source),
                LookupSources.Bnf => UnimarcParser.Parse(body, isbn),
                LookupSources.Kb => KbSparqlParser.Parse(body, isbn),
                LookupSources.OpenLibrary => OpenLibraryParser.Parse(body, isbn),
                _ => GoogleBooksParser.Parse(body, isbn),
            };
            // a parser that only reads a list (Metron's search) returns null: the caller goes on
            return record is null || record.IsEmpty ? new CatalogueAnswer(CatalogueOutcome.NotFound) : new CatalogueAnswer(CatalogueOutcome.Found, record);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Log(TraceLevel.Info, $"ISBN lookup: {source} did not answer in time for {isbn}");
            return new CatalogueAnswer(CatalogueOutcome.Failed, Problem: "no answer in time");
        }
        catch (Exception exception) when (exception is XmlException or JsonException)
        {
            Log(TraceLevel.Info, $"ISBN lookup: the answer of {source} about {isbn} could not be read: {exception.Message}");
            return new CatalogueAnswer(CatalogueOutcome.Failed, Problem: "unreadable answer: " + Truncate(exception.Message), Unreadable: true);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            Log(TraceLevel.Info, $"ISBN lookup: {source} could not be asked about {isbn}: {exception.Message}");
            return new CatalogueAnswer(CatalogueOutcome.Failed, Problem: Truncate(exception.Message));
        }
    }

    /// <summary>Redirects followed at most per request</summary>
    public const int MaxRedirects = 3;

    /// <summary>
    /// Sends the request and follows up to <see cref="MaxRedirects"/> redirects, but only to the same host with the same scheme or
    /// from HTTP to HTTPS (never to another host, never down to HTTP). Null when a redirect leaves those bounds; the last response
    /// otherwise (a redirect without a usable Location is returned as it is, and then fails as a non-success status).
    /// </summary>
    private async Task<HttpResponseMessage?> SendFollowingRedirectsAsync(HttpRequestMessage first, CancellationToken cancellationToken)
    {
        var request = first;
        var origin = first.RequestUri!;
        for (var hop = 0; ; hop++)
        {
            var response = await transport.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) || response.Headers.Location is not { } location)
            {
                return response;
            }
            response.Dispose();
            var target = location.IsAbsoluteUri ? location : new Uri(request.RequestUri!, location);
            var allowed = hop < MaxRedirects
                && string.Equals(target.Host, origin.Host, StringComparison.OrdinalIgnoreCase)
                && (target.Scheme == Uri.UriSchemeHttps || (target.Scheme == Uri.UriSchemeHttp && origin.Scheme == Uri.UriSchemeHttp))
                && string.IsNullOrEmpty(target.UserInfo);
            if (!allowed)
            {
                return null;
            }
            var next = new HttpRequestMessage(HttpMethod.Get, target);
            foreach (var header in first.Headers)
            {
                next.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
            if (!ReferenceEquals(request, first))
            {
                request.Dispose();
            }
            request = next;
        }
    }

    private static string Truncate(string text) => text.Length <= 200 ? text : text[..200] + "…";

    /// <summary>Whether a rate-limit answer names a daily quota</summary>
    private static bool SaysPerDay(string text) =>
        text.Contains("per day", StringComparison.OrdinalIgnoreCase) || text.Contains("PerDay", StringComparison.Ordinal);

    /// <summary>
    /// Whether Google's error answer refuses the API key itself: <c>API_KEY_INVALID</c> ("API key not valid"), a key restricted to
    /// other services, addresses or referrers (<c>API_KEY_SERVICE_BLOCKED</c>, <c>API_KEY_IP_ADDRESS_BLOCKED</c>, ...), or a project
    /// without the Books API (<c>SERVICE_DISABLED</c>); not a used-up quota
    /// </summary>
    internal static bool RefusesKey(string text) =>
        !SaysPerDay(text) && (text.Contains("API_KEY_", StringComparison.Ordinal) || text.Contains("API key", StringComparison.OrdinalIgnoreCase)
            || text.Contains("SERVICE_DISABLED", StringComparison.Ordinal));

    /// <summary>The start of an error answer's body (its first 4 KB), empty when it cannot be read</summary>
    private static async Task<string> ReadStartAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var buffer = new byte[4096];
            var length = 0;
            int read;
            while (length < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken)) > 0)
            {
                length += read;
            }
            return System.Text.Encoding.UTF8.GetString(buffer, 0, length);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        {
            return "";
        }
    }

    private DateTimeOffset RetryAfter(HttpResponseMessage response, bool daily = false)
    {
        var now = clock.GetUtcNow();
        var wait = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - now,
            // Google Books' daily quota: try again much later
            _ => daily ? MaxBackoff : MinBackoff * 10,
        };
        return now + (wait < MinBackoff ? MinBackoff : wait > MaxBackoff ? MaxBackoff : wait);
    }

    private string UserAgent()
    {
        var agent = $"{product.Name}/{product.Version} (+{product.Url}";
        var contact = _settings.ContactEmail?.Trim();
        if (!string.IsNullOrEmpty(contact) && contact.Length <= 200 && contact.Contains('@') && contact.All(c => c > ' ' && c < 127 && c is not '(' and not ')'))
        {
            agent += "; " + contact;
        }
        return agent + ")";
    }

    private void Log(TraceLevel level, FormattableString message) => log?.Invoke(level, message.ToString(CultureInfo.InvariantCulture));
}

/// <summary>The program that asks the catalogues, for the User-Agent: <c>Name/Version (+Url)</c></summary>
/// <param name="Version">Without build metadata ("1.2.3")</param>
public sealed record CatalogueProduct(string Name, string Version, string Url);
