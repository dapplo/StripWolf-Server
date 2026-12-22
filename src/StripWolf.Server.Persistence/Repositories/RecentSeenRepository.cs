using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>Up to when each user has marked the recent lists as seen (table <c>recent_seen</c>; docs/stripwolf-api.md, "Recent lists")</summary>
public sealed class RecentSeenRepository(Database database) : IRecentSeenRepository
{
    /// <summary>Up to when the user has marked the recent lists as seen (UTC), or null when never</summary>
    public Task<DateTime?> GetAsync(string userId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT seen_date FROM recent_seen WHERE user_id = $u");
            command.P("$u", userId);
            return command.ScalarString() is { } seen ? Db.ParseTs(seen) : (DateTime?)null;
        }, cancellationToken);
    }

    /// <summary>Sets it; null forgets it</summary>
    public Task SetAsync(string userId, DateTime? until, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = until is null
                ? session.Command("DELETE FROM recent_seen WHERE user_id = $u")
                : session.Command("""
                    INSERT INTO recent_seen (user_id, seen_date) VALUES ($u, $until)
                    ON CONFLICT (user_id) DO UPDATE SET seen_date = excluded.seen_date
                    """);
            command.P("$u", userId);
            if (until is { } moment)
            {
                command.P("$until", moment);
            }
            return command.ExecuteNonQuery();
        }, cancellationToken);
    }
}
