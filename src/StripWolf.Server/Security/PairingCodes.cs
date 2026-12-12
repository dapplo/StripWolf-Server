using System.Security.Cryptography;
using System.Text;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Security;

/// <summary>
/// The codes of a pairing (docs/stripwolf-api.md, "Pairing"): a long code of 256 random bits (base64url, 43 characters) for the QR
/// code, and a short code of 8 characters of a 32-character alphabet (40 bits) for typing. Only HMAC-SHA256 values of the codes,
/// keyed with a key derived from the server secret, are stored, so a code is found by its hash in constant time.
/// </summary>
public sealed class PairingCodes(ServerSecret secret)
{
    /// <summary>Length of a long code</summary>
    public const int LongCodeLength = 43;

    public static string NewLongCode() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string NewShortCode()
    {
        Span<char> code = stackalloc char[PairingAddress.ShortCodeLength];
        for (var i = 0; i < code.Length; i++)
        {
            code[i] = PairingAddress.ShortCodeAlphabet[RandomNumberGenerator.GetInt32(PairingAddress.ShortCodeAlphabet.Length)];
        }
        return new string(code);
    }

    /// <summary>
    /// Reads a code as entered: a short code (any case, spaces and dashes ignored) or a long code. Null for anything else.
    /// </summary>
    public static (string Code, bool Short)? Parse(string? input)
    {
        if (string.IsNullOrEmpty(input) || input.Length > 100)
        {
            return null;
        }
        var trimmed = input.Trim();
        if (trimmed.Length == LongCodeLength && trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return (trimmed, false);
        }
        var compact = new string([.. trimmed.Where(c => c is not ('-' or ' ')).Select(char.ToUpperInvariant)]);
        return compact.Length == PairingAddress.ShortCodeLength && compact.All(c => PairingAddress.ShortCodeAlphabet.Contains(c, StringComparison.Ordinal))
            ? (compact, true)
            : null;
    }

    /// <summary>
    /// The stored HMAC of a code. Browser sign-in codes are hashed under another label than app codes, so a code made for one
    /// purpose is simply not found by the other endpoint (no purpose column, no way to confuse them).
    /// </summary>
    public string Hash(string code, bool shortCode, bool browser = false)
    {
        Span<byte> mac = stackalloc byte[32];
        var label = (browser ? "browser-" : "") + (shortCode ? "short:" : "long:");
        HMACSHA256.HashData(secret.PairingKey, Encoding.UTF8.GetBytes(label + code), mac);
        return Convert.ToHexStringLower(mac);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// A server-wide limit on wrong short codes, on top of the per-address <see cref="LoginThrottle"/>: after
/// <see cref="MaxFailures"/> wrong short codes within <see cref="Window"/> (from any addresses), short codes are refused until the
/// window has passed; the QR code's long code keeps working. With at most a few live short codes of 40 bits, this caps an
/// attacker spread over many addresses at 2 880 guesses a day.
/// </summary>
public sealed class ShortCodeGuard(TimeProvider clock)
{
    public const int MaxFailures = 20;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly Queue<DateTimeOffset> _failures = new();
    private readonly object _lock = new();

    /// <summary>How long short codes are refused, or null when they are accepted</summary>
    public TimeSpan? RetryAfter()
    {
        lock (_lock)
        {
            Expire();
            return _failures.Count >= MaxFailures ? _failures.Peek() + Window - clock.GetUtcNow() : null;
        }
    }

    public void Failure()
    {
        lock (_lock)
        {
            Expire();
            if (_failures.Count < MaxFailures)
            {
                _failures.Enqueue(clock.GetUtcNow());
            }
        }
    }

    private void Expire()
    {
        var now = clock.GetUtcNow();
        while (_failures.Count > 0 && now - _failures.Peek() >= Window)
        {
            _failures.Dequeue();
        }
    }
}
