namespace StripWolf.Server.KomgaApi.Endpoints;

/// <summary>Claim, sign-in/out, the current user with their password and API keys (see docs/api-auth.md)</summary>
public static class UserEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/claim", async (IUserRepository users, CancellationToken ct) =>
            TypedResults.Ok(new ClaimStatusDto(await users.CountAsync(ct) > 0))).AllowAnonymous();

        app.MapPost("/api/v1/claim", async (HttpContext context, UserAdministration administration) =>
        {
            var email = context.Request.Headers["X-Komga-Email"].ToString();
            var password = context.Request.Headers["X-Komga-Password"].ToString();
            return TypedResults.Ok((await administration.ClaimAsync(email, password, context.RequestAborted)).ToDto());
        }).AllowAnonymous();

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
            return TypedResults.Ok(user.User.ToKomga());
        });

        app.MapPost("/api/logout", Logout);
        app.MapPost("/api/v1/users/logout", Logout);

        app.MapMethods("/api/v2/users/me/password", [HttpMethods.Patch], async (HttpContext context, UserAdministration administration, IUserRepository users, SessionTokens sessions, EventHub events) =>
        {
            var user = context.CurrentUser();
            var body = await Http.ReadJsonAsync<PasswordUpdateDto>(context);
            await administration.ChangePasswordAsync(user.Id, body.Password, context.RequestAborted);
            events.ExpireUser(user.Id);
            // Every other browser session ends; keep this one signed in
            if (user.Kind == AuthKind.Cookie && user.Session is { } session && await users.GetRecordAsync(user.Id, context.RequestAborted) is { } record)
            {
                var (value, token) = sessions.Issue(record, session.Persistent);
                SessionCookie.Append(context, value, token);
            }
            return TypedResults.NoContent();
        }).RequirePasswordOrSession().RequireCurrentPassword();

        app.MapGet("/api/v2/users/me/api-keys", async (HttpContext context, IUserRepository users) =>
            TypedResults.Ok((await users.ListApiKeysAsync(context.CurrentUser().Id, context.RequestAborted)).ToDto(key => key.ToDto())));

        app.MapPost("/api/v2/users/me/api-keys", async (HttpContext context, IUserRepository users, ApiKeyService apiKeys) =>
        {
            var request = (await Http.ReadJsonAsync<ApiKeyRequestDto>(context)).ToDomain();
            var comment = request.Comment?.Trim() ?? "";
            if (comment.Length is 0 or > 255)
            {
                throw ServiceException.BadRequest("The comment must have 1 to 255 characters");
            }
            var key = ApiKeyService.NewKey();
            var created = await users.CreateApiKeyAsync(context.CurrentUser().Id, apiKeys.Hash(key), comment, context.RequestAborted);
            // The secret must not share a compressed response with attacker-influenced text (BREACH)
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpsCompressionFeature>() is { } compression)
            {
                compression.Mode = Microsoft.AspNetCore.Http.Features.HttpsCompressionMode.DoNotCompress;
            }
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok((created with { Key = key }).ToDto());
        }).RequirePasswordOrSession();

        app.MapDelete("/api/v2/users/me/api-keys/{keyId}", async (string keyId, HttpContext context, IUserRepository users, EventHub events) =>
        {
            if (!await users.DeleteApiKeyAsync(context.CurrentUser().Id, keyId, context.RequestAborted))
            {
                throw ServiceException.NotFound();
            }
            // a stream opened with the deleted key must not go on
            events.ExpireUser(context.CurrentUser().Id);
            return Results.NoContent();
        });
    }

    private static IResult Logout(HttpContext context, SessionTokens sessions, EventHub events)
    {
        if (context.CurrentUser().Session is { } session)
        {
            sessions.Revoke(session);
            // the streams of the other sessions reconnect; one of this session is refused
            events.ExpireUser(context.CurrentUser().Id);
        }
        SessionCookie.Delete(context);
        return TypedResults.NoContent();
    }
}
