using Microsoft.AspNetCore.Builder;

namespace StripWolf.Server.Web.Security;

/// <summary>
/// What an API key may not do: the steps that would hand out an account (a password change, a new API key, a pairing or browser
/// sign-in code; for an admin's key also creating, changing or deleting users, and downloading, uploading, restoring or deleting
/// backups, which hold the server secret and every password hash) need the password (Basic) or a browser session. A key is the credential most likely to leak (it sits on a phone
/// or in a reader app), so a leaked key reads and tracks progress but cannot take the account over. A deliberate deviation from
/// Komga, which lets a key do everything (docs/api-auth.md, "What an API key cannot do").
/// </summary>
public static class AccountChanges
{
    public const string ApiKeyRefused = "This needs the password or a browser session; an API key cannot change the account's credentials";

    /// <summary>Answers 403 for requests authenticated by an API key</summary>
    public static TBuilder RequirePasswordOrSession<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(static (context, next) =>
            context.HttpContext.CurrentUserOrNull() is { Kind: AuthKind.ApiKey }
                ? throw new ServiceException(ServiceError.Forbidden, ApiKeyRefused)
                : next(context));
}
