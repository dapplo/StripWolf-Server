var builder = DistributedApplication.CreateBuilder(args);

builder.AddDotnetProject("server", "../StripWolf.Server/StripWolf.Server.csproj")
    .WithExternalHttpEndpoints()
    .WithHttpHealthCheck("/health");

builder.Build().Run();
