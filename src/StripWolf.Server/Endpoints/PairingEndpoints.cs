using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Server.Contracts.Komga;
using System.Globalization;
using StripWolf.Server.Configuration;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary>
/// Connecting the StripWolf app, or signing in a browser on another device, with a one-time code (docs/stripwolf-api.md,
/// "Pairing" and "Browser sign-in with a code"): a signed-in user creates a pairing (<c>POST pairing</c>, shown as QR code and short
/// code); the app redeems an app code anonymously (<c>POST pairing/redeem</c>) and receives a new API key of that user, a browser
/// redeems a browser code (<c>POST pairing/sign-in</c>) and receives a session cookie of that user. The two redeem endpoints are the
/// only anonymous ones here: rate limited per address like failed logins, short codes additionally server-wide
/// (<see cref="ShortCodeGuard"/>, shared by both), and every failure answers the same.
/// </summary>
public static class PairingEndpoints
{
    /// <summary>Unused pairings per user; a new one replaces the oldest</summary>
    public const int MaxActivePerUser = 3;

    private const string InvalidCode = "The pairing code is invalid or has expired";

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stripwolf/v1/pairing");

        group.MapPost("", async (HttpContext context, IPairingRepository pairings, PairingCodes codes, StripWolfOptions options, TimeProvider clock) =>
        {
            var user = context.CurrentUser();
            var request = context.Request.ContentLength is 0 || (context.Request.ContentLength is null && !context.Request.HasJsonContentType())
                ? new PairingRequest()
                : (await Http.ReadJsonAsync<PairingRequestDto>(context)).ToDomain();
            var browser = request.Purpose switch
            {
                null or "" or PairingPurposes.App => false,
                PairingPurposes.Browser => true,
                _ => throw ServiceException.BadRequest("purpose: must be \"app\" or \"browser\""),
            };
            var baseUrl = ResolveBaseUrl(request.BaseUrl, context, options);
            var device = PairingNames.DeviceName(request.DeviceName);
            var code = PairingCodes.NewLongCode();
            var shortCode = PairingCodes.NewShortCode();
            var expires = clock.GetUtcNow().UtcDateTime.AddMinutes(Math.Clamp(options.PairingMinutes, 1, 60));
            expires = expires.AddTicks(-(expires.Ticks % TimeSpan.TicksPerSecond));
            var id = await pairings.CreateAsync(user.Id, codes.Hash(code, false, browser), codes.Hash(shortCode, true, browser), device, baseUrl, expires,
                MaxActivePerUser, context.RequestAborted) ?? throw ServiceException.NotFound();
            NoStore(context);
            return TypedResults.Created($"/api/stripwolf/v1/pairing/{id}",
                new PairingDto(id, code, PairingAddress.Display(shortCode), expires,
                    browser ? PairingAddress.SignInLink(baseUrl, code) : PairingAddress.Link(baseUrl, code), baseUrl, device,
                    browser ? PairingPurposes.Browser : PairingPurposes.App));
        });

        group.MapGet("/{id}", async (string id, HttpContext context, IPairingRepository pairings, TimeProvider clock) =>
        {
            var pairing = await pairings.GetAsync(id, context.CurrentUser().Id, context.RequestAborted) ?? throw ServiceException.NotFound();
            var state = pairing.RedeemedDate is not null ? PairingStates.Connected
                : pairing.Expires <= clock.GetUtcNow().UtcDateTime ? PairingStates.Expired
                : PairingStates.Pending;
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new PairingStatusDto(pairing.Id, state, pairing.Expires, pairing.RedeemedDevice, pairing.ApiKeyId, pairing.RedeemedDate));
        });

        group.MapDelete("/{id}", async (string id, HttpContext context, IPairingRepository pairings) =>
            await pairings.DeleteAsync(id, context.CurrentUser().Id, context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound());

        group.MapPost("/redeem", RedeemAsync).AllowAnonymous();
        group.MapPost("/sign-in", SignInAsync).AllowAnonymous();
    }

    private static async Task<IResult> RedeemAsync(HttpContext context, IPairingRepository pairings, PairingCodes codes, ApiKeyService apiKeys,
        LoginThrottle throttle, ShortCodeGuard shortCodes, StripWolfOptions options)
    {
        var address = CheckRedeemRequest(context, throttle);
        var body = (await Http.ReadJsonAsync<PairingRedeemDto>(context)).ToDomain();
        var key = ApiKeyService.NewKey();
        var redeemed = await RedeemOrFailAsync(body.Code, browser: false, address, codes, throttle, shortCodes,
            (hash, isShort) => pairings.RedeemAsync(hash, isShort, apiKeys.Hash(key), body.DeviceName, context.RequestAborted));
        NoStore(context);
        return TypedResults.Ok(new PairingResultDto(redeemed.BaseUrl, key, new PairingUserDto(redeemed.Email), options.ServerName, ServerVersion.Current));
    }

    /// <summary>
    /// Signs this browser in with a browser code: marks the pairing used and sets the session cookie, as a password sign-in does.
    /// Besides JSON it needs <c>X-Requested-With: XMLHttpRequest</c>, so no other site can sign a visitor in to an account of
    /// its choosing (login CSRF): a cross-site page cannot send that header without a CORS preflight, which is never allowed.
    /// </summary>
    private static async Task<IResult> SignInAsync(HttpContext context, IPairingRepository pairings, PairingCodes codes, IUserRepository users,
        SessionTokens sessions, LoginThrottle throttle, ShortCodeGuard shortCodes)
    {
        var address = CheckRedeemRequest(context, throttle);
        if (!context.Request.IsXmlHttpRequest())
        {
            throw new ServiceException(ServiceError.Forbidden, "X-Requested-With: XMLHttpRequest is required");
        }
        var body = (await Http.ReadJsonAsync<PairingSignInDto>(context)).ToDomain();
        var redeemed = await RedeemOrFailAsync(body.Code, browser: true, address, codes, throttle, shortCodes,
            (hash, isShort) => pairings.RedeemAsync(hash, isShort, null, body.DeviceName, context.RequestAborted));
        // the session is bound to the user's current stamp and password hash, like any other: a password change ends it
        var record = await users.GetRecordAsync(redeemed.UserId, context.RequestAborted) ?? throw ServiceException.BadRequest(InvalidCode);
        var (value, token) = sessions.Issue(record, body.RememberMe);
        SessionCookie.Append(context, value, token);
        NoStore(context);
        return TypedResults.Ok(record.User.ToDto());
    }

    /// <summary>The checks before a code is read: the address is not throttled, the body is JSON. Gives the throttle key of the address.</summary>
    private static string CheckRedeemRequest(HttpContext context, LoginThrottle throttle)
    {
        var address = LoginThrottle.AddressKey(context.Connection.RemoteIpAddress);
        if (throttle.RetryAfter(address, null) is { } wait)
        {
            throw TooManyRequests(wait);
        }
        if (!context.Request.HasJsonContentType())
        {
            throw new ServiceException(ServiceError.UnsupportedMediaType, "Content-Type must be application/json");
        }
        return address;
    }

    /// <summary>
    /// Parses the code, applies the server-wide short-code limit and redeems it by its hash (for the given purpose); every
    /// failure counts like a failed login for the address (and wrong short codes server-wide) and answers the same 400.
    /// </summary>
    private static async Task<RedeemedPairing> RedeemOrFailAsync(string? input, bool browser, string address, PairingCodes codes, LoginThrottle throttle,
        ShortCodeGuard shortCodes, Func<string, bool, Task<RedeemedPairing?>> redeem)
    {
        var parsed = PairingCodes.Parse(input);
        if (parsed is { Short: true } && shortCodes.RetryAfter() is { } shortWait)
        {
            // too many wrong short codes server-wide: only the QR code works for a while (says nothing about this code)
            throw TooManyRequests(shortWait);
        }
        var redeemed = parsed is { } code ? await redeem(codes.Hash(code.Code, code.Short, browser), code.Short) : null;
        if (redeemed is null)
        {
            // like a failed login: counts for the address (exponential delay after five)
            throttle.Failure(address, null);
            if (parsed is not { Short: false })
            {
                shortCodes.Failure();
            }
            throw ServiceException.BadRequest(InvalidCode);
        }
        return redeemed;
    }

    /// <summary>
    /// The address the app gets: the request's <paramref name="requested"/> one (validated), else StripWolf:PublicUrl, else the
    /// origin of this request (scheme after forwarded-headers handling, the Host header and the path base). Host is used for
    /// nothing but this default, which the user sees and can change before the code is made.
    /// </summary>
    public static string ResolveBaseUrl(string? requested, HttpContext context, StripWolfOptions options)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return PairingAddress.TryNormalize(requested, out var url, out var error) ? url : throw ServiceException.BadRequest("baseUrl: " + error);
        }
        if (PublicUrl(options) is { } publicUrl)
        {
            return publicUrl;
        }
        var request = context.Request;
        return PairingAddress.TryNormalize($"{request.Scheme}://{request.Host.Value}{request.PathBase.Value}", out var origin, out _)
            ? origin
            : throw ServiceException.BadRequest("The server address cannot be told from this request; send baseUrl or set StripWolf:PublicUrl");
    }

    /// <summary>StripWolf:PublicUrl normalized, null when unset or invalid (logged at startup)</summary>
    public static string? PublicUrl(StripWolfOptions options) =>
        PairingAddress.TryNormalize(options.PublicUrl, out var url, out _) ? url : null;

    private static ServiceException TooManyRequests(TimeSpan wait) => new(ServiceError.TooManyRequests, "Too many attempts, try again later")
    {
        Headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Retry-After"] = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture),
        },
    };

    /// <summary>A secret in the response: never cached, never compressed together with attacker-influenced text (BREACH)</summary>
    private static void NoStore(HttpContext context)
    {
        if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpsCompressionFeature>() is { } compression)
        {
            compression.Mode = Microsoft.AspNetCore.Http.Features.HttpsCompressionMode.DoNotCompress;
        }
        context.Response.Headers.CacheControl = "no-store";
    }
}
