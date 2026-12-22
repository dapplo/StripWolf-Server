using System.Runtime.InteropServices;
using StripWolf.Helpers;
using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Configuration;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.HelperMode;

/// <summary>
/// The program as a helper with a page (docs/helpers.md), after "Help another server" on the first page: the browser client on the
/// computer's own address shows and controls the <see cref="HelperPageService"/>. There is no database and nobody signs in, so it answers
/// only this computer: whoever could reach it could send the helper to a server of theirs.
/// </summary>
internal static class HelperPageHost
{
    /// <summary>The client's page for it</summary>
    public const string Page = "/helper";

    private const string Path = "/api/stripwolf/v1/helper-mode";

    /// <summary>Time for the answer to reach the browser</summary>
    private static readonly TimeSpan RestartDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>What this installation is, from the settings a server would use</summary>
    public static HelperChoice Choice(WebApplicationBuilder builder) => new(Options(builder));

    /// <summary>Runs until the program ends (false) or is to be a server again (true)</summary>
    public static async Task<bool> RunAsync(WebApplicationBuilder builder, HelperChoice choice)
    {
        if (ListenAddress.IsUnset(builder.Configuration))
        {
            // only this computer may use the page, so nothing else needs to reach it (and Windows' firewall has nothing to ask)
            builder.WebHost.UseUrls("http://localhost:25600");
        }
        await using var app = Build(builder, choice);
        var restart = app.Services.GetRequiredService<ServerRestart>();
        var stopped = new TaskCompletionSource();
        app.Lifetime.ApplicationStopped.Register(stopped.SetResult);
        // Windows closes the window: the books go back to the server first (the host itself does not listen to this signal)
        using var hangup = !OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal =>
        {
            signal.Cancel = true;
            app.Lifetime.StopApplication();
            stopped.Task.Wait(TimeSpan.FromSeconds(4));
        });
        await app.RunAsync();
        return restart.Requested;
    }

    /// <param name="replace">Services of the tests instead of these</param>
    internal static WebApplication Build(WebApplicationBuilder builder, HelperChoice choice, Action<IServiceCollection>? replace = null)
    {
        var options = Options(builder);
        options.DataPath = choice.Folder;
        if (builder.Environment.IsDevelopment())
        {
            builder.WebHost.UseStaticWebAssets();
        }
        var services = builder.Services;
        services.AddHelper(options);
        services.AddSingleton(choice);
        services.AddSingleton<ServerRestart>();
        services.AddSingleton<HelperRunner>();
        services.AddSingleton<HelperPageService>();
        services.AddHostedService(provider => provider.GetRequiredService<HelperPageService>());
        services.ConfigureHttpJsonOptions(json => Composition.ConfigureJson(json.SerializerOptions));
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 1024 * 1024;
        });
        replace?.Invoke(services);

        var app = builder.Build();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.Use(OnlyThisComputerAsync);
        app.UseMiddleware<ClientCacheMiddleware>();
        app.UseMiddleware<ApiErrorMiddleware>();
        app.UseRouting();
        MapApi(app);
        app.MapStaticAssets();
        app.MapGet(Page, (HttpContext context, IWebHostEnvironment environment) =>
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            return context.Response.SendFileAsync(environment.WebRootFileProvider.GetFileInfo("index.html"), context.RequestAborted);
        });
        // everything else is of a server: its pages lead to this one
        app.MapFallback(context =>
        {
            if (ApiErrors.IsApiPath(context))
            {
                return ApiErrors.WriteAsync(context, StatusCodes.Status404NotFound, "This is a helper of another server");
            }
            context.Response.Redirect(Page);
            return Task.CompletedTask;
        });
        return app;
    }

    private static StripWolfOptions Options(WebApplicationBuilder builder)
    {
        var options = builder.Configuration.GetSection(StripWolfOptions.Section).Get<StripWolfOptions>() ?? new StripWolfOptions();
        options.DataPath = System.IO.Path.GetFullPath(options.DataPath, builder.Environment.ContentRootPath);
        return options;
    }

    private static Task OnlyThisComputerAsync(HttpContext context, RequestDelegate next)
    {
        if (!LocalRequests.IsLocal(context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "text/plain; charset=utf-8";
            return context.Response.WriteAsync("This StripWolf Server helps another one. Its page opens only on the computer it runs on: http://localhost" +
                (context.Connection.LocalPort is > 0 and not 80 and var port ? $":{port}" : ""));
        }
        // a page of another site can send a form here, but not with this header
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method) && !context.Request.IsXmlHttpRequest())
        {
            return ApiErrors.WriteAsync(context, StatusCodes.Status403Forbidden, "Missing X-Requested-With header");
        }
        return next(context);
    }

    private static void MapApi(IEndpointRouteBuilder app)
    {
        var api = app.MapGroup(Path);

        api.MapGet("", (HttpContext context, HelperPageService runner) => State(context, runner));

        api.MapPost("/pair", async (HelperModePairDto body, HttpContext context, HelperPageService runner) =>
        {
            await runner.PairAsync(body.Server, body.Code, body.Name, context.RequestAborted);
            return State(context, runner);
        });

        api.MapGet("/folders", async (HttpContext context, HelperPageService runner) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(await runner.FoldersAsync(context.RequestAborted));
        });

        api.MapPut("/folders", async (HelperFolderDto[] body, HttpContext context, HelperPageService runner) =>
            TypedResults.Ok(await runner.SetFoldersAsync(body, context.RequestAborted)));

        api.MapPut("/speed", async (HelperModeSpeedDto body, HttpContext context, HelperPageService runner) =>
        {
            await runner.SetSpeedAsync(body.Speed, context.RequestAborted);
            return State(context, runner);
        });

        api.MapPost("/pause", async (HttpContext context, HelperPageService runner) =>
        {
            await runner.PauseAsync(context.RequestAborted);
            return State(context, runner);
        });

        api.MapPost("/resume", async (HttpContext context, HelperPageService runner) =>
        {
            await runner.ResumeAsync(context.RequestAborted);
            return State(context, runner);
        });

        // stops helping: this is a server again, with the first page
        api.MapDelete("", async (HelperPageService runner, ServerRestart restart) =>
        {
            // done to the end even when the browser went away
            await runner.LeaveAsync(CancellationToken.None);
            restart.Request(RestartDelay);
            return Results.NoContent();
        });
    }

    private static Microsoft.AspNetCore.Http.HttpResults.Ok<HelperModeDto> State(HttpContext context, HelperPageService runner)
    {
        context.Response.Headers.CacheControl = "no-store";
        return TypedResults.Ok(new HelperModeDto(true, false, runner.Status));
    }
}
