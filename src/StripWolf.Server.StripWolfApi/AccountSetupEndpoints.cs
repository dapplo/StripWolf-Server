namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Setup links (docs/api-auth.md, "Setup links"): an admin makes a one-time link for a user (<c>POST admin/users/{id}/setup-link</c>),
/// typically one added without a password; whoever opens it checks it (<c>POST account-setup/check</c>) and chooses the password
/// (<c>POST account-setup</c>), which signs that browser in. The two anonymous endpoints are rate limited per address like failed
/// sign-ins, and every wrong, used or expired code answers the same.
/// </summary>
public static class AccountSetupEndpoints
{
    public const string InvalidLink = "The setup link is invalid, used or has expired";

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/stripwolf/v1/account-setup/check", async (HttpContext context, AccountSetup setup, LoginThrottle throttle, StripWolfOptions options) =>
        {
            var address = PairingEndpoints.CheckRedeemRequest(context, throttle);
            var body = await Http.ReadJsonAsync<AccountSetupCheckDto>(context);
            var user = await setup.FindAsync(body.Code, context.RequestAborted) ?? throw Invalid(context, throttle, address);
            PairingEndpoints.NoStore(context);
            return TypedResults.Ok(new AccountSetupInfoDto(user.Email, user.Expires, options.ServerName, options.MinPasswordLength));
        }).AllowAnonymous();

        // Sets the password and signs this browser in. Besides JSON it needs X-Requested-With: XMLHttpRequest, so no other site can
        // sign a visitor in to an account of its choosing (login CSRF), as with pairing/sign-in.
        app.MapPost("/api/stripwolf/v1/account-setup", async (HttpContext context, AccountSetup setup, IUserRepository users, SessionTokens sessions,
            LoginThrottle throttle, EventHub events) =>
        {
            var address = PairingEndpoints.CheckRedeemRequest(context, throttle);
            if (!context.Request.IsXmlHttpRequest())
            {
                throw new ServiceException(ServiceError.Forbidden, "X-Requested-With: XMLHttpRequest is required");
            }
            var body = await Http.ReadJsonAsync<AccountSetupRequestDto>(context);
            var user = await setup.CompleteAsync(body.Code, body.Password, context.RequestAborted) ?? throw Invalid(context, throttle, address);
            throttle.Success(address, user.Email);
            // the user's other sessions and event streams ended with the new security stamp; this browser gets a fresh session
            events.ExpireUser(user.UserId);
            var record = await users.GetRecordAsync(user.UserId, context.RequestAborted) ?? throw ServiceException.BadRequest(InvalidLink);
            var (value, token) = sessions.Issue(record, body.RememberMe);
            SessionCookie.Append(context, value, token);
            PairingEndpoints.NoStore(context);
            return TypedResults.Ok(record.User.ToDto());
        }).AllowAnonymous();

        var admin = app.MapGroup(Api.AdminPrefix + "/users").RequireAuthorization(Policies.Admin);

        admin.MapGet("/setup-links", async (IAccountSetupRepository setups, CancellationToken ct) =>
            TypedResults.Ok((await setups.ListAsync(ct)).Select(state => new SetupLinkStatusDto(state.UserId, state.PasswordSet, state.LinkExpires)).ToList()));

        // A link for a user who already has a password hands that account to whoever opens it, like setting the password: a browser
        // session proves the admin's own password then (X-Current-Password), as PATCH admin/users/{id}/password does
        admin.MapPost("/{id}/setup-link", async (string id, HttpContext context, AccountSetup setup, IUserRepository users, StripWolfOptions options) =>
        {
            var record = await users.GetRecordAsync(id, context.RequestAborted) ?? throw ServiceException.NotFound();
            if (record.PasswordHash != UserAdministration.NoPassword)
            {
                AccountChanges.CheckCurrentPassword(context);
            }
            var request = context.Request.ContentLength is 0 || (context.Request.ContentLength is null && !context.Request.HasJsonContentType())
                ? new SetupLinkRequestDto()
                : await Http.ReadJsonAsync<SetupLinkRequestDto>(context);
            var baseUrl = PairingEndpoints.ResolveBaseUrl(request.BaseUrl, context, options);
            var link = await setup.CreateAsync(id, context.CurrentUser().Id, baseUrl, context.RequestAborted) ?? throw ServiceException.NotFound();
            PairingEndpoints.NoStore(context);
            return TypedResults.Ok(new SetupLinkDto(link.UserId, link.Url, link.Expires));
        }).RequirePasswordOrSession();

        admin.MapDelete("/{id}/setup-link", async (string id, HttpContext context, AccountSetup setup) =>
            await setup.RevokeAsync(id, context.RequestAborted) ? Results.NoContent() : throw ServiceException.NotFound())
            .RequirePasswordOrSession();
    }

    /// <summary>A wrong, used or expired code: counts like a failed sign-in for the address and answers 400</summary>
    private static ServiceException Invalid(HttpContext context, LoginThrottle throttle, string address)
    {
        throttle.Failure(address, null);
        context.MarkFailedSignIn(null);
        return ServiceException.BadRequest(InvalidLink);
    }
}
