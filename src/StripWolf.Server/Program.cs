using StripWolf.Server;

// A published server finds its client files next to the binary, whatever the working directory
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot")) ? AppContext.BaseDirectory : null,
});
builder.AddServiceDefaults();
builder.AddStripWolf();

var app = builder.Build();
await app.InitializeStripWolfAsync();
app.UseStripWolf();
app.Run();

/// <summary>Entry point marker for the integration tests.</summary>
public partial class Program;
