using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Xml;
using StripWolf.Server.Configuration;
using StripWolf.Server.Core.IO;
using StripWolf.Server.Core.Lookup;
using StripWolf.Server.Core.Metadata;
using StripWolf.Server.Endpoints;

namespace StripWolf.Server.IsbnLookup;

/// <summary>The HTTP connection to the catalogues (replaceable in tests)</summary>
public sealed class CatalogueTransport(HttpMessageHandler handler) : IDisposable
{
    /// <summary>The real network: pooled connections renewed every few minutes (DNS changes), compressed answers, the system proxy</summary>
    public CatalogueTransport() : this(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 3,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    })
    {
    }

    public HttpClient Http { get; } = new(handler) { Timeout = Timeout.InfiniteTimeSpan };

    public void Dispose() => Http.Dispose();
}

/// <summary>What a catalogue answered</summary>
public enum CatalogueOutcome
{
    /// <summary>It knows the ISBN</summary>
    Found,

    /// <summary>It does not know the ISBN</summary>
    NotFound,

    /// <summary>It could not be asked (network, timeout, an error status, an answer that cannot be read)</summary>
    Failed,

    /// <summary>It asked us to slow down (429, 503 with Retry-After): further requests wait until <see cref="CatalogueAnswer.RetryAfter"/></summary>
    RateLimited,
}

public sealed record CatalogueAnswer(CatalogueOutcome Outcome, BookRecord? Record = null, DateTimeOffset? RetryAfter = null);

/// <summary>
/// Asks one catalogue about one ISBN (docs/isbn-lookup.md): Deutsche Nationalbibliothek (SRU, MARC21-xml), Bibliothèque nationale
/// de France (SRU, UNIMARC), Library of Congress (SRU, MARCXML), Open Library (Books API) or Google Books (volumes API). Which ones,
/// and in which order, depends on the ISBN's registration group (<see cref="IsbnSourceGroups"/>). One request at a time per catalogue, at least <see cref="IsbnLookupSettings.RequestIntervalMilliseconds"/>
/// apart; a catalogue that answered 429 or 503 is not asked again before its Retry-After (at least a minute). Answers are bounded
/// (<see cref="MaxAnswerBytes"/>) and parsed without DTDs or reflection. The User-Agent names the server and, when configured, a
/// contact address (Open Library asks for one); nothing else about the server or its users is sent, only the ISBN.
/// </summary>
public sealed class CatalogueClient(CatalogueTransport transport, StripWolfOptions options, TimeProvider clock, ILogger<CatalogueClient> logger)
{
    /// <summary>Larger answers are refused (a catalogue record is a few KiB)</summary>
    public const int MaxAnswerBytes = 2 * 1024 * 1024;

    private static readonly TimeSpan MinBackoff = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(6);

    private readonly IsbnLookupSettings _settings = options.IsbnLookup;
    private readonly Dictionary<string, SourceState> _sources = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    private sealed class SourceState
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public long LastRequest;
        public bool Asked;
        public DateTimeOffset BlockedUntil;
    }

    private IsbnSourceGroups? _groups;

    /// <summary>The configured catalogue lists by ISBN registration group (unknown names left out, logged once)</summary>
    public IsbnSourceGroups Groups => _groups ??= Configured();

    /// <summary>The catalogues to ask about <paramref name="isbn"/>, in order</summary>
    public IReadOnlyList<string> SourcesFor(string isbn) => Groups.For(isbn);

    private IsbnSourceGroups Configured()
    {
        var fallback = _settings.Sources.Count == 0 ? LookupSources.Default : Known(_settings.Sources, "Sources");
        var overrides = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (prefix, sources) in _settings.SourcesByGroup)
        {
            if (IsbnSourceGroups.NormalizePrefix(prefix) is null)
            {
                logger.LogWarning("Ignoring StripWolf:IsbnLookup:SourcesByGroup:{Prefix}: not an ISBN prefix (like 9783 or 978-3)", prefix);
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
            if (LookupSources.Parse(value) is not { } source)
            {
                logger.LogWarning("Unknown ISBN lookup source {Source} in StripWolf:IsbnLookup:{Key} (known: {Known})", value, key, string.Join(", ", LookupSources.All));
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
            return _sources.TryGetValue(source, out var state) && state.BlockedUntil > clock.GetUtcNow() ? state.BlockedUntil : null;
        }
    }

    /// <summary>Asks <paramref name="source"/> about <paramref name="isbn"/> (ISBN-13 digits)</summary>
    public async Task<CatalogueAnswer> LookupAsync(string source, string isbn, CancellationToken cancellationToken)
    {
        if (!Isbn.IsIsbn13(isbn) || Url(source, isbn) is not { } url)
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
            if (state.BlockedUntil > clock.GetUtcNow())
            {
                return new CatalogueAnswer(CatalogueOutcome.RateLimited, RetryAfter: state.BlockedUntil);
            }
            var interval = TimeSpan.FromMilliseconds(Math.Max(0, _settings.RequestIntervalMilliseconds));
            if (state.Asked && clock.GetElapsedTime(state.LastRequest) is var since && since < interval)
            {
                await Task.Delay(interval - since, clock, cancellationToken);
            }
            state.Asked = true;
            state.LastRequest = clock.GetTimestamp();
            var answer = await RequestAsync(source, isbn, url, cancellationToken);
            if (answer.Outcome == CatalogueOutcome.RateLimited)
            {
                state.BlockedUntil = answer.RetryAfter ?? clock.GetUtcNow() + MinBackoff;
                logger.LogWarning("ISBN lookup: {Source} asked to slow down; not asked again before {Until:u}", source, state.BlockedUntil);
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

    private string? Url(string source, string isbn) => source switch
    {
        LookupSources.Dnb => $"https://services.dnb.de/sru/dnb?version=1.1&operation=searchRetrieve&query=num%3D{isbn}&recordSchema=MARC21-xml&maximumRecords=5",
        LookupSources.Bnf => $"https://catalogue.bnf.fr/api/SRU?version=1.2&operation=searchRetrieve&query=bib.isbn%20all%20%22{isbn}%22&recordSchema=unimarcxchange&maximumRecords=5",
        // the Library of Congress serves SRU over plain HTTP only (port 210): only the ISBN is sent, the answer is parsed as untrusted
        LookupSources.Loc => $"http://lx2.loc.gov:210/LCDB?version=1.1&operation=searchRetrieve&query=bath.isbn%3D{isbn}&recordSchema=marcxml&maximumRecords=5",
        LookupSources.OpenLibrary => $"https://openlibrary.org/api/books?bibkeys=ISBN:{isbn}&jscmd=data&format=json",
        LookupSources.GoogleBooks => $"https://www.googleapis.com/books/v1/volumes?q=isbn:{isbn}&maxResults=5"
            + (string.IsNullOrWhiteSpace(_settings.GoogleBooksApiKey) ? "" : "&key=" + Uri.EscapeDataString(_settings.GoogleBooksApiKey.Trim())),
        _ => null,
    };

    private async Task<CatalogueAnswer> RequestAsync(string source, string isbn, string url, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_settings.TimeoutSeconds, 1, 300)));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent());
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(source is LookupSources.Dnb or LookupSources.Bnf or LookupSources.Loc ? "application/xml" : "application/json"));
            using var response = await transport.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable
                || (source == LookupSources.GoogleBooks && response.StatusCode == HttpStatusCode.Forbidden))
            {
                return new CatalogueAnswer(CatalogueOutcome.RateLimited, RetryAfter: RetryAfter(response));
            }
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new CatalogueAnswer(CatalogueOutcome.NotFound);
            }
            if (!response.IsSuccessStatusCode)
            {
                logger.LogInformation("ISBN lookup: {Source} answered {Status} for {Isbn}", source, (int)response.StatusCode, isbn);
                return new CatalogueAnswer(CatalogueOutcome.Failed);
            }
            if (response.Content.Headers.ContentLength > MaxAnswerBytes)
            {
                return new CatalogueAnswer(CatalogueOutcome.Failed);
            }
            await using var body = new PooledBufferStream();
            await using (var stream = await response.Content.ReadAsStreamAsync(timeout.Token))
            {
                var buffer = new byte[16 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
                {
                    if (body.Length + read > MaxAnswerBytes)
                    {
                        logger.LogInformation("ISBN lookup: the answer of {Source} for {Isbn} is too large", source, isbn);
                        return new CatalogueAnswer(CatalogueOutcome.Failed);
                    }
                    body.Write(buffer, 0, read);
                }
            }
            body.Position = 0;
            var record = source switch
            {
                LookupSources.Dnb or LookupSources.Loc => Marc21Parser.Parse(body, isbn, source),
                LookupSources.Bnf => UnimarcParser.Parse(body, isbn),
                LookupSources.OpenLibrary => OpenLibraryParser.Parse(body, isbn),
                _ => GoogleBooksParser.Parse(body, isbn),
            };
            return record is null || record.IsEmpty ? new CatalogueAnswer(CatalogueOutcome.NotFound) : new CatalogueAnswer(CatalogueOutcome.Found, record);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("ISBN lookup: {Source} did not answer in time for {Isbn}", source, isbn);
            return new CatalogueAnswer(CatalogueOutcome.Failed);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or XmlException or JsonException)
        {
            logger.LogInformation("ISBN lookup: {Source} could not be asked about {Isbn}: {Reason}", source, isbn, exception.Message);
            return new CatalogueAnswer(CatalogueOutcome.Failed);
        }
    }

    private DateTimeOffset RetryAfter(HttpResponseMessage response)
    {
        var now = clock.GetUtcNow();
        var wait = response.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - now,
            // Google Books' daily quota: try again much later
            _ => response.StatusCode == HttpStatusCode.Forbidden ? MaxBackoff : MinBackoff * 10,
        };
        return now + (wait < MinBackoff ? MinBackoff : wait > MaxBackoff ? MaxBackoff : wait);
    }

    private string UserAgent()
    {
        var version = UserEndpoints.Version;
        var plus = version.IndexOf('+');
        var agent = $"StripWolf-Server/{(plus > 0 ? version[..plus] : version)} (+https://github.com/dapplo/StripWolf-Server";
        var contact = _settings.ContactEmail?.Trim();
        if (!string.IsNullOrEmpty(contact) && contact.Length <= 200 && contact.Contains('@') && contact.All(c => c > ' ' && c < 127 && c is not '(' and not ')'))
        {
            agent += "; " + contact;
        }
        return agent + ")";
    }
}
