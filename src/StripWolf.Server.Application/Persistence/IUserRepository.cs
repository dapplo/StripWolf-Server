using StripWolf.Server.Domain;

namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>UserRepository</c></summary>
public interface IUserRepository
{
    /// <summary>Number of users (0 means the server can still be claimed)</summary>
    Task<long> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a user (Komga's defaults: all libraries unless <c>sharedLibraries</c> says otherwise). Throws
    /// <see cref="DataConflictException"/> for an existing email and <see cref="ArgumentException"/> for an unknown role.
    /// </summary>
    Task<User> CreateAsync(UserCreation creation, string passwordHash, CancellationToken cancellationToken = default);

    Task<User?> GetAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>A user with password hash by id</summary>
    Task<UserRecord?> GetRecordAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>A user with password hash by email (case-insensitive)</summary>
    Task<UserRecord?> FindByEmailAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>All users sorted by email</summary>
    Task<List<User>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Applies <c>PATCH /api/v2/users/{id}</c>; null when the user does not exist</summary>
    Task<User?> UpdateAsync(string userId, UserUpdate update, CancellationToken cancellationToken = default);

    /// <summary>Replaces the password hash; false when the user does not exist</summary>
    Task<bool> UpdatePasswordAsync(string userId, string passwordHash, CancellationToken cancellationToken = default);

    /// <summary>Gives the user a new security stamp (signs out every browser session); false when the user does not exist</summary>
    Task<bool> RotateSecurityStampAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Deletes a user with their progress and API keys; false when the user does not exist</summary>
    Task<bool> DeleteAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>What the user may see (null when the user does not exist)</summary>
    Task<LibraryAccess?> GetAccessAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Stores a new API key (only its hash). The returned DTO has an empty <c>key</c>: the host puts the secret in it once.</summary>
    Task<ApiKey> CreateApiKeyAsync(string userId, string keyHash, string comment, CancellationToken cancellationToken = default);

    /// <summary>The user's API keys with the key redacted (<c>******</c>), newest first</summary>
    Task<List<ApiKey>> ListApiKeysAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>Deletes one of the user's API keys; false when it is not theirs or does not exist</summary>
    Task<bool> DeleteApiKeyAsync(string userId, string keyId, CancellationToken cancellationToken = default);

    /// <summary>The user owning the key with this hash, null when none</summary>
    Task<ApiKeyMatch?> FindByApiKeyHashAsync(string keyHash, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records that a key was used, at most once per <paramref name="granularity"/> (default 1 hour), so calling it on every
    /// request costs one cheap UPDATE that usually matches nothing. Do it outside the request path if possible.
    /// </summary>
    Task TouchApiKeyAsync(string keyId, TimeSpan? granularity = null, CancellationToken cancellationToken = default);
}
