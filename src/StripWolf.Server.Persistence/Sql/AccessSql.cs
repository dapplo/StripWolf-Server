using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
namespace StripWolf.Server.Persistence.Sql;

/// <summary>SQL predicates that enforce a <see cref="LibraryAccess"/> (values always as parameters)</summary>
internal static class AccessSql
{
    /// <summary>Predicate over a series row (<paramref name="library"/> is the library id column, <paramref name="seriesId"/> the series id column, <paramref name="metadata"/> the series_metadata alias)</summary>
    public static string Predicate(LibraryAccess access, SqlParams p, string library, string seriesId, string metadata)
    {
        if (access.IsUnrestricted)
        {
            return "1";
        }
        var parts = new List<string>();
        if (access.LibraryIds is { } ids)
        {
            parts.Add(ids.Count == 0 ? "0" : $"{library} IN (SELECT value FROM json_each({p.Add(Db.JsonArray(ids))}))");
        }
        var r = access.Restrictions;
        if (r.IsRestricted)
        {
            // Komga: (ageAllowed OR labelAllowed) AND ageDenied AND labelDenied, absent rules drop out
            var allow = new List<string>();
            if (r.AgeRestriction is { } age && r.AgeAllowOnly)
            {
                allow.Add($"({metadata}.age_rating IS NOT NULL AND {metadata}.age_rating <= {p.Add(age)})");
            }
            if (r.LabelsAllow.Count > 0)
            {
                allow.Add($"{seriesId} IN (SELECT series_id FROM series_sharing_label WHERE label IN (SELECT value FROM json_each({p.Add(Db.JsonArray(r.LabelsAllow))})))");
            }
            if (allow.Count > 0)
            {
                parts.Add("(" + string.Join(" OR ", allow) + ")");
            }
            if (r.AgeRestriction is { } excluded && !r.AgeAllowOnly)
            {
                parts.Add($"({metadata}.age_rating IS NULL OR {metadata}.age_rating < {p.Add(excluded)})");
            }
            if (r.LabelsExclude.Count > 0)
            {
                parts.Add($"{seriesId} NOT IN (SELECT series_id FROM series_sharing_label WHERE label IN (SELECT value FROM json_each({p.Add(Db.JsonArray(r.LabelsExclude))})))");
            }
        }
        return parts.Count == 0 ? "1" : string.Join(" AND ", parts);
    }

    /// <summary>
    /// For series queries with aliases s / sm. Also the catalogue filter: a series of only ignored files is left out unless
    /// <see cref="LibraryAccess.IncludeIgnored"/> (every series query goes through here, so lists, search, counts and sync agree).
    /// </summary>
    public static string Series(LibraryAccess access, SqlParams p) =>
        Catalogue(Predicate(access, p, "s.library_id", "s.id", "sm"), access, "s.ignored = 0");

    /// <summary>
    /// For book queries with aliases b / sm (sm = metadata of the book's series). Also the catalogue filter: ignored files
    /// (<c>b.ignored_reason</c>) are left out unless <see cref="LibraryAccess.IncludeIgnored"/>.
    /// </summary>
    public static string Books(LibraryAccess access, SqlParams p) =>
        Catalogue(Predicate(access, p, "b.library_id", "b.series_id", "sm"), access, "b.ignored_reason IS NULL");

    private static string Catalogue(string predicate, LibraryAccess access, string listed) =>
        access.IncludeIgnored ? predicate : predicate == "1" ? listed : $"{listed} AND {predicate}";
}
