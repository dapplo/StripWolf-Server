using System.Reflection;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Data.Repositories;
using StripWolf.Server.Infrastructure;
using StripWolf.Server.Security;

namespace StripWolf.Server.Endpoints;

/// <summary>Claim, sign-in/out, the current user, API keys, user administration and actuator info (see docs/api-auth.md)</summary>
public static class UserEndpoints
{
    /// <summary>The server version (assembly informational version, e.g. <c>1.2.0</c> or <c>dev</c>)</summary>
    public static string Version { get; } = typeof(UserEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/claim", async (UserRepository users, CancellationToken ct) =>
            TypedResults.Ok(new ClaimStatusDto(await users.CountAsync(ct) > 0))).AllowAnonymous();

        app.MapPost("/api/v1/claim", async (HttpContext context, UserAdministration administration) =>
        {
            var email = context.Request.Headers["X-Komga-Email"].ToString();
            var password = context.Request.Headers["X-Komga-Password"].ToString();
            return TypedResults.Ok(await administration.ClaimAsync(email, password, context.RequestAborted));
        }).AllowAnonymous();

        app.MapGet("/api/v1/actuator/info", () => TypedResults.Ok(new ActuatorInfoDto(new BuildInfoDto(Version))))
            .RequireAuthorization(Composition.Policies.Admin);

        app.MapGet("/api/v2/users/me", (HttpContext context, SessionTokens sessions) =>
        {
            var user = context.CurrentUser();
            // Sign-in: a Basic-authenticated request may ask for the session cookie (remember-me=true: persistent cookie)
            var rememberMe = Http.Flag(context, "remember-me") ?? false;
            if (user.Kind == AuthKind.Basic && (rememberMe || context.Request.IsXmlHttpRequest()))
            {
                var (value, token) = sessions.Issue(user.Record, rememberMe);
                SessionCookie.Append(context, value, token);
            }
            return TypedResults.Ok(user.User);
        });

        app.MapPost("/api/logout", Logout);
        app.MapPost("/api/v1/users/logout", Logout);

        app.MapPost("/api/stripwolf/v1/users/me/logout-everywhere", async (HttpContext context, UserRepository users) =>
        {
            await users.RotateSecurityStampAsync(context.CurrentUser().Id, context.RequestAborted);
            SessionCookie.Delete(context);
            return TypedResults.NoContent();
        });

        app.MapMethods("/api/v2/users/me/password", [HttpMethods.Patch], async (HttpContext context, UserAdministration administration, UserRepository users, SessionTokens sessions) =>
        {
            var user = context.CurrentUser();
            var body = await Http.ReadJsonAsync<PasswordUpdateDto>(context);
            await administration.ChangePasswordAsync(user.Id, body.Password, context.RequestAborted);
            // Every other browser session ends; keep this one signed in
            if (user.Kind == AuthKind.Cookie && user.Session is { } session && await users.GetRecordAsync(user.Id, context.RequestAborted) is { } record)
            {
                var (value, token) = sessions.Issue(record, session.Persistent);
                SessionCookie.Append(context, value, token);
            }
            return TypedResults.NoContent();
        });

        app.MapGet("/api/v2/users/me/api-keys", async (HttpContext context, UserRepository users) =>
            TypedResults.Ok(await users.ListApiKeysAsync(context.CurrentUser().Id, context.RequestAborted)));

        app.MapPost("/api/v2/users/me/api-keys", async (HttpContext context, UserRepository users, ApiKeyService apiKeys) =>
        {
            var request = await Http.ReadJsonAsync<ApiKeyRequestDto>(context);
            var comment = request.Comment?.Trim() ?? "";
            if (comment.Length is 0 or > 255)
            {
                throw ApiException.BadRequest("The comment must have 1 to 255 characters");
            }
            var key = ApiKeyService.NewKey();
            var created = await users.CreateApiKeyAsync(context.CurrentUser().Id, apiKeys.Hash(key), comment, context.RequestAborted);
            // The secret must not share a compressed response with attacker-influenced text (BREACH)
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpsCompressionFeature>() is { } compression)
            {
                compression.Mode = Microsoft.AspNetCore.Http.Features.HttpsCompressionMode.DoNotCompress;
            }
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(created with { Key = key });
        });

        app.MapDelete("/api/v2/users/me/api-keys/{keyId}", async (string keyId, HttpContext context, UserRepository users) =>
            await users.DeleteApiKeyAsync(context.CurrentUser().Id, keyId, context.RequestAborted)
                ? Results.NoContent()
                : throw ApiException.NotFound());

        var admin = app.MapGroup("/api/v2/users").RequireAuthorization(Composition.Policies.Admin);
        admin.MapGet("", async (UserRepository users, CancellationToken ct) => TypedResults.Ok(await users.ListAsync(ct)));

        admin.MapPost("", async (HttpContext context, UserAdministration administration) =>
        {
            var creation = await Http.ReadJsonAsync<UserCreationDto>(context);
            var user = await administration.CreateAsync(creation, context.RequestAborted);
            return TypedResults.Created($"/api/v2/users/{user.Id}", user);
        });

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, UserRepository users, SyncRepository sync) =>
        {
            NotSelf(context, id);
            var update = await Http.ReadJsonAsync<UserUpdateDto>(context);
            if (await users.UpdateAsync(id, update, context.RequestAborted) is null)
            {
                throw ApiException.NotFound();
            }
            if (update.SharedLibraries.IsSet || update.AgeRestriction.IsSet || update.LabelsAllow.IsSet || update.LabelsExclude.IsSet)
            {
                // the user's StripWolf clients must drop what they may no longer see
                await sync.MarkAccessChangedAsync(id, context.RequestAborted);
            }
            return Results.NoContent();
        });

        admin.MapDelete("/{id}", async (string id, HttpContext context, UserAdministration administration) =>
        {
            NotSelf(context, id);
            return await administration.DeleteAsync(id, context.RequestAborted) ? Results.NoContent() : throw ApiException.NotFound();
        });

        // Admins change any password, users their own (Komga: hasRole('ADMIN') or own id)
        app.MapMethods("/api/v2/users/{id}/password", [HttpMethods.Patch], async (string id, HttpContext context, UserAdministration administration) =>
        {
            var user = context.CurrentUser();
            if (!user.IsAdmin && user.Id != id)
            {
                throw ApiException.Forbidden();
            }
            var body = await Http.ReadJsonAsync<PasswordUpdateDto>(context);
            return await administration.ChangePasswordAsync(id, body.Password, context.RequestAborted) ? Results.NoContent() : throw ApiException.NotFound();
        });
    }

    private static IResult Logout(HttpContext context, SessionTokens sessions)
    {
        if (context.CurrentUser().Session is { } session)
        {
            sessions.Revoke(session);
        }
        SessionCookie.Delete(context);
        return TypedResults.NoContent();
    }

    private static void NotSelf(HttpContext context, string id)
    {
        if (context.CurrentUser().Id == id)
        {
            throw ApiException.Forbidden();
        }
    }
}
