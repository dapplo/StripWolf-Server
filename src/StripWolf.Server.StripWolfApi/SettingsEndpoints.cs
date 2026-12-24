using System.Globalization;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Server-wide settings in the browser for admins (docs/stripwolf-api.md, "Server settings"): <c>GET settings</c> lists them with
/// their values and origin, <c>PUT settings</c> saves values (they win over the container's) and resets others. Secrets (the Google
/// Books API key) are never sent back, only whether one is set.
/// </summary>
public static class SettingsEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/settings").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, ServerSettings settings, TimeProvider clock) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(await settings.ListAsync(context.RequestAborted), clock));
        });

        group.MapPut("", async (HttpContext context, ServerSettings settings, TaskQueue queue, TimeProvider clock) =>
        {
            var body = await Http.ReadJsonAsync<ServerSettingsUpdateDto>(context);
            var states = await settings.UpdateAsync(body.Values ?? [], body.Reset ?? [], context.RequestAborted);
            if ((body.Values?.Keys ?? Enumerable.Empty<string>()).Concat(body.Reset ?? []).Any(key => key.StartsWith("IsbnLookup:", StringComparison.OrdinalIgnoreCase)))
            {
                // a new account or key opens a catalogue: what waited for it begins now, not with the next hourly check
                queue.Enqueue(new FindUnfinishedWorkTask());
            }
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(ToDto(states, clock));
        });
    }

    private static ServerSettingsDto ToDto(IReadOnlyList<ServerSettingState> states, TimeProvider clock)
    {
        // the clock the time slots follow (the container's TZ), so the page can show it beside them
        var now = clock.GetLocalNow();
        var offset = (now.Offset < TimeSpan.Zero ? "-" : "+") + now.Offset.Duration().ToString("hh':'mm", CultureInfo.InvariantCulture);
        return new(states.Select(ToDto).ToList(), states.Any(state => state.RestartNeeded), now.ToString("HH':'mm", CultureInfo.InvariantCulture), offset);
    }

    private static ServerSettingDto ToDto(ServerSettingState state) => new(
        state.Definition.Key,
        state.Definition.Group,
        Camel(state.Definition.Kind.ToString()),
        Camel(state.Definition.Apply.ToString()),
        state.Definition.Min,
        state.Definition.Max,
        state.Value,
        Camel(state.Source.ToString()),
        state.ContainerValue,
        state.ContainerSet,
        state.RunningValue,
        state.ValueSet,
        state.RestartNeeded,
        state.Definition.Choices.Count > 0 ? state.Definition.Choices : null,
        state.Definition.Off,
        state.Definition.Proposal,
        state.Definition.Needs,
        state.Definition.NotAbove);

    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
