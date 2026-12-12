using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace StripWolf.Server.Application.Security;

/// <summary>API keys: 32 random bytes as 64 lowercase hex characters, stored only as HMAC-SHA256 with the server secret</summary>
public sealed class ApiKeyService(ServerSecret secret, TimeProvider clock)
{
    private const int MaxTracked = 1000;
    private static readonly TimeSpan UseGranularity = TimeSpan.FromHours(1);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastRecorded = new(StringComparer.Ordinal);

    /// <summary>
    /// True at most once per hour and key: the "last used" date is written through the single database writer,
    /// which must not be taken for every request of a client (it would queue behind a running scan).
    /// </summary>
    public bool ShouldRecordUse(string keyId)
    {
        var now = clock.GetUtcNow();
        if (_lastRecorded.TryGetValue(keyId, out var last) && now - last < UseGranularity)
        {
            return false;
        }
        if (_lastRecorded.Count >= MaxTracked)
        {
            _lastRecorded.Clear();
        }
        _lastRecorded[keyId] = now;
        return true;
    }

    /// <summary>A new random key (shown to the user once)</summary>
    public static string NewKey() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>The stored hash of a key (deterministic, so it can be looked up)</summary>
    public string Hash(string key)
    {
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(secret.ApiKeyKey, Encoding.UTF8.GetBytes(key), mac);
        return Convert.ToHexStringLower(mac);
    }
}

/// <summary>
/// Caches successful Basic verifications for a few minutes so PBKDF2 does not run on every request of a Komga client.
/// Keyed by an HMAC of the whole Authorization header with a per-process random key (the cache never holds the password),
/// bounded, and invalidated per user on password change or deletion (it also stores the password hash it verified against,
/// which the handler compares with the current one).
/// </summary>
public sealed class BasicAuthCache(TimeProvider clock)
{
    private const int MaxEntries = 1000;
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    private sealed record Entry(string UserId, string PasswordHash, DateTimeOffset Expires);

    public string KeyOf(string authorizationHeader)
    {
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(authorizationHeader), mac);
        return Convert.ToHexString(mac);
    }

    /// <summary>The user id and the password hash the header was verified against, when cached and fresh</summary>
    public (string UserId, string PasswordHash)? Get(string key)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            if (entry.Expires > clock.GetUtcNow())
            {
                return (entry.UserId, entry.PasswordHash);
            }
            _entries.TryRemove(key, out _);
        }
        return null;
    }

    public void Add(string key, string userId, string passwordHash)
    {
        if (_entries.Count >= MaxEntries)
        {
            var now = clock.GetUtcNow();
            foreach (var pair in _entries)
            {
                if (pair.Value.Expires <= now)
                {
                    _entries.TryRemove(pair.Key, out _);
                }
            }
            if (_entries.Count >= MaxEntries)
            {
                _entries.Clear();
            }
        }
        _entries[key] = new Entry(userId, passwordHash, clock.GetUtcNow() + Ttl);
    }

    /// <summary>Forgets every cached verification of a user (password change, deletion)</summary>
    public void Invalidate(string userId)
    {
        foreach (var pair in _entries)
        {
            if (pair.Value.UserId == userId)
            {
                _entries.TryRemove(pair.Key, out _);
            }
        }
    }
}

/// <summary>
/// Brute-force protection for logins (Basic, API keys): failures per client address and per account, in memory, with an
/// exponential delay after a few free attempts. While a key is blocked, credentials are not even checked (429 with Retry-After).
/// Both dictionaries are bounded. IPv6 addresses count per /64 network.
/// </summary>
public sealed class LoginThrottle(TimeProvider clock)
{
    private const int FreeAttempts = 5;
    private const int MaxEntries = 10_000;
    private static readonly TimeSpan MaxAddressDelay = TimeSpan.FromMinutes(15);
    // An attacker can lock an account; keep that short so the owner is not locked out for long
    private static readonly TimeSpan MaxAccountDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Forget = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, State> _addresses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, State> _accounts = new(StringComparer.OrdinalIgnoreCase);

    private sealed class State
    {
        public int Failures;
        public DateTimeOffset BlockedUntil;
        public DateTimeOffset LastFailure;
    }

    /// <summary>How long the caller must wait, or null when it may try now</summary>
    public TimeSpan? RetryAfter(string address, string? account)
    {
        var now = clock.GetUtcNow();
        var wait = TimeSpan.Zero;
        if (_addresses.TryGetValue(address, out var a) && a.BlockedUntil > now)
        {
            wait = a.BlockedUntil - now;
        }
        if (account is not null && _accounts.TryGetValue(account, out var u) && u.BlockedUntil > now && u.BlockedUntil - now > wait)
        {
            wait = u.BlockedUntil - now;
        }
        return wait > TimeSpan.Zero ? wait : null;
    }

    public void Failure(string address, string? account)
    {
        var now = clock.GetUtcNow();
        Record(_addresses, address, now, MaxAddressDelay);
        if (account is not null)
        {
            Record(_accounts, account, now, MaxAccountDelay);
        }
    }

    public void Success(string address, string? account)
    {
        _addresses.TryRemove(address, out _);
        if (account is not null)
        {
            _accounts.TryRemove(account, out _);
        }
    }

    private static void Record(ConcurrentDictionary<string, State> map, string key, DateTimeOffset now, TimeSpan maxDelay)
    {
        if (map.Count >= MaxEntries && !map.ContainsKey(key))
        {
            foreach (var pair in map)
            {
                if (now - pair.Value.LastFailure > Forget)
                {
                    map.TryRemove(pair.Key, out _);
                }
            }
            if (map.Count >= MaxEntries)
            {
                // Still full of recent failures: drop the oldest half instead of growing without bound
                var oldest = map.OrderBy(pair => pair.Value.LastFailure).Take(MaxEntries / 2).Select(pair => pair.Key).ToList();
                foreach (var old in oldest)
                {
                    map.TryRemove(old, out _);
                }
            }
        }
        var state = map.GetOrAdd(key, _ => new State());
        lock (state)
        {
            if (now - state.LastFailure > Forget)
            {
                state.Failures = 0;
            }
            state.Failures++;
            state.LastFailure = now;
            if (state.Failures > FreeAttempts)
            {
                var exponent = Math.Min(state.Failures - FreeAttempts - 1, 20);
                var delay = TimeSpan.FromSeconds(Math.Pow(2, exponent));
                state.BlockedUntil = now + (delay > maxDelay ? maxDelay : delay);
            }
        }
    }

    /// <summary>The throttling key of a client address (IPv6 by /64)</summary>
    public static string AddressKey(System.Net.IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            var bytes = address.GetAddressBytes();
            return Convert.ToHexString(bytes, 0, 8) + "::/64";
        }
        return address.ToString();
    }
}
