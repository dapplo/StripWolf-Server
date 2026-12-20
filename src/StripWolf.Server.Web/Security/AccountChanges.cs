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

    /// <summary>The header of <see cref="RequireCurrentPassword"/>: the caller's own password, UTF-8 as base64 (a header holds no umlauts)</summary>
    public const string CurrentPasswordHeader = "X-Current-Password";

    public const string CurrentPasswordWrong = "The current password is missing or wrong";

    /// <summary>
    /// A password change from a browser session must prove the password again (<see cref="CurrentPasswordHeader"/>): a session left
    /// open on a shared device, or a stolen cookie, then cannot lock the owner out, and an admin's cannot take other accounts. A
    /// Basic request has just proven it, an API key is refused before (<see cref="RequirePasswordOrSession"/>). Wrong passwords
    /// count for the sign-in throttle of the address and the account, and answer 403 (not 401: the session itself is fine).
    /// </summary>
    public static TBuilder RequireCurrentPassword<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(static (context, next) =>
        {
            CheckCurrentPassword(context.HttpContext);
            return next(context);
        });

    /// <summary>
    /// The check of <see cref="RequireCurrentPassword"/>, for an endpoint that needs it only sometimes (a setup link for a user who
    /// already has a password): throws 403 or 429 when a browser session sent no or a wrong current password
    /// </summary>
    public static void CheckCurrentPassword(HttpContext http)
    {
        if (http.CurrentUserOrNull() is not { Kind: AuthKind.Cookie } user)
        {
            return;
        }
        var throttle = http.RequestServices.GetRequiredService<LoginThrottle>();
        var address = LoginThrottle.AddressKey(http.Connection.RemoteIpAddress);
        var email = user.User.Email;
        if (throttle.RetryAfter(address, email) is { } wait)
        {
            throw new ServiceException(ServiceError.TooManyRequests, "Too many attempts, try again later")
            {
                Headers = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["Retry-After"] = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                },
            };
        }
        if (!TryReadCurrentPassword(http, out var given)
            || !http.RequestServices.GetRequiredService<PasswordHasher>().Verify(given, user.Record.PasswordHash))
        {
            throttle.Failure(address, email);
            throw new ServiceException(ServiceError.Forbidden, CurrentPasswordWrong);
        }
    }

    private static bool TryReadCurrentPassword(HttpContext context, out string password)
    {
        password = "";
        var header = context.Request.Headers[CurrentPasswordHeader].ToString();
        if (header.Length is 0 or > 2048)
        {
            return false;
        }
        try
        {
            password = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(header));
            return password.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Answers 403 for requests authenticated by an API key</summary>
    public static TBuilder RequirePasswordOrSession<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(static (context, next) =>
            context.HttpContext.CurrentUserOrNull() is { Kind: AuthKind.ApiKey }
                ? throw new ServiceException(ServiceError.Forbidden, ApiKeyRefused)
                : next(context));
}
