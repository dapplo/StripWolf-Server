using System.Globalization;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The access log for admins (docs/stripwolf-api.md, "Access attempts", docs/access-log.md): <c>GET admin/access-attempts</c>
/// (per address, the last <c>days</c> days) and <c>DELETE admin/access-attempts</c> (everything, or one <c>address</c>)
/// </summary>
public static class AccessLogEndpoints
{
    /// <summary>The days a list covers when the request names none</summary>
    public const int DefaultDays = 7;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/access-attempts").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, AccessLog log, StripWolfOptions options) =>
        {
            var days = DefaultDays;
            var text = context.Request.Query["days"].ToString();
            if (text.Length > 0 && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out days) || days is < 1 or > 365))
            {
                throw ServiceException.BadRequest("days must be between 1 and 365");
            }
            var addresses = await log.SummaryAsync(days, context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new AccessAttemptsDto(log.Enabled, Math.Clamp(options.AccessLog.RetentionDays, 1, 365), days,
                [.. addresses.Select(ToDto)]));
        });

        group.MapDelete("", async (HttpContext context, AccessLog log) =>
        {
            var address = context.Request.Query["address"].ToString();
            if (address.Length > 100)
            {
                throw ServiceException.BadRequest("address is too long");
            }
            await log.ClearAsync(address.Length > 0 ? address : null, context.RequestAborted);
            return TypedResults.NoContent();
        });
    }

    private static AccessAddressDto ToDto(AccessAddressSummary summary) => new(summary.Address, summary.Network, summary.FirstSeen,
        summary.LastSeen, summary.Days, summary.Requests, summary.Visits, summary.FailedSignIns, summary.Denied, summary.NotFound,
        summary.SignedIn, summary.UserAgent, summary.Account,
        [.. summary.Paths.Select(path => new AccessPathDto(path.Method, path.Path, path.Status, path.Count))], summary.UnlistedRequests,
        summary.IntervalSeconds, summary.BlockedSeconds);
}
