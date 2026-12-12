using StripWolf.Server.Domain;


namespace StripWolf.Server.Application.Persistence;

/// <summary>A user with the stored password hash (an opaque string; hashing and verification are the host's job)</summary>
public sealed record UserRecord(User User, string PasswordHash)
{
    public bool IsAdmin => User.Roles.Contains(UserRoles.Admin);

    /// <summary>Random value that changes on every password change and on <see cref="UserRepository.RotateSecurityStampAsync"/>; session tokens are bound to it</summary>
    public string SecurityStamp { get; init; } = "";
}


/// <summary>An API key found by its hash</summary>
public sealed record ApiKeyMatch(string KeyId, UserRecord User);
