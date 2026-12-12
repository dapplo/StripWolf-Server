using System.Reflection;

namespace StripWolf.Server.Application;

/// <summary>The server's version (the Docker build's release or branch name, <c>dev</c> otherwise; set for every project in Directory.Build.props)</summary>
public static class ServerVersion
{
    public static string Current { get; } =
        typeof(ServerVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
}
