namespace StripWolf.Server.Application.Updates;

/// <summary>How the running server was installed, which decides how it is updated</summary>
public enum InstallationKind
{
    /// <summary>A standalone download (docs/install.md, "Without Docker"): it can replace its own files</summary>
    Standalone,

    /// <summary>The Docker image: the image is replaced from outside (Container Manager, <c>docker compose pull</c>, Watchtower)</summary>
    Container,

    /// <summary>Started from source (<c>dotnet run</c>, the tests, Aspire)</summary>
    Development,
}

/// <summary>Why the server cannot install an update itself (the browser translates the code)</summary>
public static class InstallationProblems
{
    /// <summary>Runs in a container: update the image instead</summary>
    public const string Container = "CONTAINER";

    /// <summary>Started from source</summary>
    public const string Development = "DEVELOPMENT";

    /// <summary>This build is no release (a branch build): its version cannot be compared</summary>
    public const string NotARelease = "NOT_A_RELEASE";

    /// <summary>No download is published for this operating system and processor</summary>
    public const string Platform = "PLATFORM";

    /// <summary>The server may not write into the folder it was installed in (for example systemd's <c>ProtectSystem=strict</c>)</summary>
    public const string ReadOnly = "READ_ONLY";
}

/// <summary>The running installation</summary>
/// <param name="Kind">How it was installed</param>
/// <param name="Platform">The download it came from: <c>linux-x64</c>, <c>win-x64</c>, ...; null when there is none for this machine</param>
/// <param name="Folder">The folder of the executable</param>
/// <param name="Problem">Why it cannot update itself (<see cref="InstallationProblems"/>), null when it can</param>
public sealed record InstallationInfo(InstallationKind Kind, string? Platform, string? Folder, string? Problem)
{
    public bool CanInstall => Problem is null;
}

/// <summary>A new version unpacked and checked next to the running one, waiting to be swapped in when the server stops</summary>
/// <param name="InstallFolder">The folder of the running server</param>
/// <param name="Folder">The unpacked new version</param>
/// <param name="FromVersion">The running version</param>
/// <param name="ToVersion">The new version</param>
public sealed record StagedUpdate(string InstallFolder, string Folder, string FromVersion, string ToVersion);

/// <summary>The last update the server installed itself</summary>
/// <param name="FromVersion">The version before</param>
/// <param name="ToVersion">The version installed</param>
/// <param name="At">When the files were swapped</param>
/// <param name="Error">Why the swap failed (the old version was put back and runs), null when it worked</param>
public sealed record UpdateOutcome(string FromVersion, string ToVersion, DateTimeOffset At, string? Error);

/// <summary>Port: the files of the running installation (the host: <c>Updates/StandaloneInstallation.cs</c>)</summary>
public interface IServerInstallation
{
    /// <summary>How the server is installed and whether it can update itself (checked anew each time: the folder may become writable)</summary>
    InstallationInfo Describe();

    /// <summary>The file name of the download of <paramref name="version"/> for this installation's platform</summary>
    string ArchiveName(ReleaseVersion version, string platform);

    /// <summary>
    /// Unpacks the downloaded archive next to the running server, checks that it is a whole server for this platform and that it
    /// starts (<c>--self-check</c>); throws when it is not
    /// </summary>
    Task<StagedUpdate> StageAsync(string archivePath, ReleaseVersion version, CancellationToken cancellationToken);

    /// <summary>The last update this installation swapped in (successful or not), null when there was none</summary>
    UpdateOutcome? LastUpdate { get; }
}
