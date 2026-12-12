using System.Security.Cryptography;

namespace StripWolf.Server.Domain;

/// <summary>
/// Time-sortable ids like Komga's: a 64-bit TSID (42 bits of milliseconds since 2020-01-01 UTC, 22 bits of counter that
/// starts at a random value each millisecond) written as 13 Crockford base32 characters. Monotonic and collision-free
/// within a process; random enough across processes.
/// </summary>
public static class Tsid
{
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private const int CounterBits = 22;
    private const long CounterMask = (1L << CounterBits) - 1;
    private static readonly long Epoch = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
    private static readonly Lock Gate = new();
    private static long _lastMillis = -1;
    private static long _counter;

    /// <summary>A new id</summary>
    public static string New() => Encode(NewNumber());

    /// <summary>A new id as a number</summary>
    public static long NewNumber()
    {
        lock (Gate)
        {
            var millis = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - Epoch, 0);
            if (millis > _lastMillis)
            {
                _lastMillis = millis;
                // random start in the lower half so a burst still has room to count up
                _counter = RandomNumberGenerator.GetInt32(0, 1 << (CounterBits - 1));
            }
            else
            {
                _counter++;
                if (_counter > CounterMask)
                {
                    // more than 2^21 ids in one millisecond: borrow the next millisecond (stays monotonic)
                    _lastMillis++;
                    _counter = 0;
                }
            }
            return (_lastMillis << CounterBits) | _counter;
        }
    }

    /// <summary>Encodes a TSID number as 13 Crockford base32 characters</summary>
    public static string Encode(long value)
    {
        Span<char> chars = stackalloc char[13];
        var v = (ulong)value;
        for (var i = 12; i >= 0; i--)
        {
            chars[i] = Alphabet[(int)(v & 31)];
            v >>= 5;
        }
        return new string(chars);
    }

    /// <summary>true when <paramref name="value"/> looks like a TSID (13 Crockford base32 characters)</summary>
    public static bool IsValid(string? value)
    {
        if (value is not { Length: 13 })
        {
            return false;
        }
        foreach (var c in value)
        {
            if (Alphabet.IndexOf(char.ToUpperInvariant(c)) < 0)
            {
                return false;
            }
        }
        return true;
    }
}
