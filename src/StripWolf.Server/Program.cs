var builder = WebApplication.CreateSlimBuilder(args);

builder.AddServiceDefaults();

var app = builder.Build();

app.MapDefaultEndpoints();
app.MapStaticAssets();
app.MapFallbackToFile("index.html");

app.Run();

/// <summary>Entry point marker for the integration tests.</summary>
public partial class Program;
