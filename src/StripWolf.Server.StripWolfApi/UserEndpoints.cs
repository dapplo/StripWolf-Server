using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.StripWolfApi;

/// <summary>Claim, sign-in/out, the current user, API keys, user administration and actuator info (see docs/api-auth.md)</summary>
public static class UserEndpoints
{
    /// <summary>The server version (assembly informational version, e.g. <c>1.2.0</c> or <c>dev</c>)</summary>


    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/stripwolf/v1/claim", async (IUserRepository users, CancellationToken ct) =>
            TypedResults.Ok(new ClaimStatusDto(await users.CountAsync(ct) > 0))).AllowAnonymous();

        app.MapPost("/api/stripwolf/v1/claim", async (HttpContext context, UserAdministration administration) =>
        {
            var email = context.Request.Headers["X-Komga-Email"].ToString();
            var password = context.Request.Headers["X-Komga-Password"].ToString();
            return TypedResults.Ok((await administration.ClaimAsync(email, password, context.RequestAborted)).ToDto());
        }).AllowAnonymous();

        // A lost admin password (docs/api-auth.md): anonymous by nature, open only while StripWolf:ResetAdminPassword made a code
        app.MapGet("/api/stripwolf/v1/password-reset", (HttpContext context, AdminPasswordReset reset) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new PasswordResetStatusDto(reset.Available));
        }).AllowAnonymous();

        app.MapPost("/api/stripwolf/v1/password-reset", async (HttpContext context, AdminPasswordReset reset, LoginThrottle throttle, EventHub events) =>
        {
            if (!reset.Available)
            {
                throw ServiceException.NotFound();
            }
            var address = LoginThrottle.AddressKey(context.Connection.RemoteIpAddress);
            if (throttle.RetryAfter(address, null) is { } wait)
            {
                context.MarkFailedSignIn(null);
                throw new ServiceException(ServiceError.TooManyRequests, "Too many attempts, try again later")
                {
                    Headers = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["Retry-After"] = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    },
                };
            }
            var body = await Http.ReadJsonAsync<PasswordResetRequestDto>(context);
            try
            {
                var admin = await reset.ResetAsync(body.Code, body.Email, body.Password, context.RequestAborted);
                // the admin's sessions and event streams end; signing in takes the new password
                events.ExpireUser(admin.Id);
                context.Response.Headers.CacheControl = "no-store";
                return TypedResults.Ok(new PasswordResetResultDto(admin.Email));
            }
            catch (ServiceException exception) when (exception.Status == StatusCodes.Status403Forbidden)
            {
                // a wrong code counts like a failed sign-in for the address (and is in the access log)
                throttle.Failure(address, null);
                context.MarkFailedSignIn(body.Email);
                throw;
            }
        }).AllowAnonymous();

        app.MapGet("/api/stripwolf/v1/actuator/info", () => TypedResults.Ok(new ActuatorInfoDto(new BuildInfoDto(ServerVersion.Current))))
            .RequireAuthorization(Policies.Admin);

        app.MapGet("/api/stripwolf/v1/users/me", (HttpContext context, SessionTokens sessions) =>
        {
            var user = context.CurrentUser();
            // Sign-in: a Basic-authenticated request may ask for the session cookie (remember-me=true: persistent cookie)
            var rememberMe = Http.Flag(context, "remember-me") ?? false;
            if (user.Kind == AuthKind.Basic && (rememberMe || context.Request.IsXmlHttpRequest()))
            {
                var (value, token) = sessions.Issue(user.Record, rememberMe);
                SessionCookie.Append(context, value, token);
            }
            return TypedResults.Ok(user.User.ToDto());
        });

        app.MapPost("/api/stripwolf/v1/logout", Logout);
        app.MapPost("/api/stripwolf/v1/users/logout", Logout);

        app.MapPost("/api/stripwolf/v1/users/me/logout-everywhere", async (HttpContext context, IUserRepository users, EventHub events) =>
        {
            await users.RotateSecurityStampAsync(context.CurrentUser().Id, context.RequestAborted);
            events.ExpireUser(context.CurrentUser().Id);
            SessionCookie.Delete(context);
            return TypedResults.NoContent();
        });

        app.MapMethods("/api/stripwolf/v1/users/me/password", [HttpMethods.Patch], async (HttpContext context, UserAdministration administration, IUserRepository users, SessionTokens sessions, EventHub events) =>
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

        app.MapGet("/api/stripwolf/v1/users/me/api-keys", async (HttpContext context, IUserRepository users) =>
            TypedResults.Ok((await users.ListApiKeysAsync(context.CurrentUser().Id, context.RequestAborted)).ToDto(key => key.ToDto())));

        app.MapPost("/api/stripwolf/v1/users/me/api-keys", async (HttpContext context, IUserRepository users, ApiKeyService apiKeys) =>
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

        app.MapDelete("/api/stripwolf/v1/users/me/api-keys/{keyId}", async (string keyId, HttpContext context, IUserRepository users, EventHub events) =>
        {
            if (!await users.DeleteApiKeyAsync(context.CurrentUser().Id, keyId, context.RequestAborted))
            {
                throw ServiceException.NotFound();
            }
            // a stream opened with the deleted key must not go on
            events.ExpireUser(context.CurrentUser().Id);
            return Results.NoContent();
        });

        var admin = app.MapGroup(Api.AdminPrefix + "/users").RequireAuthorization(Policies.Admin);
        admin.MapGet("", async (IUserRepository users, CancellationToken ct) => TypedResults.Ok((await users.ListAsync(ct)).ToDto(user => user.ToDto())));

        admin.MapPost("", async (HttpContext context, UserAdministration administration) =>
        {
            var creation = (await Http.ReadJsonAsync<UserCreationDto>(context)).ToDomain();
            // StripWolf: without a password the user chooses one with a setup link (POST admin/users/{id}/setup-link)
            var user = await administration.CreateAsync(creation, context.RequestAborted, passwordOptional: true);
            return TypedResults.Created($"/api/stripwolf/v1/admin/users/{user.Id}", user.ToDto());
        }).RequirePasswordOrSession();

        admin.MapMethods("/{id}", [HttpMethods.Patch], async (string id, HttpContext context, IUserRepository users, ISyncRepository sync, EventHub events) =>
        {
            NotSelf(context, id);
            var update = (await Http.ReadJsonAsync<UserUpdateDto>(context)).ToDomain();
            if (await users.UpdateAsync(id, update, context.RequestAborted) is null)
            {
                throw ServiceException.NotFound();
            }
            if (update.SharedLibraries.IsSet || update.AgeRestriction.IsSet || update.LabelsAllow.IsSet || update.LabelsExclude.IsSet)
            {
                // the user's StripWolf clients must drop what they may no longer see
                await sync.MarkAccessChangedAsync(id, context.RequestAborted);
            }
            // roles or access changed: the user's event streams reconnect with the new ones
            events.ExpireUser(id);
            return Results.NoContent();
        }).RequirePasswordOrSession();

        admin.MapDelete("/{id}", async (string id, HttpContext context, UserAdministration administration, EventHub events) =>
        {
            NotSelf(context, id);
            if (!await administration.DeleteAsync(id, context.RequestAborted))
            {
                throw ServiceException.NotFound();
            }
            events.ExpireUser(id);
            return Results.NoContent();
        }).RequirePasswordOrSession();

        // Admins change any password; users change their own with users/me/password
        admin.MapMethods("/{id}/password", [HttpMethods.Patch], async (string id, HttpContext context, UserAdministration administration, EventHub events) =>
        {
            var body = await Http.ReadJsonAsync<PasswordUpdateDto>(context);
            if (!await administration.ChangePasswordAsync(id, body.Password, context.RequestAborted))
            {
                throw ServiceException.NotFound();
            }
            events.ExpireUser(id);
            return Results.NoContent();
        }).RequirePasswordOrSession().RequireCurrentPassword();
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

    private static void NotSelf(HttpContext context, string id)
    {
        if (context.CurrentUser().Id == id)
        {
            throw ServiceException.Forbidden();
        }
    }
}
