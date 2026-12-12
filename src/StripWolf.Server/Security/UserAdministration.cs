using StripWolf.Server.Application.Persistence;
using System.Text.RegularExpressions;
using StripWolf.Server.Configuration;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Infrastructure;

namespace StripWolf.Server.Security;

/// <summary>User creation, claim and password rules (hashing happens here, the repository only stores hashes)</summary>
public sealed partial class UserAdministration(
    IUserRepository users,
    PasswordHasher passwords,
    BasicAuthCache basicCache,
    StripWolfOptions options,
    ILogger<UserAdministration> logger)
{
    private const int MaxPasswordLength = 1024;
    private readonly SemaphoreSlim _claimLock = new(1, 1);

    /// <summary>Every role: the first admin gets them all, as Komga's claim</summary>
    public static IReadOnlyList<string> AllRoles => UserRoles.Assignable;

    public static string ValidateEmail(string? email)
    {
        var trimmed = email?.Trim() ?? "";
        if (trimmed.Length is 0 or > 320 || !EmailPattern().IsMatch(trimmed))
        {
            throw ApiException.BadRequest("Invalid email address");
        }
        return trimmed;
    }

    public void ValidatePassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < options.MinPasswordLength || password.Length > MaxPasswordLength)
        {
            throw ApiException.BadRequest($"The password must have at least {options.MinPasswordLength} characters");
        }
    }

    /// <summary><c>POST /api/v1/claim</c>: creates the first admin, only while there is no user</summary>
    public async Task<User> ClaimAsync(string? email, string? password, CancellationToken cancellationToken)
    {
        var validEmail = ValidateEmail(email);
        ValidatePassword(password);
        await _claimLock.WaitAsync(cancellationToken);
        try
        {
            if (await users.CountAsync(cancellationToken) > 0)
            {
                throw ApiException.BadRequest("This server has already been claimed");
            }
            var user = await users.CreateAsync(new UserCreation { Email = validEmail, Roles = AllRoles }, passwords.Hash(password!), cancellationToken);
            logger.LogInformation("The server was claimed by {Email}", validEmail);
            return user;
        }
        finally
        {
            _claimLock.Release();
        }
    }

    /// <summary>Creates the admin from <c>StripWolf:AdminEmail</c>/<c>AdminPassword</c> when the database has no user</summary>
    public async Task CreateConfiguredAdminAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(options.AdminEmail) || string.IsNullOrEmpty(options.AdminPassword))
        {
            if (await users.CountAsync(cancellationToken) == 0)
            {
                logger.LogWarning("No user exists yet: open the server in a browser to claim it (or set StripWolf__AdminEmail and StripWolf__AdminPassword)");
            }
            return;
        }
        try
        {
            await ClaimAsync(options.AdminEmail, options.AdminPassword, cancellationToken);
        }
        catch (ApiException exception) when (exception.Message.Contains("claimed", StringComparison.Ordinal))
        {
            // Users exist already: the configured admin is only used for an empty database
        }
        catch (ApiException exception)
        {
            logger.LogError("The configured admin was not created: {Reason}", exception.Message);
        }
    }

    public async Task<User> CreateAsync(UserCreation creation, CancellationToken cancellationToken)
    {
        var email = ValidateEmail(creation.Email);
        ValidatePassword(creation.Password);
        return await users.CreateAsync(creation with { Email = email }, passwords.Hash(creation.Password), cancellationToken);
    }

    /// <summary>Sets a new password (the repository also rotates the security stamp, ending browser sessions); false when unknown</summary>
    public async Task<bool> ChangePasswordAsync(string userId, string? password, CancellationToken cancellationToken)
    {
        ValidatePassword(password);
        var changed = await users.UpdatePasswordAsync(userId, passwords.Hash(password!), cancellationToken);
        basicCache.Invalidate(userId);
        return changed;
    }

    public async Task<bool> DeleteAsync(string userId, CancellationToken cancellationToken)
    {
        var deleted = await users.DeleteAsync(userId, cancellationToken);
        basicCache.Invalidate(userId);
        return deleted;
    }

    [GeneratedRegex("^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$")]
    private static partial Regex EmailPattern();
}
