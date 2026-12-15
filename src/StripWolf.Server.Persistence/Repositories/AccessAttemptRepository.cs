using System.Globalization;
using System.Text;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The access log (<c>access_attempt</c>, docs/access-log.md): one row per client address and UTC day of the requests without a
/// signed-in user. The paths of a row are lines <c>count TAB status TAB method TAB path</c> (the access log replaces tabs and line
/// breaks in what it keeps).
/// </summary>
public sealed class AccessAttemptRepository(Database database) : IAccessAttemptRepository
{
    /// <inheritdoc />
    public Task AddAsync(IReadOnlyList<AccessAttemptDay> increments, IReadOnlyCollection<(DateOnly Day, string Address)> signedIn, int maxPaths,
        CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            foreach (var increment in increments)
            {
                var read = session.Command("SELECT paths, unlisted_requests FROM access_attempt WHERE day = $d AND address = $a");
                read.P("$d", increment.Day).P("$a", increment.Address);
                List<AccessPath> paths = [];
                long unlisted = 0;
                using (var r = read.ExecuteReader())
                {
                    if (r.Read())
                    {
                        paths = ParsePaths(r.Str(0));
                        unlisted = r.Long(1);
                    }
                }
                unlisted += increment.UnlistedRequests + Merge(paths, increment.Paths, maxPaths);
                var write = session.Command("""
                    INSERT INTO access_attempt (day, address, first_seen, last_seen, requests, visits, failed_sign_ins, denied, not_found,
                        signed_in, user_agent, account, paths, unlisted_requests)
                    VALUES ($d, $a, $f, $l, $r, $v, $fs, $de, $nf, $s, $ua, $ac, $p, $u)
                    ON CONFLICT (day, address) DO UPDATE SET
                        first_seen = MIN(first_seen, excluded.first_seen),
                        last_seen = MAX(last_seen, excluded.last_seen),
                        requests = requests + excluded.requests,
                        visits = visits + excluded.visits,
                        failed_sign_ins = failed_sign_ins + excluded.failed_sign_ins,
                        denied = denied + excluded.denied,
                        not_found = not_found + excluded.not_found,
                        signed_in = MAX(signed_in, excluded.signed_in),
                        user_agent = COALESCE(excluded.user_agent, user_agent),
                        account = COALESCE(excluded.account, account),
                        paths = excluded.paths,
                        unlisted_requests = excluded.unlisted_requests
                    """);
                write.P("$d", increment.Day).P("$a", increment.Address).P("$f", increment.FirstSeen).P("$l", increment.LastSeen)
                    .P("$r", increment.Requests).P("$v", increment.Visits).P("$fs", increment.FailedSignIns).P("$de", increment.Denied)
                    .P("$nf", increment.NotFound).P("$s", increment.SignedIn).P("$ua", increment.UserAgent).P("$ac", increment.Account)
                    .P("$p", FormatPaths(paths)).P("$u", unlisted);
                write.ExecuteNonQuery();
            }
            foreach (var (day, address) in signedIn)
            {
                var mark = session.Command("UPDATE access_attempt SET signed_in = 1 WHERE day = $d AND address = $a AND signed_in = 0");
                mark.P("$d", day).P("$a", address);
                mark.ExecuteNonQuery();
            }
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<AccessAttemptDay>> ListAsync(DateOnly since, int limit, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync<IReadOnlyList<AccessAttemptDay>>(session =>
        {
            var command = session.Command("""
                SELECT day, address, first_seen, last_seen, requests, visits, failed_sign_ins, denied, not_found, signed_in, user_agent,
                    account, paths, unlisted_requests
                FROM access_attempt
                WHERE day >= $since
                ORDER BY last_seen DESC LIMIT $limit
                """);
            command.P("$since", since).P("$limit", Math.Max(1, limit));
            var list = new List<AccessAttemptDay>();
            using var r = command.ExecuteReader();
            while (r.Read())
            {
                list.Add(new AccessAttemptDay(r.DateOrNull(0) ?? since, r.GetString(1), r.Time(2), r.Time(3), r.Long(4), r.Long(5), r.Long(6),
                    r.Long(7), r.Long(8), r.Bool(9), r.StrOrNull(10), r.StrOrNull(11), ParsePaths(r.Str(12)), r.Long(13)));
            }
            return list;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> PruneAsync(DateOnly keepFrom, int maxRows, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var old = session.Command("DELETE FROM access_attempt WHERE day < $d");
            old.P("$d", keepFrom);
            var deleted = old.ExecuteNonQuery();
            var excess = session.Command("""
                DELETE FROM access_attempt WHERE (day, address) IN (
                    SELECT day, address FROM access_attempt ORDER BY last_seen DESC LIMIT -1 OFFSET $max)
                """);
            excess.P("$max", Math.Max(0, maxRows));
            return deleted + excess.ExecuteNonQuery();
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<int> ClearAsync(string? address, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            if (address is null)
            {
                return session.Command("DELETE FROM access_attempt").ExecuteNonQuery();
            }
            var command = session.Command("DELETE FROM access_attempt WHERE address = $a");
            command.P("$a", address);
            return command.ExecuteNonQuery();
        }, cancellationToken);
    }

    /// <summary>Adds <paramref name="added"/> to <paramref name="paths"/> (by method and path); the count of those that do not fit</summary>
    internal static long Merge(List<AccessPath> paths, IReadOnlyList<AccessPath> added, int maxPaths)
    {
        long unlisted = 0;
        foreach (var path in added)
        {
            var index = paths.FindIndex(known => known.Method == path.Method && known.Path == path.Path);
            if (index >= 0)
            {
                paths[index] = paths[index] with { Status = path.Status, Count = paths[index].Count + path.Count };
            }
            else if (paths.Count < maxPaths)
            {
                paths.Add(path);
            }
            else
            {
                unlisted += path.Count;
            }
        }
        return unlisted;
    }

    internal static string FormatPaths(IEnumerable<AccessPath> paths)
    {
        var builder = new StringBuilder();
        foreach (var path in paths)
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }
            builder.Append(path.Count.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(path.Status.ToString(CultureInfo.InvariantCulture)).Append('\t')
                .Append(Safe(path.Method)).Append('\t').Append(Safe(path.Path));
        }
        return builder.ToString();
    }

    internal static List<AccessPath> ParsePaths(string text)
    {
        var list = new List<AccessPath>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split('\t', 4);
            if (parts.Length == 4 && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var status))
            {
                list.Add(new AccessPath(parts[2], parts[3], status, count));
            }
        }
        return list;
    }

    private static string Safe(string text) => text.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
}
