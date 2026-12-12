namespace StripWolf.Server.Application.Security;

/// <summary>How a request was authenticated</summary>
public enum AuthKind
{
    ApiKey,
    Basic,
    Cookie,
}

/// <summary>The authenticated caller, set by the authentication of the API adapters</summary>
public sealed record AuthenticatedUser(UserRecord Record, LibraryAccess Access, AuthKind Kind, SessionToken? Session = null)
{
    public User User => Record.User;

    public string Id => Record.User.Id;

    public bool IsAdmin => Record.IsAdmin;

    public bool HasRole(string role) => Record.User.Roles.Contains(role);
}

