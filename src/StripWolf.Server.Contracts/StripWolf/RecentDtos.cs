namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// <c>GET /api/stripwolf/v1/recent</c>: from when on the caller's recent lists (<c>books/new</c>, <c>series/new</c>,
/// <c>series/updated</c>) show books and series (docs/stripwolf-api.md, "Recent lists")
/// </summary>
/// <param name="Since">The lists only hold what is newer: the later of <paramref name="Seen"/> and an admin's clearing for everyone; null: everything</param>
/// <param name="Seen">Up to when the caller has marked the lists as seen, null when never</param>
/// <param name="Now">The server's time, to send as <see cref="RecentSeenDto.Until"/> for lists loaded after this answer</param>
public sealed record RecentStateDto(DateTimeOffset? Since, DateTimeOffset? Seen, DateTimeOffset Now);

/// <summary><c>PUT /api/stripwolf/v1/recent/seen</c>: the caller has seen their recent lists</summary>
/// <param name="Until">What came up to then is seen (a <see cref="RecentStateDto.Now"/>, so books added since the lists were loaded
/// stay new); a time in the future counts as now</param>
public sealed record RecentSeenDto(DateTimeOffset Until);
