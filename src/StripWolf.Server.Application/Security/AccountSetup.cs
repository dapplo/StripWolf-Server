using System.Security.Cryptography;
using System.Text;

namespace StripWolf.Server.Application.Security;

/// <summary>
/// Setup links (docs/api-auth.md, "Setup links"): an admin adds a user without choosing a password for them, and gives them a
/// one-time link instead (to send, or as a QR code); whoever opens it chooses the account's password and is signed in. The same link
/// lets a user who forgot their password choose a new one. The code is 256 random bits; only an HMAC of it, keyed with a key derived
/// from the server secret, is stored. A link works once, for <see cref="StripWolfOptions.SetupLinkDays"/> days, at most one per user
/// (a new one replaces the old), and only while the user's security stamp is unchanged: a password change or "sign out everywhere"
/// ends it. Wrong codes count like failed sign-ins (the endpoints apply the throttle).
/// </summary>
public sealed class AccountSetup(
    IAccountSetupRepository setups,
    UserAdministration administration,
    PasswordHasher passwords,
    BasicAuthCache basicCache,
    ServerSecret secret,
    StripWolfOptions options,
    TimeProvider clock,
    ILogger<AccountSetup> logger)
{
    /// <summary>A made link: the address to give the user and when it stops working</summary>
    public sealed record Link(string UserId, string Url, DateTime Expires);

    /// <summary>
    /// Makes a new link for <paramref name="userId"/> (replacing an earlier one) that leads to <paramref name="baseUrl"/>. Null when
    /// the user does not exist.
    /// </summary>
    public async Task<Link?> CreateAsync(string userId, string? createdBy, string baseUrl, CancellationToken cancellationToken)
    {
        var code = PairingCodes.NewLongCode();
        var expires = clock.GetUtcNow().UtcDateTime.AddDays(Math.Clamp(options.SetupLinkDays, 1, 30));
        expires = expires.AddTicks(-(expires.Ticks % TimeSpan.TicksPerSecond));
        if (!await setups.CreateAsync(userId, Hash(code), expires, createdBy, cancellationToken))
        {
            return null;
        }
        logger.LogInformation("A setup link for user {UserId} was made, valid until {Expires:u}", userId, expires);
        return new Link(userId, PairingAddress.SetupLink(baseUrl, code), expires);
    }

    /// <summary>The user of a valid link, null for anything else (unknown, used, expired, ended by a password change, malformed)</summary>
    public async Task<AccountSetupUser?> FindAsync(string? code, CancellationToken cancellationToken) =>
        Parse(code) is { } valid ? await setups.FindAsync(Hash(valid), cancellationToken) : null;

    /// <summary>
    /// Sets the password with a link: throws 400 when the password is too short (the link stays usable), null when the link is not
    /// valid. On success every session and unused pairing code of the user ends and the link is gone.
    /// </summary>
    public async Task<AccountSetupUser?> CompleteAsync(string? code, string? password, CancellationToken cancellationToken)
    {
        if (Parse(code) is not { } valid)
        {
            return null;
        }
        administration.ValidatePassword(password);
        var user = await setups.CompleteAsync(Hash(valid), passwords.Hash(password!), cancellationToken);
        if (user is not null)
        {
            basicCache.Invalidate(user.UserId);
            logger.LogInformation("{Email} chose a password with a setup link", user.Email);
        }
        return user;
    }

    /// <summary>Ends the user's link; false when there was none</summary>
    public Task<bool> RevokeAsync(string userId, CancellationToken cancellationToken) => setups.DeleteAsync(userId, cancellationToken);

    /// <summary>A code as sent: 43 characters of base64url, null for anything else</summary>
    private static string? Parse(string? code)
    {
        var trimmed = code?.Trim();
        return trimmed is { Length: PairingCodes.LongCodeLength } && trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? trimmed : null;
    }

    private string Hash(string code) => Convert.ToHexStringLower(HMACSHA256.HashData(secret.AccountSetupKey, Encoding.UTF8.GetBytes(code)));
}
