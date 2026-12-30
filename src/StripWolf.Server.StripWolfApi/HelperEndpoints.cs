using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http.Features;
using StripWolf.Helpers;
using StripWolf.Server.Application.Helpers;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The helpers (docs/helpers.md, docs/stripwolf-api.md, "Helpers"): for admins the list (<c>GET admin/helpers</c>), a code for a new
/// one (<c>POST admin/helpers/code</c>) and removing one (<c>DELETE admin/helpers/{id}</c>); for the helpers themselves, which are
/// copies of this program or the StripWolf desktop app, <c>helper/...</c>: pairing with the code (anonymous, limited like the app's pairing), the folders of the
/// libraries, the work, and the pages of the books they have. The helpers' JSON is <see cref="HelperJsonContext"/>
/// of the shared package StripWolf.Helpers.
/// </summary>
public static class HelperEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup(Api.AdminPrefix + "/helpers").RequireAuthorization(Policies.Admin);

        admin.MapGet("", async (HttpContext context, HelperDesk desk) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((await desk.ListAsync(context.RequestAborted)).Select(status => new HelperDto(status.Helper.Id, status.Helper.Name,
                status.Helper.Created, status.Helper.LastSeen, status.State, status.Program, status.Holding, status.Helper.Books, status.Helper.Codes,
                status.BooksPerMinute) { LibraryIds = status.LibraryIds, Outdated = Outdated(status.Fit), WaitingFor = status.WaitsForConversions ? BackgroundTaskInfo.Conversions : null }).ToArray());
        });

        // like an API key, only someone who signed in may give another computer access, not a key
        admin.MapPost("/code", (HttpContext context, HelperPairing pairing) =>
        {
            var (code, expires) = pairing.NewCode();
            PairingEndpoints.NoStore(context);
            return TypedResults.Ok(new HelperCodeDto(PairingAddress.Display(code), expires));
        }).RequirePasswordOrSession();

        admin.MapDelete("/{id}", async (string id, HttpContext context, HelperDesk desk) =>
            await desk.RemoveAsync(id, context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound());

        app.MapPost(HelperProtocol.Path + "/pair", PairAsync).AllowAnonymous();

        var helper = app.MapGroup(HelperProtocol.Path).RequireAuthorization(Policies.Helper);

        // it stops for good
        helper.MapDelete("", async (HttpContext context, HelperDesk desk) =>
        {
            await desk.RemoveAsync(HelperAuthenticationHandler.Current(context).Id, context.RequestAborted);
            return Results.NoContent();
        });

        helper.MapGet("/folders", async (HttpContext context, HelperDesk desk) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Json(await desk.FoldersAsync(context.RequestAborted), HelperJsonContext.Default.HelperFolders);
        });

        helper.MapPost("/work", async (HttpContext context, HelperDesk desk) =>
        {
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = HelperProtocol.MaxRequestBytes;
            }
            var request = await ReadAsync(context, HelperJsonContext.Default.HelperWorkRequest);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Json(await desk.WorkAsync(HelperAuthenticationHandler.Current(context), request, context.RequestAborted),
                HelperJsonContext.Default.HelperWorkAnswer);
        });

        helper.MapGet("/books/{id}/pages/{number:int}", async (string id, int number, HttpContext context, HelperDesk desk) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // the bytes as they are in the book, for a program that decodes them itself: no image type a browser would show
            return Results.Stream(await desk.OpenPageAsync(HelperAuthenticationHandler.Current(context).Id, id, number, context.RequestAborted), "application/octet-stream");
        });
    }

    private static string? Outdated(HelperFit fit) => fit switch
    {
        HelperFit.HelperOlder => "HELPER",
        HelperFit.ServerOlder => "SERVER",
        _ => null,
    };

    private static async Task<IResult> PairAsync(HttpContext context, HelperPairing pairing, LoginThrottle throttle, ShortCodeGuard shortCodes, StripWolfOptions options)
    {
        var address = PairingEndpoints.CheckRedeemRequest(context, throttle);
        var request = await ReadAsync(context, HelperJsonContext.Default.HelperPairRequest);
        if (shortCodes.RetryAfter() is { } wait)
        {
            throw PairingEndpoints.TooManyRequests(wait);
        }
        if (PairingCodes.Parse(request.Code) is not { Short: true } code || await pairing.RedeemAsync(code.Code, request.Name, context.RequestAborted) is not { } helper)
        {
            // like a failed login, and like a wrong code of the app's pairing
            throttle.Failure(address, null);
            shortCodes.Failure();
            context.MarkFailedSignIn(null);
            throw ServiceException.BadRequest("The code is invalid or has expired");
        }
        PairingEndpoints.NoStore(context);
        return TypedResults.Json(new HelperPairAnswer(helper.Id, helper.Key, options.ServerName, ServerVersion.Current), HelperJsonContext.Default.HelperPairAnswer);
    }

    private static async Task<T> ReadAsync<T>(HttpContext context, JsonTypeInfo<T> type)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync(context.Request.Body, type, context.RequestAborted) ?? throw ServiceException.BadRequest("A JSON body is required");
        }
        catch (JsonException)
        {
            throw ServiceException.BadRequest("Invalid JSON body");
        }
    }
}
