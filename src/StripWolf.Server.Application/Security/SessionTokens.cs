using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace StripWolf.Server.Application.Security;

/// <summary>A validated session token</summary>
public sealed record SessionToken(string UserId, string TokenId, bool Persistent, DateTimeOffset Issued, DateTimeOffset Expires);

/// <summary>
/// Browser session tokens, self-made instead of ASP.NET Core Data Protection (no XML key ring, nothing reflection-based, and a
/// token can be bound to the user's state): <c>v1.{userId}.{persistent}.{issued}.{expires}.{tokenId}.{stamp}.{mac}</c> where
/// <c>stamp</c> is an HMAC of the user's security stamp and password hash (so a password change or
/// <see cref="IUserRepository.RotateSecurityStampAsync"/> invalidates every token of the user) and <c>mac</c> an HMAC-SHA256 of
/// everything before it, both keyed with <see cref="ServerSecret.SessionKey"/>. Logout additionally revokes the single token
/// id in memory (bounded; a restart forgets it, the browser has deleted the cookie by then).
/// </summary>
public sealed class SessionTokens(ServerSecret secret, StripWolfOptions options, TimeProvider clock)
{
    /// <summary>The cookie name</summary>
    public const string CookieName = "stripwolf_session";

    private const int MaxRevoked = 10_000;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _revoked = new(StringComparer.Ordinal);

    public TimeSpan Lifetime(bool persistent) => persistent
        ? TimeSpan.FromDays(Math.Clamp(options.RememberMeDays, 1, 365))
        : TimeSpan.FromHours(Math.Clamp(options.SessionHours, 1, 24 * 30));

    /// <summary>Creates a token for a user</summary>
    public (string Value, SessionToken Token) Issue(UserRecord user, bool persistent)
    {
        var now = clock.GetUtcNow();
        var token = new SessionToken(user.User.Id, Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), persistent,
            now, now + Lifetime(persistent));
        var body = string.Join('.', "v1", token.UserId, persistent ? "1" : "0",
            token.Issued.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            token.Expires.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            token.TokenId, Stamp(user));
        return (body + "." + Mac(body), token);
    }

    /// <summary>Parses and checks the signature and expiry; the caller then loads the user and calls <see cref="MatchesUser"/></summary>
    public SessionToken? Read(string value)
    {
        if (value.Length is 0 or > 512)
        {
            return null;
        }
        var lastDot = value.LastIndexOf('.');
        if (lastDot <= 0)
        {
            return null;
        }
        var body = value[..lastDot];
        var expected = Encoding.ASCII.GetBytes(Mac(body));
        var actual = Encoding.ASCII.GetBytes(value[(lastDot + 1)..]);
        if (!CryptographicOperations.FixedTimeEquals(expected, actual))
        {
            return null;
        }
        var parts = body.Split('.');
        if (parts.Length != 7 || parts[0] != "v1"
            || !long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var issued)
            || !long.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var expires))
        {
            return null;
        }
        var token = new SessionToken(parts[1], parts[5], parts[2] == "1", DateTimeOffset.FromUnixTimeSeconds(issued), DateTimeOffset.FromUnixTimeSeconds(expires));
        if (token.Expires <= clock.GetUtcNow() || _revoked.ContainsKey(token.TokenId))
        {
            return null;
        }
        return token;
    }

    /// <summary>True when the token was issued for the user's current password and security stamp</summary>
    public bool MatchesUser(string value, UserRecord user)
    {
        var parts = value.Split('.');
        if (parts.Length != 8)
        {
            return false;
        }
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(parts[6]), Encoding.ASCII.GetBytes(Stamp(user)));
    }

    /// <summary>True when more than half of the lifetime has passed (the handler then issues a fresh cookie)</summary>
    public bool ShouldRenew(SessionToken token) => clock.GetUtcNow() - token.Issued > (token.Expires - token.Issued) / 2;

    /// <summary>Revokes one token (logout)</summary>
    public void Revoke(SessionToken token)
    {
        if (_revoked.Count >= MaxRevoked)
        {
            var now = clock.GetUtcNow();
            foreach (var pair in _revoked)
            {
                if (pair.Value <= now)
                {
                    _revoked.TryRemove(pair.Key, out _);
                }
            }
        }
        if (_revoked.Count >= MaxRevoked)
        {
            // still full of live revocations: forget the ones that expire first (those sessions end soonest anyway), never
            // the new one, so a logout always ends its session
            foreach (var id in _revoked.OrderBy(pair => pair.Value).Take(MaxRevoked / 10).Select(pair => pair.Key).ToList())
            {
                _revoked.TryRemove(id, out _);
            }
        }
        _revoked[token.TokenId] = token.Expires;
    }

    private string Stamp(UserRecord user)
    {
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(secret.SessionKey, Encoding.UTF8.GetBytes("stamp|" + user.User.Id + "|" + user.SecurityStamp + "|" + user.PasswordHash), mac);
        return Base64Url.EncodeToString(mac[..16]);
    }

    private string Mac(string body)
    {
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(secret.SessionKey, Encoding.UTF8.GetBytes(body), mac);
        return Base64Url.EncodeToString(mac);
    }
}
