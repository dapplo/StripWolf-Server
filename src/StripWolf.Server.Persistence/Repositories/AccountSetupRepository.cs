using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Setup links (docs/api-auth.md, "Setup links"). The application makes the codes and passes only their HMACs; the repository never
/// sees a code. A link is valid while it is unexpired and its security stamp is still the user's: a password change or "sign out
/// everywhere" ends it (and <see cref="Delete"/> removes it in the same write).
/// </summary>
public sealed class AccountSetupRepository(Database database) : IAccountSetupRepository
{
    public Task<bool> CreateAsync(string userId, string codeHash, DateTime expires, string? createdBy, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var insert = session.Command("""
                INSERT OR REPLACE INTO account_setup (user_id, code_hash, security_stamp, expires_date, created_by, created_date)
                SELECT id, $h, security_stamp, $expires, $by, $now FROM "user" WHERE id = $u
                """);
            insert.P("$u", userId).P("$h", codeHash).P("$expires", expires).P("$by", createdBy).P("$now", session.Now());
            return insert.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    public Task<AccountSetupUser?> FindAsync(string codeHash, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session => Find(session, codeHash), cancellationToken);

    public Task<AccountSetupUser?> CompleteAsync(string codeHash, string passwordHash, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            if (Find(session, codeHash) is not { } user)
            {
                return null;
            }
            var update = session.Command("UPDATE \"user\" SET password = $p, security_stamp = $stamp, last_modified_date = $now WHERE id = $id");
            update.P("$p", passwordHash).P("$stamp", Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)))
                .P("$now", session.Now()).P("$id", user.UserId);
            update.ExecuteNonQuery();
            PairingRepository.DeletePending(session, user.UserId);
            Delete(session, user.UserId);
            return user;
        }, cancellationToken);
    }

    public Task<bool> DeleteAsync(string userId, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session => Delete(session, userId), cancellationToken);

    public Task<IReadOnlyList<AccountSetupState>> ListAsync(CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT u.id, u.password <> '', a.expires_date
                FROM "user" u LEFT JOIN account_setup a ON a.user_id = u.id AND a.security_stamp = u.security_stamp
                WHERE u.password = '' OR a.user_id IS NOT NULL
                """);
            var states = new List<AccountSetupState>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                states.Add(new AccountSetupState(reader.GetString(0), reader.Bool(1), reader.TimeOrNull(2)));
            }
            return (IReadOnlyList<AccountSetupState>)states;
        }, cancellationToken);
    }

    /// <summary>Deletes the user's link; call inside the write that changes the password or the security stamp</summary>
    public static bool Delete(DbSession session, string userId)
    {
        var command = session.Command("DELETE FROM account_setup WHERE user_id = $u");
        command.P("$u", userId);
        return command.ExecuteNonQuery() > 0;
    }

    private static AccountSetupUser? Find(DbSession session, string codeHash)
    {
        var command = session.Command("""
            SELECT u.id, u.email, a.expires_date
            FROM account_setup a JOIN "user" u ON u.id = a.user_id
            WHERE a.code_hash = $h AND a.expires_date > $now AND a.security_stamp = u.security_stamp
            """);
        command.P("$h", codeHash).P("$now", session.Now());
        using var reader = command.ExecuteReader();
        return reader.Read() ? new AccountSetupUser(reader.GetString(0), reader.GetString(1), reader.Time(2)) : null;
    }
}
