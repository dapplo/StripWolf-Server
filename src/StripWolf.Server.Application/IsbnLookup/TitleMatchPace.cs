namespace StripWolf.Server.Application.IsbnLookup;

/// <summary>
/// How often the background title search (<see cref="TitleMatchService"/>) may ask each catalogue, across all libraries: at least
/// <see cref="IsbnLookupSettings.TitleMatchIntervalSeconds"/> apart; every refusal (a rate limit) or failure doubles the spacing, up to
/// <see cref="MaxDoublings"/> times, and the next search waits for the end of the catalogue's block plus that spacing, so the ISBN
/// lookups and a person's "Fetch details" get the catalogue back first; every answer halves it again. In memory only: after a restart
/// the search starts at the plain interval. Thread safe.
/// </summary>
public sealed class TitleMatchPace(StripWolfOptions options, TimeProvider clock)
{
    /// <summary>The spacing grows to at most 2^6 = 64 intervals (64 minutes with the default of one minute)</summary>
    public const int MaxDoublings = 6;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, (DateTimeOffset Next, int Doublings)> _sources = new(StringComparer.Ordinal);

    private TimeSpan Interval => TimeSpan.FromSeconds(Math.Max(1, options.IsbnLookup.TitleMatchIntervalSeconds));

    /// <summary>The current least time between two searches in <paramref name="source"/></summary>
    public TimeSpan Spacing(string source)
    {
        lock (_lock)
        {
            return Interval * (1 << (_sources.TryGetValue(source, out var state) ? state.Doublings : 0));
        }
    }

    /// <summary>
    /// When <paramref name="source"/> may be searched next: after the spacing since its last search, and when it is blocked
    /// (<paramref name="blockedUntil"/>, a rate limit of anyone's request) not before the spacing after the block's end
    /// </summary>
    public DateTimeOffset NextAt(string source, DateTimeOffset? blockedUntil)
    {
        var next = DateTimeOffset.MinValue;
        lock (_lock)
        {
            if (_sources.TryGetValue(source, out var state))
            {
                next = state.Next;
            }
        }
        return blockedUntil is { } until && until + Spacing(source) > next ? until + Spacing(source) : next;
    }

    /// <summary>Notes a search in <paramref name="source"/> and how it went (<paramref name="retryAfter"/>: the end of a rate limit)</summary>
    public void Searched(string source, CatalogueOutcome outcome, DateTimeOffset? retryAfter)
    {
        var now = clock.GetUtcNow();
        lock (_lock)
        {
            var doublings = _sources.TryGetValue(source, out var state) ? state.Doublings : 0;
            doublings = outcome is CatalogueOutcome.RateLimited or CatalogueOutcome.Failed ? Math.Min(doublings + 1, MaxDoublings) : Math.Max(doublings - 1, 0);
            var spacing = Interval * (1 << doublings);
            var from = outcome == CatalogueOutcome.RateLimited && retryAfter is { } until && until > now ? until : now;
            _sources[source] = (from + spacing, doublings);
        }
    }
}
