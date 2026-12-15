namespace StripWolf.Server.Application.Persistence;

/// <summary>
/// One path an address asked for on one day (<see cref="AccessAttemptDay.Paths"/>): the request line without the query, the
/// status of the latest answer and how often it was asked for
/// </summary>
public sealed record AccessPath(string Method, string Path, int Status, long Count);

/// <summary>
/// What one address did without being signed in on one day (UTC), table <c>access_attempt</c> (docs/access-log.md). Written as
/// increments by <see cref="Security.AccessLog"/>: the repository adds the counters, keeps the earliest first and the latest last
/// request and merges the paths.
/// </summary>
/// <param name="Day">The UTC day</param>
/// <param name="Address">The client address (IPv4, or IPv6 as text)</param>
/// <param name="FirstSeen">The first request of that day</param>
/// <param name="LastSeen">The latest request of that day</param>
/// <param name="Requests">Requests without a signed-in user</param>
/// <param name="Visits">Groups of requests with less than <see cref="Security.AccessLog.VisitGap"/> between them (a browser loading a page is one visit)</param>
/// <param name="FailedSignIns">Wrong passwords, unknown API keys, wrong pairing codes, and sign-ins refused because of earlier failures</param>
/// <param name="Denied">Answers 401, 403 and 429</param>
/// <param name="NotFound">Answers 404</param>
/// <param name="SignedIn">The same address also signed in successfully that day (probably someone who uses the server)</param>
/// <param name="UserAgent">The latest User-Agent, shortened</param>
/// <param name="Account">The latest account name a failed sign-in tried</param>
/// <param name="Paths">The paths asked for, at most <see cref="Security.AccessLog.MaxPaths"/></param>
/// <param name="UnlistedRequests">Requests to paths that did not fit into <paramref name="Paths"/></param>
public sealed record AccessAttemptDay(
    DateOnly Day,
    string Address,
    DateTime FirstSeen,
    DateTime LastSeen,
    long Requests,
    long Visits,
    long FailedSignIns,
    long Denied,
    long NotFound,
    bool SignedIn,
    string? UserAgent,
    string? Account,
    IReadOnlyList<AccessPath> Paths,
    long UnlistedRequests);
