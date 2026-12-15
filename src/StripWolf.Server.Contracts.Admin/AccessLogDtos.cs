namespace StripWolf.Server.Contracts.Admin;

/// <summary>Where an address is (<see cref="AccessAddressDto.Network"/>)</summary>
public static class AccessNetworkNames
{
    /// <summary>The server's own machine</summary>
    public const string Loopback = "LOOPBACK";

    /// <summary>172.16.0.0/12: Docker's networks (the NAS itself through Docker's gateway, another container), sometimes a home network</summary>
    public const string Docker = "DOCKER";

    /// <summary>10.0.0.0/8, 192.168.0.0/16, link-local, IPv6 unique local: the home network</summary>
    public const string Local = "LOCAL";

    /// <summary>100.64.0.0/10: Tailscale or the internet provider's shared address space</summary>
    public const string Shared = "SHARED";

    /// <summary>Everything else</summary>
    public const string Internet = "INTERNET";
}

/// <summary>A path an address asked for: the request without the query, the status of the latest answer, how often</summary>
public sealed record AccessPathDto(string Method, string Path, int Status, long Count);

/// <summary>What one address did without being signed in over the chosen days (<c>GET /api/stripwolf/v1/admin/access-attempts</c>)</summary>
/// <param name="Address">IPv4, or an IPv6 /64 network (<c>2001:db8:1:2::/64</c>)</param>
/// <param name="Network">One of <see cref="AccessNetworkNames"/></param>
/// <param name="Days">Days with requests</param>
/// <param name="Requests">Requests without a signed-in user</param>
/// <param name="Visits">Groups of requests less than 30 seconds apart (a browser opening the sign-in page is one visit)</param>
/// <param name="FailedSignIns">Wrong passwords, unknown API keys or pairing codes, and sign-ins refused after earlier failures</param>
/// <param name="Denied">Answers 401, 403 and 429</param>
/// <param name="NotFound">Answers 404</param>
/// <param name="SignedIn">The address also signed in successfully on one of these days</param>
/// <param name="UserAgent">The latest User-Agent</param>
/// <param name="Account">The latest account name a failed sign-in tried</param>
/// <param name="Paths">The paths asked for, the most frequent first</param>
/// <param name="UnlistedRequests">Requests to paths that are not in <paramref name="Paths"/></param>
/// <param name="IntervalSeconds">The typical time between two visits (a checker's rhythm), null with only one visit a day</param>
/// <param name="BlockedSeconds">Sign-ins from this address are refused for this long now (after failed ones), or null</param>
public sealed record AccessAddressDto(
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
    IReadOnlyList<AccessPathDto> Paths,
    long UnlistedRequests,
    double? IntervalSeconds,
    int? BlockedSeconds);

/// <summary>The access log (<c>GET /api/stripwolf/v1/admin/access-attempts</c>)</summary>
/// <param name="Enabled">Requests are noted (setting <c>AccessLog:Enabled</c>)</param>
/// <param name="RetentionDays">Days rows are kept (setting <c>AccessLog:RetentionDays</c>)</param>
/// <param name="Days">The days this answer covers (today included)</param>
/// <param name="Addresses">The addresses, the latest request first</param>
public sealed record AccessAttemptsDto(bool Enabled, int RetentionDays, int Days, IReadOnlyList<AccessAddressDto> Addresses);
