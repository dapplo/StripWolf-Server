using StripWolf.Server;

// "--self-check": proves that the native parts work in this installation (the Docker build runs it in the final image) and exits
if (args is ["--self-check"])
{
    return await SelfCheck.RunAsync();
}

// Fewer glibc malloc arenas: less free but resident native heap (see NativeHeap)
StripWolf.Server.Infrastructure.NativeHeap.LimitArenas();

// A published server finds its client files next to the binary, whatever the working directory.
// Settings are read once at startup, so appsettings.json is not watched for changes (that would cost a watcher thread and inotify).
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    Args = [.. args, "--hostBuilder:reloadConfigOnChange=false"],
    ContentRootPath = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")) ? AppContext.BaseDirectory : null,
});
builder.AddServiceDefaults();
builder.AddStripWolf();

var app = builder.Build();
await app.InitializeStripWolfAsync();
app.UseStripWolf();
app.Run();
return 0;

/// <summary>Entry point marker for the integration tests.</summary>
public partial class Program;
