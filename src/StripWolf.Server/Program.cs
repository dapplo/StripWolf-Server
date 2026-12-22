using StripWolf.Server;

// "--self-check": proves that the native parts work in this installation (the Docker build runs it in the final image) and exits
if (args is ["--self-check"])
{
    return await SelfCheck.RunAsync();
}

// "helper": this computer helps another StripWolf Server (docs/helpers.md) instead of being one
if (args is ["helper", ..])
{
    StripWolf.Server.Application.Infrastructure.NativeHeap.LimitArenas();
    return await StripWolf.Server.HelperMode.HelperHost.RunAsync(args[1..]);
}

// Fewer glibc malloc arenas: less free but resident native heap (see NativeHeap)
StripWolf.Server.Application.Infrastructure.NativeHeap.LimitArenas();

// A restore (docs/backup.md) restarts the server inside the process: the loop builds and starts it again on the restored database.
// A self-update (docs/install.md, "Updating") leaves the loop: the new version is swapped in once the server has stopped.
StripWolf.Server.Recovery.RecoveryHost.Args = args;
var restart = false;
StripWolf.Server.Application.Updates.StagedUpdate? update = null;
var relaunch = true;
do
{
    // A published server finds its client files next to the binary, whatever the working directory.
    // Settings are read once at startup, so appsettings.json is not watched for changes (that would cost a watcher thread and inotify).
    var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
    {
        Args = [.. args, "--hostBuilder:reloadConfigOnChange=false"],
        ContentRootPath = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")) ? AppContext.BaseDirectory : null,
    });
    // HTTPS with a certificate of your own (Kestrel:Endpoints:Https:Url and :Certificate:Path, docs/install.md): the slim builder
    // leaves Kestrel's HTTPS configuration out
    builder.WebHost.UseKestrelHttpsConfiguration();
    builder.AddServiceDefaults();

    // "Help another server" was chosen on the first page (docs/helpers.md): a helper until that is taken back
    if (StripWolf.Server.HelperMode.HelperPageHost.Choice(builder) is { IsHelper: true } choice)
    {
        restart = await StripWolf.Server.HelperMode.HelperPageHost.RunAsync(builder, choice);
        continue;
    }

    // Without an address of its own (--urls, ASPNETCORE_URLS, ASPNETCORE_HTTP_PORTS, Kestrel:Endpoints) the server listens like the
    // Docker image and Komga: port 25600 on every network interface, so other devices (the StripWolf app) can reach it.
    // Every endpoint but the public ones (docs/architecture.md) needs a signed-in user. Kestrel's own default would be localhost:5000.
    if (StripWolf.Server.Configuration.ListenAddress.IsUnset(builder.Configuration))
    {
        builder.WebHost.UseUrls(StripWolf.Server.Configuration.ListenAddress.Default);
    }
    builder.AddStripWolf();

    await using var app = builder.Build();
    // a page that says the server is starting while the database is checked, backed up or migrated (docs/backup.md, "Starting page")
    await using var startingPage = app.Services.GetRequiredService<StripWolf.Server.Application.Configuration.StripWolfOptions>().StartingPage
        ? await StripWolf.Server.Recovery.StartingHost.StartAsync(app.Services.GetRequiredService<StripWolf.Server.Recovery.StartupProgress>(), app.Logger)
        : null;
    // false: stopped while the recovery page waited for an admin (docs/backup.md)
    if (!await app.InitializeStripWolfAsync(startingPage))
    {
        return 0;
    }
    app.UseStripWolf();
    // resolved before RunAsync: it disposes the services when the server stops
    var serverRestart = app.Services.GetRequiredService<StripWolf.Server.Application.Infrastructure.ServerRestart>();
    var updateSettings = app.Services.GetRequiredService<StripWolf.Server.Application.Configuration.StripWolfOptions>().Update;
    // the real server takes the addresses over
    if (startingPage is not null)
    {
        await startingPage.StopAsync();
    }
    await app.RunAsync();
    update = serverRestart.Update;
    relaunch = updateSettings.Relaunch;
    restart = serverRestart.Requested && update is null;
}
while (restart);
return update is null ? 0 : StripWolf.Server.Updates.SelfUpdate.ApplyAndRestart(update, args, relaunch);

/// <summary>Entry point marker for the integration tests.</summary>
public partial class Program;
