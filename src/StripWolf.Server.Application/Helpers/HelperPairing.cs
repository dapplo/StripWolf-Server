using System.Security.Cryptography;
using System.Text;

namespace StripWolf.Server.Application.Helpers;

/// <summary>
/// The code an admin makes for a new helper (docs/helpers.md): short, for typing, good for one helper and a few minutes. Kept in memory
/// alone; a new one replaces the one before.
/// </summary>
public sealed class HelperPairing(IHelperRepository helpers, ApiKeyService keys, TimeProvider clock)
{
    public static readonly TimeSpan Valid = TimeSpan.FromMinutes(15);

    /// <summary>Longest name of a helper</summary>
    public const int MaxNameLength = 60;

    private readonly Lock _lock = new();
    private string? _code;
    private DateTimeOffset _expires;

    /// <summary>A new code and when it expires (UTC)</summary>
    public (string Code, DateTime Expires) NewCode()
    {
        lock (_lock)
        {
            _code = PairingCodes.NewShortCode();
            _expires = clock.GetUtcNow() + Valid;
            return (_code, _expires.UtcDateTime);
        }
    }

    /// <summary>Turns the code (<see cref="PairingCodes.Parse"/>) into a new helper with a key; null when it is not the valid one</summary>
    public async Task<(string Id, string Key)?> RedeemAsync(string code, string? name, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_code is null || clock.GetUtcNow() >= _expires || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(_code), Encoding.UTF8.GetBytes(code)))
            {
                return null;
            }
            _code = null;
        }
        var key = ApiKeyService.NewKey();
        return (await helpers.CreateAsync(CleanName(name), keys.Hash(key), cancellationToken), key);
    }

    private static string CleanName(string? name)
    {
        var clean = new string([.. (name ?? "").Where(character => !char.IsControl(character))]).Trim();
        return clean.Length == 0 ? "PC" : clean.Length > MaxNameLength ? clean[..MaxNameLength].Trim() : clean;
    }
}
