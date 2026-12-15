namespace StripWolf.Server.KomgaApi.Endpoints;

/// <summary>
/// The user roles as Komga knows them. The StripWolf roles (<c>UPLOAD</c>, <c>BOOK_REPLACE</c>, <c>SERVER_SYNC</c>, <c>PANEL_EDIT</c>) are neither shown to Komga clients nor
/// set or removed by them.
/// </summary>
public static class KomgaRoles
{
    private static readonly HashSet<string> Komga = new(Dtos.UserRoles.Assignable.Append(Dtos.UserRoles.User), StringComparer.Ordinal);

    /// <summary>Komga's roles among <paramref name="roles"/></summary>
    public static IReadOnlyList<string> Only(IEnumerable<string> roles) => roles.Where(Komga.Contains).ToList();

    /// <summary>The Komga roles a Komga client sent plus the StripWolf roles the user has now</summary>
    public static IReadOnlyList<string> Merge(IEnumerable<string> sent, IEnumerable<string> current) =>
        Only(sent).Concat(current.Where(role => !Komga.Contains(role))).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>A user as Komga shows it</summary>
    public static UserDto ToKomga(this User user) => user.ToDto() with { Roles = Only(user.Roles) };
}

/// <summary>Komga's page sizes: null when unknown</summary>
public static class KomgaPages
{
    public static PageDto ToKomgaPage(this PageDetails page)
    {
        var dto = page.ToDto();
        return dto with
        {
            Width = dto.Width is > 0 ? dto.Width : null,
            Height = dto.Height is > 0 ? dto.Height : null,
            SizeBytes = dto.SizeBytes is > 0 ? dto.SizeBytes : null,
            Size = dto.SizeBytes is > 0 ? dto.Size : "",
        };
    }
}
