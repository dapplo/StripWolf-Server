using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace StripWolf.Server.Web.Security;

/// <summary>
/// The scheme of the helpers (docs/helpers.md): <c>Authorization: Bearer &lt;key&gt;</c>. Only the policy <see cref="Policies.Helper"/>
/// uses it and that policy takes nothing else, so a helper's key opens the helper endpoints and no other, and no user's sign-in opens
/// those. A wrong key counts for <see cref="LoginThrottle"/> like a wrong API key.
/// </summary>
public sealed class HelperAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory loggerFactory,
    UrlEncoder encoder,
    IHelperRepository helpers,
    ApiKeyService keys,
    LoginThrottle throttle) : AuthenticationHandler<AuthenticationSchemeOptions>(options, loggerFactory, encoder)
{
    public const string SchemeName = "Helper";

    private const string Prefix = "Bearer ";
    private const string ItemKey = "stripwolf.helper";

    /// <summary>The helper that makes the request; endpoints with <see cref="Policies.Helper"/> always have one</summary>
    public static Helper Current(HttpContext context) =>
        context.Items[ItemKey] as Helper ?? throw new InvalidOperationException("The request is not from a helper.");

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var authorization = Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
        {
            return AuthenticateResult.NoResult();
        }
        var key = authorization[Prefix.Length..].Trim();
        if (key.Length is 0 or > 256 || await helpers.FindByKeyHashAsync(keys.Hash(key), Context.RequestAborted) is not { } helper)
        {
            throttle.Failure(LoginThrottle.AddressKey(Context.Connection.RemoteIpAddress), null);
            Context.MarkFailedSignIn(null);
            return AuthenticateResult.Fail("Invalid helper key");
        }
        Context.Items[ItemKey] = helper;
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, helper.Id), new Claim(ClaimTypes.Name, helper.Name)], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}
