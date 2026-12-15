using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;


namespace StripWolf.Server.Web.Security;

/// <summary>Accessors for the authenticated caller</summary>
public static class CurrentUserExtensions
{
    internal const string ItemKey = "stripwolf.user";
    internal const string RetryAfterKey = "stripwolf.retry-after";
    internal const string FailedSignInKey = "stripwolf.failed-sign-in";

    /// <summary>
    /// Marks the request as a failed sign-in for the access log (<see cref="Infrastructure.AccessLogMiddleware"/>): wrong credentials,
    /// an unknown API key or pairing code, or a sign-in refused because of earlier failures
    /// </summary>
    public static void MarkFailedSignIn(this HttpContext context, string? account) => context.Items[FailedSignInKey] = account ?? "";

    /// <summary>True (with the account name tried, or null) when <see cref="MarkFailedSignIn"/> was called</summary>
    public static bool FailedSignIn(this HttpContext context, out string? account)
    {
        if (context.Items[FailedSignInKey] is string tried)
        {
            account = tried.Length > 0 ? tried : null;
            return true;
        }
        account = null;
        return false;
    }

    /// <summary>The caller; endpoints behind the fallback policy always have one</summary>
    public static AuthenticatedUser CurrentUser(this HttpContext context) =>
        context.Items[ItemKey] as AuthenticatedUser ?? throw new InvalidOperationException("The request is not authenticated.");

    public static AuthenticatedUser? CurrentUserOrNull(this HttpContext context) => context.Items[ItemKey] as AuthenticatedUser;

    /// <summary>The browser asked not to get a Basic challenge (no login dialog)</summary>
    public static bool IsXmlHttpRequest(this HttpRequest request) =>
        string.Equals(request.Headers["X-Requested-With"].ToString(), "XMLHttpRequest", StringComparison.Ordinal);
}

/// <summary>Writes and removes the session cookie</summary>
public static class SessionCookie
{
    public static void Append(HttpContext context, string value, SessionToken token)
    {
        context.Response.Cookies.Append(SessionTokens.CookieName, value, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = context.Request.IsHttps,
            Path = "/",
            IsEssential = true,
            Expires = token.Persistent ? token.Expires : null,
        });
    }

    public static void Delete(HttpContext context)
    {
        context.Response.Cookies.Delete(SessionTokens.CookieName, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Strict,
            Secure = context.Request.IsHttps,
            Path = "/",
        });
    }
}

/// <summary>
/// The single authentication scheme: <c>X-API-Key</c>, then <c>Authorization: Basic</c>, then the session cookie. Failed API key
/// and Basic attempts count for <see cref="LoginThrottle"/>; a blocked client gets 429 without its credentials being checked.
/// The challenge is 401 with <c>WWW-Authenticate: Basic</c> (as Komga) unless the request carries
/// <c>X-Requested-With: XMLHttpRequest</c>, so browsers do not pop up a login dialog.
/// </summary>
public sealed class StripWolfAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    IUserRepository users,
    PasswordHasher passwords,
    ApiKeyService apiKeys,
    BasicAuthCache basicCache,
    LoginThrottle throttle,
    SessionTokens sessions) : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    public const string SchemeName = "StripWolf";

    private const int MaxEmailLength = 320;
    private const int MaxPasswordLength = 1024;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var address = LoginThrottle.AddressKey(Context.Connection.RemoteIpAddress);
        var apiKey = Request.Headers["X-API-Key"].ToString();
        if (apiKey.Length > 0)
        {
            return await ApiKeyAsync(apiKey, address);
        }

        var authorization = Request.Headers.Authorization.ToString();
        if (authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return await BasicAsync(authorization, address);
        }

        if (Request.Cookies.TryGetValue(SessionTokens.CookieName, out var cookie) && !string.IsNullOrEmpty(cookie))
        {
            return await CookieAsync(cookie);
        }

        return AuthenticateResult.NoResult();
    }

    private async Task<AuthenticateResult> ApiKeyAsync(string key, string address)
    {
        // A key is 256 random bits and checking one is a cheap lookup, so a valid key is never throttled: clients behind
        // one address (a reverse proxy) must not be locked out by somebody else's failures. Failures still count.
        var match = key.Length <= 256 ? await users.FindByApiKeyHashAsync(apiKeys.Hash(key), Context.RequestAborted) : null;
        if (match is null)
        {
            throttle.Failure(address, null);
            Context.MarkFailedSignIn(null);
            return AuthenticateResult.Fail("Invalid API key");
        }
        if (apiKeys.ShouldRecordUse(match.KeyId))
        {
            try
            {
                await users.TouchApiKeyAsync(match.KeyId, cancellationToken: Context.RequestAborted);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Logger.LogDebug(exception, "Could not record the API key use");
            }
        }
        return Success(match.User, AuthKind.ApiKey);
    }

    private async Task<AuthenticateResult> BasicAsync(string header, string address)
    {
        if (!TryParseBasic(header, out var email, out var password))
        {
            return AuthenticateResult.Fail("Malformed Basic credentials");
        }

        var cacheKey = basicCache.KeyOf(header);
        if (basicCache.Get(cacheKey) is { } cached)
        {
            var current = await users.GetRecordAsync(cached.UserId, Context.RequestAborted);
            if (current is not null && current.PasswordHash == cached.PasswordHash)
            {
                return Success(current, AuthKind.Basic);
            }
        }

        if (Blocked(address, email))
        {
            Context.MarkFailedSignIn(email);
            return AuthenticateResult.Fail("Too many failed attempts");
        }
        var record = await users.FindByEmailAsync(email, Context.RequestAborted);
        bool valid;
        if (record is null)
        {
            passwords.VerifyDummy(password);
            valid = false;
        }
        else
        {
            valid = passwords.Verify(password, record.PasswordHash);
        }
        if (!valid)
        {
            throttle.Failure(address, email);
            Context.MarkFailedSignIn(email);
            Logger.LogInformation("Failed login for {Email} from {Address}", email, address);
            return AuthenticateResult.Fail("Invalid credentials");
        }
        throttle.Success(address, email);
        basicCache.Add(cacheKey, record!.User.Id, record.PasswordHash);
        return Success(record, AuthKind.Basic);
    }

    private async Task<AuthenticateResult> CookieAsync(string value)
    {
        var token = sessions.Read(value);
        if (token is null)
        {
            return AuthenticateResult.Fail("Invalid session");
        }
        var record = await users.GetRecordAsync(token.UserId, Context.RequestAborted);
        if (record is null || !sessions.MatchesUser(value, record))
        {
            return AuthenticateResult.Fail("Invalid session");
        }
        if (sessions.ShouldRenew(token))
        {
            // The old token stays valid until it expires: the browser's parallel requests (a page of covers) still carry it
            var (renewed, renewedToken) = sessions.Issue(record, token.Persistent);
            SessionCookie.Append(Context, renewed, renewedToken);
            token = renewedToken;
        }
        return Success(record, AuthKind.Cookie, token);
    }

    private bool Blocked(string address, string? account)
    {
        if (throttle.RetryAfter(address, account) is { } wait)
        {
            Context.Items[CurrentUserExtensions.RetryAfterKey] = wait;
            return true;
        }
        return false;
    }

    private AuthenticateResult Success(UserRecord record, AuthKind kind, SessionToken? session = null)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, record.User.Id),
            new(ClaimTypes.Name, record.User.Email),
            new("stripwolf:auth", kind.ToString()),
        };
        foreach (var role in record.User.Roles)
        {
            claims.Add(new Claim(ClaimTypes.Role, role));
        }
        Context.Items[CurrentUserExtensions.ItemKey] = new AuthenticatedUser(record, LibraryAccess.Of(record.User), kind, session);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        if (Context.Items[CurrentUserExtensions.RetryAfterKey] is TimeSpan wait)
        {
            Response.StatusCode = StatusCodes.Status429TooManyRequests;
            Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            return Task.CompletedTask;
        }
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        if (!Request.IsXmlHttpRequest())
        {
            Response.Headers.WWWAuthenticate = "Basic realm=\"Realm\"";
        }
        return Task.CompletedTask;
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }

    /// <summary>Parses <c>Basic base64(email:password)</c> (UTF-8)</summary>
    public static bool TryParseBasic(string header, out string email, out string password)
    {
        email = "";
        password = "";
        if (!AuthenticationHeaderValue.TryParse(header, out var value) || value.Parameter is not { Length: > 0 and <= 4096 } parameter)
        {
            return false;
        }
        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(parameter));
        }
        catch (FormatException)
        {
            return false;
        }
        var colon = decoded.IndexOf(':');
        if (colon <= 0)
        {
            return false;
        }
        email = decoded[..colon].Trim();
        password = decoded[(colon + 1)..];
        return email.Length <= MaxEmailLength && password.Length <= MaxPasswordLength;
    }
}
