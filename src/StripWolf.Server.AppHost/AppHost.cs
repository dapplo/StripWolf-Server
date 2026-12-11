// Local development only: runs the server with the Aspire dashboard (logs, traces, metrics). Not used in production; the Docker
// image and the standalone downloads run the server on its own (docs/install.md).
var builder = DistributedApplication.CreateBuilder(args);

var server = builder.AddDotnetProject("server", "../StripWolf.Server/StripWolf.Server.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health");

// "Lan=true" (launch profile "http-lan", or "dotnet run --project src/StripWolf.Server.AppHost -- --Lan true"): the server's port
// 25600 is opened on every network interface instead of localhost only, so a phone on the same network reaches it at
// http://<this computer's name or address>:25600 (the StripWolf app, pairing by QR code). The dashboard stays on localhost.
if (bool.TryParse(builder.Configuration["Lan"], out var lan) && lan)
{
    server.WithEndpoint("http", endpoint => endpoint.TargetHost = "0.0.0.0");
}

builder.Build().Run();
