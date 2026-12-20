namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>AccountSetupRepository</c> (setup links, docs/api-auth.md, "Setup links")</summary>
public interface IAccountSetupRepository
{
    /// <summary>
    /// Stores the setup link of a user (only the HMAC of its code), bound to the user's current security stamp; it replaces an
    /// earlier link of the user. False when the user does not exist.
    /// </summary>
    Task<bool> CreateAsync(string userId, string codeHash, DateTime expires, string? createdBy, CancellationToken cancellationToken = default);

    /// <summary>The user a link belongs to, when the link is unexpired and still bound to the user's security stamp; null otherwise</summary>
    Task<AccountSetupUser?> FindAsync(string codeHash, CancellationToken cancellationToken = default);

    /// <summary>
    /// Uses a link: when it is valid (as <see cref="FindAsync"/>), sets the password hash, gives the user a new security stamp (every
    /// session ends, every unused pairing code too) and deletes the link, in one transaction. Null when the link is not valid.
    /// </summary>
    Task<AccountSetupUser?> CompleteAsync(string codeHash, string passwordHash, CancellationToken cancellationToken = default);

    /// <summary>Deletes the user's link; false when there was none</summary>
    Task<bool> DeleteAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>For the admin's user list: every user without a password and every user with a link, with the link's expiry</summary>
    Task<IReadOnlyList<AccountSetupState>> ListAsync(CancellationToken cancellationToken = default);
}

/// <summary>The user of a valid setup link</summary>
public sealed record AccountSetupUser(string UserId, string Email, DateTime Expires);

/// <summary>
/// The setup state of a user: <see cref="PasswordSet"/> false for a user who has never chosen a password; <see cref="LinkExpires"/>
/// the expiry of their link (in the past: expired), null when they have none (or it was ended by a password change)
/// </summary>
public sealed record AccountSetupState(string UserId, bool PasswordSet, DateTime? LinkExpires);
