using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>A pairing as its owner sees it</summary>
public sealed record PairingRecord(string Id, string UserId, DateTime Expires, string BaseUrl, string? RedeemedDevice, string? ApiKeyId, DateTime? RedeemedDate);

/// <summary>What a redeemed pairing gives the app (<see cref="ApiKeyId"/> and <see cref="Comment"/> null for a browser sign-in)</summary>
public sealed record RedeemedPairing(string PairingId, string UserId, string Email, string BaseUrl, string? ApiKeyId, string? Comment);

/// <summary>
/// One-time pairing codes (docs/stripwolf-api.md, "Pairing"). The host makes the codes and passes only their HMACs; the repository
/// never sees a code. Redeeming checks, in one transaction, that the pairing is unused, unexpired and still bound to the user's
/// current security stamp, creates the API key and marks the pairing used.
/// </summary>
public sealed class PairingRepository(Database database)
{
    /// <summary>Redeemed and expired pairings are kept this long (for the owner's "connected" poll), then deleted</summary>
    private static readonly TimeSpan Keep = TimeSpan.FromHours(1);

    /// <summary>
    /// Stores a pairing for the user (bound to their security stamp). When the user already has <paramref name="maxActive"/>
    /// unused pairings, the oldest ones are deleted. Null when the user does not exist.
    /// </summary>
    public Task<string?> CreateAsync(string userId, string codeHash, string shortHash, string? deviceName, string baseUrl, DateTime expires, int maxActive,
        CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var cleanup = session.Command("DELETE FROM pairing WHERE expires_date < $old");
            cleanup.P("$old", now - Keep);
            cleanup.ExecuteNonQuery();

            var stampCommand = session.Command("SELECT security_stamp FROM \"user\" WHERE id = $u");
            stampCommand.P("$u", userId);
            if (stampCommand.ScalarString() is not { } stamp)
            {
                return null;
            }
            var active = session.Command("""
                SELECT id FROM pairing WHERE user_id = $u AND redeemed_date IS NULL AND expires_date > $now ORDER BY created_date DESC, id DESC
                """);
            active.P("$u", userId).P("$now", now);
            var ids = new List<string>();
            using (var reader = active.ExecuteReader())
            {
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }
            }
            foreach (var old in ids.Skip(Math.Max(0, maxActive - 1)))
            {
                var delete = session.Command("DELETE FROM pairing WHERE id = $id");
                delete.P("$id", old);
                delete.ExecuteNonQuery();
            }

            var id = Tsid.New();
            var insert = session.Command("""
                INSERT INTO pairing (id, user_id, code_hash, short_hash, device_name, base_url, security_stamp, expires_date, created_date)
                VALUES ($id, $u, $code, $short, $device, $url, $stamp, $expires, $now)
                """);
            insert.P("$id", id).P("$u", userId).P("$code", codeHash).P("$short", shortHash).P("$device", deviceName).P("$url", baseUrl)
                .P("$stamp", stamp).P("$expires", expires).P("$now", now);
            insert.ExecuteNonQuery();
            return (string?)id;
        }, cancellationToken);
    }

    /// <summary>One of the user's pairings, null when unknown, not theirs or cleaned up</summary>
    public Task<PairingRecord?> GetAsync(string id, string userId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT id, user_id, expires_date, base_url, redeemed_device, api_key_id, redeemed_date FROM pairing WHERE id = $id AND user_id = $u
                """);
            command.P("$id", id).P("$u", userId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new PairingRecord(reader.GetString(0), reader.GetString(1), reader.Time(2), reader.GetString(3), reader.StrOrNull(4), reader.StrOrNull(5),
                    reader.IsDBNull(6) ? null : reader.Time(6))
                : null;
        }, cancellationToken);
    }

    /// <summary>Deletes one of the user's pairings (cancels an unused code); false when unknown or not theirs</summary>
    public Task<bool> DeleteAsync(string id, string userId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM pairing WHERE id = $id AND user_id = $u");
            command.P("$id", id).P("$u", userId);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    /// <summary>
    /// Redeems a pairing by the hash of its long code (<paramref name="shortCode"/> false) or of its short code: when it exists, is
    /// unused, unexpired and the user's security stamp is unchanged, stores the API key (hash only) with the comment
    /// "StripWolf on &lt;device&gt;" (made unique among the user's keys) and marks the pairing used. Null otherwise, without saying why.
    /// Without <paramref name="apiKeyHash"/> (a browser sign-in) no key is created; the pairing is only marked used, and the caller
    /// issues a session.
    /// </summary>
    public Task<RedeemedPairing?> RedeemAsync(string codeHash, bool shortCode, string? apiKeyHash, string? deviceName, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var find = session.Command($"""
                SELECT p.id, p.user_id, p.base_url, p.device_name, u.email
                FROM pairing p JOIN "user" u ON u.id = p.user_id
                WHERE p.{(shortCode ? "short_hash" : "code_hash")} = $h AND p.redeemed_date IS NULL AND p.expires_date > $now
                  AND p.security_stamp = u.security_stamp
                ORDER BY p.created_date DESC
                LIMIT 1
                """);
            find.P("$h", codeHash).P("$now", now);
            string pairingId, userId, baseUrl, email;
            string? suggested;
            using (var reader = find.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }
                pairingId = reader.GetString(0);
                userId = reader.GetString(1);
                baseUrl = reader.GetString(2);
                suggested = reader.StrOrNull(3);
                email = reader.GetString(4);
            }

            var device = DeviceName(deviceName) ?? DeviceName(suggested) ?? "a device";
            string? comment = null, keyId = null;
            if (apiKeyHash is not null)
            {
                comment = UniqueComment(session, userId, "StripWolf on " + device);
                keyId = Tsid.New();
                var key = session.Command("""
                    INSERT INTO api_key (id, user_id, key_hash, comment, created_date, last_modified_date) VALUES ($id, $u, $h, $c, $now, $now)
                    """);
                key.P("$id", keyId).P("$u", userId).P("$h", apiKeyHash).P("$c", comment).P("$now", now);
                key.ExecuteNonQuery();
            }
            var mark = session.Command("""
                UPDATE pairing SET redeemed_date = $now, redeemed_device = $device, api_key_id = $key WHERE id = $id AND redeemed_date IS NULL
                """);
            mark.P("$now", now).P("$device", device).P("$key", keyId).P("$id", pairingId);
            if (mark.ExecuteNonQuery() != 1)
            {
                throw new DataConflictException("The pairing was redeemed concurrently");
            }
            return new RedeemedPairing(pairingId, userId, email, baseUrl, keyId, comment);
        }, cancellationToken);
    }

    /// <summary>Deletes the user's unused pairings (password change, "log out everywhere"); call inside the write that changes the stamp</summary>
    public static void DeletePending(DbSession session, string userId)
    {
        var command = session.Command("DELETE FROM pairing WHERE user_id = $u AND redeemed_date IS NULL");
        command.P("$u", userId);
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// A device name fit for an API key comment: control and format characters removed, white space collapsed, at most 40
    /// characters (never splitting a surrogate pair); null when nothing is left
    /// </summary>
    public static string? DeviceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        var builder = new System.Text.StringBuilder(Math.Min(name.Length, 64));
        var space = false;
        foreach (var c in name)
        {
            if (char.IsWhiteSpace(c))
            {
                space = builder.Length > 0;
                continue;
            }
            if (char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format)
            {
                continue;
            }
            if (space)
            {
                builder.Append(' ');
                space = false;
            }
            builder.Append(c);
            if (builder.Length >= 40)
            {
                break;
            }
        }
        if (builder.Length > 0 && char.IsHighSurrogate(builder[^1]))
        {
            builder.Length--;
        }
        return builder.Length > 0 ? builder.ToString() : null;
    }

    private static string UniqueComment(DbSession session, string userId, string comment)
    {
        var exists = session.Command("SELECT 1 FROM api_key WHERE user_id = $u AND comment = $c");
        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? comment : $"{comment} ({n})";
            exists.Parameters.Clear();
            exists.P("$u", userId).P("$c", candidate);
            if (exists.ExecuteScalar() is null)
            {
                return candidate;
            }
            if (n >= 1000)
            {
                throw new DataConflictException("Too many API keys with this name");
            }
        }
    }
}
