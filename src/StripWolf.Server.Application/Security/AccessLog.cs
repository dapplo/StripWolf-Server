using System.Net;
using System.Net.Sockets;
using StripWolf.Server.Application.Persistence;

namespace StripWolf.Server.Application.Security;

/// <summary>One request without a signed-in user, as the web layer saw it when the answer was written</summary>
/// <param name="Address">The client's address (after the trusted forwarded headers)</param>
/// <param name="Method">The HTTP method</param>
/// <param name="Path">The path without the query (untrusted: shortened and cleaned by <see cref="AccessLog"/>)</param>
/// <param name="Status">The status code of the answer</param>
/// <param name="UserAgent">The User-Agent header, or null</param>
/// <param name="FailedSignIn">Wrong credentials, or a sign-in refused because of earlier failures</param>
/// <param name="Account">The account name a failed sign-in tried, or null</param>
public sealed record AccessRequest(IPAddress? Address, string Method, string Path, int Status, string? UserAgent, bool FailedSignIn, string? Account);

/// <summary>Where an address is, for the admin's eyes (<see cref="AccessLog.NetworkOf"/>)</summary>
public static class AccessNetworks
{
    /// <summary>The server's own machine (127.0.0.1, ::1)</summary>
    public const string Loopback = "LOOPBACK";

    /// <summary>172.16.0.0/12: Docker's networks (the NAS itself through Docker's gateway, another container), sometimes a home network</summary>
    public const string Docker = "DOCKER";

    /// <summary>10.0.0.0/8, 192.168.0.0/16, link-local, IPv6 unique local and link-local: the home network</summary>
    public const string Local = "LOCAL";

    /// <summary>100.64.0.0/10: Tailscale or the internet provider's shared address space</summary>
    public const string SharedSpace = "SHARED";

    /// <summary>Everything else: the internet</summary>
    public const string Internet = "INTERNET";
}

/// <summary>What one address did over the chosen days (<see cref="AccessLog.SummaryAsync"/>)</summary>
/// <param name="IntervalSeconds">The typical time between two visits on days with more than one (a checker's rhythm), or null</param>
/// <param name="BlockedSeconds">How long sign-ins from this address are refused right now (<see cref="LoginThrottle"/>), or null</param>
public sealed record AccessAddressSummary(
    string Address,
    string Network,
    DateTime FirstSeen,
    DateTime LastSeen,
    int Days,
    long Requests,
    long Visits,
    long FailedSignIns,
    long Denied,
    long NotFound,
    bool SignedIn,
    string? UserAgent,
    string? Account,
    IReadOnlyList<AccessPath> Paths,
    long UnlistedRequests,
    double? IntervalSeconds,
    int? BlockedSeconds);

/// <summary>
/// Notes who uses the server without being signed in (docs/access-log.md): every request the authentication did not give a user,
/// failed sign-ins in particular, kept as one row per address and UTC day (<see cref="AccessAttemptDay"/>) with counters, the first
/// and last request, the latest User-Agent and the paths asked for. A signed-in user's requests are never noted, only that the
/// address signed in (<see cref="NoteSignedIn"/>). Requests are counted in memory and written by <see cref="AccessLogWriter"/> once a
/// minute, so a scanner sending thousands of requests costs no database write per request. Bounded everywhere: addresses in memory
/// (<see cref="MaxPending"/>), paths per row (<see cref="MaxPaths"/>), rows (<see cref="MaxRows"/>) and days
/// (<see cref="AccessLogSettings.RetentionDays"/>). <see cref="AccessLogSettings.Enabled"/> false: nothing is noted.
/// </summary>
public sealed class AccessLog(IAccessAttemptRepository repository, StripWolfOptions options, LoginThrottle throttle, TimeProvider clock, ILogger<AccessLog> logger)
{
    /// <summary>Distinct paths kept per address and day</summary>
    public const int MaxPaths = 12;

    /// <summary>Addresses counted in memory between two writes; requests of further addresses are dropped (and logged)</summary>
    public const int MaxPending = 5000;

    /// <summary>Rows kept in the database at most (the oldest go first)</summary>
    public const int MaxRows = 20_000;

    /// <summary>Requests closer together than this are one visit (a browser loading the client makes dozens)</summary>
    public static readonly TimeSpan VisitGap = TimeSpan.FromSeconds(30);

    private const int MaxPathLength = 120;
    private const int MaxAgentLength = 120;
    private const int MaxAccountLength = 100;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Pending> _pending = new(StringComparer.Ordinal);
    private readonly List<AccessAttemptDay> _closed = [];
    private readonly HashSet<string> _signedIn = new(StringComparer.Ordinal);
    private readonly HashSet<(DateOnly, string)> _signedInToWrite = [];
    private DateOnly _day;
    private long _dropped;

    private sealed class Pending(DateTime first)
    {
        public DateTime LastSeen = first;
        public DateTime? DeltaFirst;
        public DateTime DeltaLast;
        public long Requests, Visits, FailedSignIns, Denied, NotFound, Unlisted;
        public bool SignedIn;
        public string? UserAgent, Account;
        public readonly Dictionary<string, AccessPath> Paths = new(StringComparer.Ordinal);
        public bool Dirty => DeltaFirst is not null;
    }

    /// <summary>True while requests are noted (<see cref="AccessLogSettings.Enabled"/>, a live setting)</summary>
    public bool Enabled => options.AccessLog.Enabled;

    /// <summary>Requests not noted because <see cref="MaxPending"/> addresses were already waiting to be written</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    /// <summary>Notes a request without a signed-in user</summary>
    public void Record(AccessRequest request)
    {
        if (!Enabled)
        {
            return;
        }
        var address = AddressOf(request.Address);
        var now = clock.GetUtcNow().UtcDateTime;
        var path = Clean(PathOf(request.Path), MaxPathLength);
        var method = Clean(request.Method, 10);
        lock (_lock)
        {
            StartDay(DateOnly.FromDateTime(now));
            if (!_pending.TryGetValue(address, out var entry))
            {
                if (_pending.Count >= MaxPending && !EvictWritten())
                {
                    _dropped++;
                    return;
                }
                entry = new Pending(now) { SignedIn = _signedIn.Contains(address) };
                _pending[address] = entry;
                entry.Visits++;
            }
            else if (now - entry.LastSeen >= VisitGap)
            {
                entry.Visits++;
            }
            entry.DeltaFirst ??= now;
            entry.DeltaLast = now;
            entry.LastSeen = now;
            entry.Requests++;
            if (request.FailedSignIn)
            {
                entry.FailedSignIns++;
                if (!string.IsNullOrWhiteSpace(request.Account))
                {
                    entry.Account = Clean(request.Account, MaxAccountLength);
                }
            }
            if (request.Status is StatusUnauthorized or StatusForbidden or StatusTooManyRequests)
            {
                entry.Denied++;
            }
            else if (request.Status == StatusNotFound)
            {
                entry.NotFound++;
            }
            if (!string.IsNullOrWhiteSpace(request.UserAgent))
            {
                entry.UserAgent = Clean(request.UserAgent, MaxAgentLength);
            }
            var key = method + " " + path;
            if (entry.Paths.TryGetValue(key, out var known))
            {
                entry.Paths[key] = known with { Status = request.Status, Count = known.Count + 1 };
            }
            else if (entry.Paths.Count < MaxPaths)
            {
                entry.Paths[key] = new AccessPath(method, path, request.Status, 1);
            }
            else
            {
                entry.Unlisted++;
            }
        }
    }

    /// <summary>
    /// Notes that a request from <paramref name="address"/> was signed in: that day's row (if any) is marked, so the admin can tell
    /// someone using the server from a stranger. Cheap: one dictionary lookup per address and day.
    /// </summary>
    public void NoteSignedIn(IPAddress? address)
    {
        if (!Enabled)
        {
            return;
        }
        var key = AddressOf(address);
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        lock (_lock)
        {
            StartDay(day);
            if (_signedIn.Count >= MaxPending || !_signedIn.Add(key))
            {
                return;
            }
            if (_pending.TryGetValue(key, out var entry))
            {
                entry.SignedIn = true;
            }
            // marks the row written already (the repository applies it after this flush's increments)
            _signedInToWrite.Add((day, key));
        }
    }

    /// <summary>Writes what was counted since the last write (<see cref="AccessLogWriter"/> calls it once a minute)</summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        List<AccessAttemptDay> increments;
        List<(DateOnly, string)> signedIn;
        long dropped;
        lock (_lock)
        {
            StartDay(DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
            increments = [.. _closed];
            _closed.Clear();
            foreach (var (address, entry) in _pending)
            {
                if (entry.Dirty)
                {
                    increments.Add(Take(_day, address, entry));
                }
            }
            signedIn = [.. _signedInToWrite];
            _signedInToWrite.Clear();
            dropped = _dropped;
            _dropped = 0;
        }
        if (dropped > 0)
        {
            logger.LogWarning("Access log: {Dropped} requests of new addresses were not noted ({Max} addresses waiting already)", dropped, MaxPending);
        }
        if (increments.Count == 0 && signedIn.Count == 0)
        {
            return;
        }
        try
        {
            await repository.AddAsync(increments, signedIn, MaxPaths, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // a full disk or a locked database: these counts are lost, the next minute's are written again
            logger.LogWarning(exception, "Access log: could not write {Count} rows", increments.Count);
        }
    }

    /// <summary>Deletes the rows older than the retention and beyond <see cref="MaxRows"/></summary>
    public Task<int> PruneAsync(CancellationToken cancellationToken = default)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var days = Math.Clamp(options.AccessLog.RetentionDays, 1, 365);
        return repository.PruneAsync(today.AddDays(1 - days), MaxRows, cancellationToken);
    }

    /// <summary>Forgets one address (or with null everything), in memory and in the database</summary>
    public async Task<int> ClearAsync(string? address, CancellationToken cancellationToken = default)
    {
        await FlushAsync(cancellationToken);
        lock (_lock)
        {
            if (address is null)
            {
                _pending.Clear();
            }
            else
            {
                _pending.Remove(address);
            }
        }
        return await repository.ClearAsync(address, cancellationToken);
    }

    /// <summary>
    /// What each address did over the last <paramref name="days"/> days (today included), the latest first; writes what is
    /// counted in memory first, so the list is current
    /// </summary>
    public async Task<IReadOnlyList<AccessAddressSummary>> SummaryAsync(int days, CancellationToken cancellationToken = default)
    {
        await FlushAsync(cancellationToken);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var rows = await repository.ListAsync(today.AddDays(1 - Math.Clamp(days, 1, 365)), MaxRows, cancellationToken);
        var list = new List<AccessAddressSummary>();
        foreach (var group in rows.GroupBy(row => row.Address, StringComparer.Ordinal))
        {
            var dayRows = group.OrderByDescending(row => row.LastSeen).ToList();
            var latest = dayRows[0];
            var paths = new Dictionary<string, AccessPath>(StringComparer.Ordinal);
            // newest day first: its status wins, counts add up
            foreach (var path in dayRows.SelectMany(row => row.Paths))
            {
                var key = path.Method + " " + path.Path;
                paths[key] = paths.TryGetValue(key, out var known) ? known with { Count = known.Count + path.Count } : path;
            }
            var ordered = paths.Values.OrderByDescending(path => path.Count).ThenBy(path => path.Path, StringComparer.Ordinal).ToList();
            var unlisted = dayRows.Sum(row => row.UnlistedRequests) + ordered.Skip(MaxPaths * 2).Sum(path => path.Count);
            double spanSeconds = 0;
            long gaps = 0;
            foreach (var row in dayRows.Where(row => row.Visits > 1))
            {
                spanSeconds += (row.LastSeen - row.FirstSeen).TotalSeconds;
                gaps += row.Visits - 1;
            }
            int? blocked = throttle.RetryAfter(ThrottleKey(group.Key), null) is { } wait ? (int)Math.Ceiling(wait.TotalSeconds) : null;
            list.Add(new AccessAddressSummary(group.Key, NetworkOf(group.Key), dayRows.Min(row => row.FirstSeen), latest.LastSeen, dayRows.Count,
                dayRows.Sum(row => row.Requests), dayRows.Sum(row => row.Visits), dayRows.Sum(row => row.FailedSignIns), dayRows.Sum(row => row.Denied),
                dayRows.Sum(row => row.NotFound), dayRows.Any(row => row.SignedIn), dayRows.Select(row => row.UserAgent).FirstOrDefault(agent => agent is not null),
                dayRows.Select(row => row.Account).FirstOrDefault(account => account is not null), [.. ordered.Take(MaxPaths * 2)], unlisted,
                gaps > 0 ? Math.Round(spanSeconds / gaps, 1) : null, blocked));
        }
        return [.. list.OrderByDescending(summary => summary.LastSeen)];
    }

    private const int StatusUnauthorized = 401;
    private const int StatusForbidden = 403;
    private const int StatusNotFound = 404;
    private const int StatusTooManyRequests = 429;

    private void StartDay(DateOnly day)
    {
        if (day == _day)
        {
            return;
        }
        // yesterday's counts are written with the next flush; the visit rhythm starts again
        foreach (var (address, entry) in _pending)
        {
            if (entry.Dirty)
            {
                _closed.Add(Take(_day, address, entry));
            }
        }
        _pending.Clear();
        _signedIn.Clear();
        _day = day;
    }

    private bool EvictWritten()
    {
        foreach (var (address, entry) in _pending)
        {
            if (!entry.Dirty)
            {
                _pending.Remove(address);
                return true;
            }
        }
        return false;
    }

    private static AccessAttemptDay Take(DateOnly day, string address, Pending entry)
    {
        var increment = new AccessAttemptDay(day, address, entry.DeltaFirst ?? entry.LastSeen, entry.DeltaLast, entry.Requests, entry.Visits,
            entry.FailedSignIns, entry.Denied, entry.NotFound, entry.SignedIn, entry.UserAgent, entry.Account, [.. entry.Paths.Values], entry.Unlisted);
        entry.DeltaFirst = null;
        entry.Requests = entry.Visits = entry.FailedSignIns = entry.Denied = entry.NotFound = entry.Unlisted = 0;
        entry.UserAgent = entry.Account = null;
        entry.Paths.Clear();
        return increment;
    }

    /// <summary>
    /// The address as it is shown and stored: IPv4 (also when mapped into IPv6), an IPv6 address shortened to its /64 network
    /// (one machine can use a whole /64, as <see cref="LoginThrottle"/> counts them), or <c>unknown</c>
    /// </summary>
    public static string AddressOf(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6 || IPAddress.IsLoopback(address))
        {
            return address.ToString();
        }
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes).ToString() + "/64";
    }

    /// <summary>The <see cref="LoginThrottle.AddressKey"/> of a stored address</summary>
    private static string ThrottleKey(string address)
    {
        var plain = address.EndsWith("/64", StringComparison.Ordinal) ? address[..^3] : address;
        return IPAddress.TryParse(plain, out var parsed) ? LoginThrottle.AddressKey(parsed) : address;
    }

    /// <summary>One of <see cref="AccessNetworks"/> for a stored address</summary>
    public static string NetworkOf(string address)
    {
        var plain = address.EndsWith("/64", StringComparison.Ordinal) ? address[..^3] : address;
        if (!IPAddress.TryParse(plain, out var ip))
        {
            return AccessNetworks.Internet;
        }
        if (IPAddress.IsLoopback(ip))
        {
            return AccessNetworks.Loopback;
        }
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b switch
            {
                [172, >= 16 and <= 31, ..] => AccessNetworks.Docker,
                [10, ..] or [192, 168, ..] or [169, 254, ..] => AccessNetworks.Local,
                [100, >= 64 and <= 127, ..] => AccessNetworks.SharedSpace,
                _ => AccessNetworks.Internet,
            };
        }
        if (ip.IsIPv6LinkLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6SiteLocal)
        {
            return AccessNetworks.Local;
        }
        return AccessNetworks.Internet;
    }

    /// <summary>
    /// The path as it is kept: the files of the browser client (<c>/_framework/</c>, <c>/_content/</c>) as one entry each, so a
    /// person opening the sign-in page fills one line and not the whole list
    /// </summary>
    private static string PathOf(string path)
    {
        foreach (var folder in (ReadOnlySpan<string>)["/_framework/", "/_content/"])
        {
            if (path.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
            {
                return folder + "…";
            }
        }
        return path.Length == 0 ? "/" : path;
    }

    /// <summary>Untrusted text made safe to keep: control characters replaced, at most <paramref name="max"/> characters</summary>
    private static string Clean(string text, int max)
    {
        var shortened = text.Length > max ? text[..(max - 1)] + "…" : text;
        return string.Create(shortened.Length, shortened, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                span[i] = char.IsControl(source[i]) ? '?' : source[i];
            }
        });
    }
}

/// <summary>Writes the <see cref="AccessLog"/> once a minute (and at shutdown) and deletes old rows once an hour</summary>
public sealed class AccessLogWriter(AccessLog log, TimeProvider clock, ILogger<AccessLogWriter> logger) : BackgroundService
{
    /// <summary>Time between two writes</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastPrune = DateTimeOffset.MinValue;
        using var timer = new PeriodicTimer(Interval, clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await log.FlushAsync(stoppingToken);
                if (clock.GetUtcNow() - lastPrune >= TimeSpan.FromHours(1))
                {
                    lastPrune = clock.GetUtcNow();
                    try
                    {
                        if (await log.PruneAsync(stoppingToken) is > 0 and var deleted)
                        {
                            logger.LogDebug("Access log: deleted {Count} old rows", deleted);
                        }
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        logger.LogWarning(exception, "Access log: could not delete old rows");
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        // the last minute's counts
        await log.FlushAsync(CancellationToken.None);
    }
}
