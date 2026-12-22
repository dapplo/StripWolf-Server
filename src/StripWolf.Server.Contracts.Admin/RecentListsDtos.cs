namespace StripWolf.Server.Contracts.Admin;

/// <summary>
/// <c>GET /api/stripwolf/v1/admin/server/recent-lists</c>, <c>POST .../clear</c> and <c>POST .../restore</c> (admins): the state of the
/// recently added and updated lists (docs/stripwolf-api.md, "Recent lists")
/// </summary>
/// <param name="Cleared">When an admin cleared the lists: they only hold what was added or updated since; null while they hold everything</param>
public sealed record RecentListsDto(DateTime? Cleared);
