using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>Runtime settings that survive a restart, by name: rows of the key-value table <c>meta</c> under the prefix <c>setting:</c></summary>
public sealed class ServerSettingRepository(Database database) : IServerSettingRepository
{
    private const string Prefix = "setting:";

    /// <summary>The value of the setting <paramref name="name"/>, or null when it is not set</summary>
    public Task<string?> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => session.Command("SELECT value FROM meta WHERE key = $k").P("$k", Prefix + name).ScalarString(), cancellationToken);
    }

    /// <summary>Sets the setting <paramref name="name"/>; null removes it</summary>
    public Task SetAsync(string name, string? value, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = value is null
                ? session.Command("DELETE FROM meta WHERE key = $k").P("$k", Prefix + name)
                : session.Command("INSERT INTO meta (key, value) VALUES ($k, $v) ON CONFLICT (key) DO UPDATE SET value = excluded.value")
                    .P("$k", Prefix + name).P("$v", value);
            command.ExecuteNonQuery();
        }, cancellationToken);
    }
}
