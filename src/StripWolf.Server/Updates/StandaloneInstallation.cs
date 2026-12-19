using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using StripWolf.Server.Application.Updates;

namespace StripWolf.Server.Updates;

/// <summary>What decides how the running server is installed (<see cref="Current"/>; tests make up their own)</summary>
/// <param name="InContainer">The .NET container images set <c>DOTNET_RUNNING_IN_CONTAINER=true</c>; so does the server's image</param>
/// <param name="NativeAot">A native build (the image and the downloads); false under <c>dotnet run</c> and the tests</param>
/// <param name="ExecutablePath">The running executable</param>
/// <param name="Platform">The download for this machine (<c>linux-x64</c>, <c>win-x64</c>, ...), null when none is published for it</param>
/// <param name="Version">The running version</param>
public sealed record InstallationFacts(bool InContainer, bool NativeAot, string? ExecutablePath, string? Platform, string Version)
{
    public static InstallationFacts Current() => new(
        string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase),
        !RuntimeFeature.IsDynamicCodeSupported,
        Environment.ProcessPath,
        PlatformOf(RuntimeInformation.ProcessArchitecture),
        ServerVersion.Current);

    /// <summary>The release download for this operating system and processor (the five of release.yml)</summary>
    public static string? PlatformOf(Architecture architecture)
    {
        var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : OperatingSystem.IsLinux() ? "linux" : null;
        var cpu = architecture switch { Architecture.X64 => "x64", Architecture.Arm64 => "arm64", _ => null };
        return os is null || cpu is null || os == "win" && cpu == "arm64" ? null : os + "-" + cpu;
    }
}

/// <summary>
/// The files of a standalone download (docs/install.md, "Updating"): whether it can update itself, and the new version unpacked and
/// checked next to it. Everything of an update lives in the folder <c>.update</c> next to the executable, on the same disk, so the
/// swap is a rename: <c>staged-&lt;version&gt;</c> (the new version until the server stops), <c>previous</c> (the files it replaced, kept
/// until the next update, to go back by hand) and <c>last-update.txt</c> (what the last swap did, shown on the Server page).
/// </summary>
public sealed class StandaloneInstallation : IServerInstallation
{
    /// <summary>The folder next to the executable that holds the update's files</summary>
    public const string WorkFolderName = ".update";

    /// <summary>In <see cref="WorkFolderName"/>: the files the last update replaced</summary>
    public const string PreviousFolderName = "previous";

    /// <summary>In <see cref="WorkFolderName"/>: what the last swap did (<see cref="SelfUpdate"/> writes it)</summary>
    public const string ResultFileName = "last-update.txt";

    /// <summary>How long the new version's <c>--self-check</c> may take</summary>
    public static readonly TimeSpan SelfCheckTimeout = TimeSpan.FromMinutes(2);

    private readonly InstallationFacts _facts;
    private readonly ILogger<StandaloneInstallation> _logger;

    public StandaloneInstallation(InstallationFacts facts, ILogger<StandaloneInstallation> logger)
    {
        _facts = facts;
        _logger = logger;
        Folder = facts.ExecutablePath is { } path ? Path.GetDirectoryName(Path.GetFullPath(path)) : null;
        if (Folder is not null && !facts.InContainer)
        {
            var work = Path.Combine(Folder, WorkFolderName);
            LastUpdate = ReadResult(Path.Combine(work, ResultFileName));
            // an install that the stop interrupted before the swap
            DeleteStaged(work);
        }
    }

    /// <summary>The folder of the executable</summary>
    public string? Folder { get; }

    public UpdateOutcome? LastUpdate { get; }

    private string ExecutableName => Path.GetFileName(_facts.ExecutablePath ?? "StripWolf.Server");

    public InstallationInfo Describe()
    {
        if (_facts.InContainer)
        {
            return new InstallationInfo(InstallationKind.Container, _facts.Platform, Folder, InstallationProblems.Container);
        }
        if (!_facts.NativeAot || Folder is null || !Directory.Exists(Path.Combine(Folder, "wwwroot")))
        {
            return new InstallationInfo(InstallationKind.Development, _facts.Platform, Folder, InstallationProblems.Development);
        }
        var problem = _facts.Platform is null ? InstallationProblems.Platform
            : !ReleaseVersion.TryParse(_facts.Version, out _) ? InstallationProblems.NotARelease
            : !IsWritable(Folder) ? InstallationProblems.ReadOnly
            : null;
        return new InstallationInfo(InstallationKind.Standalone, _facts.Platform, Folder, problem);
    }

    public string ArchiveName(ReleaseVersion version, string platform) =>
        $"stripwolf-server-{version.Text}-{platform}{(platform.StartsWith("win", StringComparison.Ordinal) ? ".zip" : ".tar.gz")}";

    public async Task<StagedUpdate> StageAsync(string archivePath, ReleaseVersion version, CancellationToken cancellationToken)
    {
        var info = Describe();
        if (!info.CanInstall || info.Platform is not { } platform || Folder is null)
        {
            throw new InvalidOperationException($"This server cannot update itself ({info.Problem})");
        }
        var work = Path.Combine(Folder, WorkFolderName);
        Directory.CreateDirectory(work);
        DeleteStaged(work);
        // the version before the last one: there is room for one previous version only
        DeleteFolder(Path.Combine(work, PreviousFolderName));
        var staged = Path.Combine(work, "staged-" + version.Text);
        var archiveName = ArchiveName(version, platform);
        await Task.Run(() => UpdateArchive.Extract(archivePath, archiveName.EndsWith(".zip", StringComparison.Ordinal), staged, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        // package.sh packs one folder named like the archive
        var rootName = archiveName.EndsWith(".zip", StringComparison.Ordinal) ? archiveName[..^4] : archiveName[..^7];
        var entries = Directory.GetFileSystemEntries(staged);
        if (entries.Length != 1 || !Directory.Exists(entries[0]) || Path.GetFileName(entries[0]) != rootName)
        {
            throw new InvalidDataException($"{archiveName} does not hold the single folder {rootName}");
        }
        var root = entries[0];
        var executable = Path.Combine(root, ExecutableName);
        if (!File.Exists(executable) || !Directory.Exists(Path.Combine(root, "wwwroot")))
        {
            throw new InvalidDataException($"{archiveName} holds no {ExecutableName} with its browser client");
        }
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(executable, File.GetUnixFileMode(executable) | UnixFileMode.UserExecute);
        }
        await SelfCheckAsync(executable, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("StripWolf Server {Version} is unpacked in {Folder} and passed its self-check", version, root);
        return new StagedUpdate(Folder, root, _facts.Version, version.Text);
    }

    // the new version proves that it starts on this machine and finds its native libraries (PDFium, SQLite, ONNX Runtime)
    private static async Task SelfCheckAsync(string executable, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable, ["--self-check"])
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The new version could not be started");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SelfCheckTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new InvalidOperationException($"The new version's self-check took longer than {SelfCheckTimeout.TotalMinutes} minutes");
        }
        if (process.ExitCode != 0)
        {
            var text = ((await errors.ConfigureAwait(false)).Trim() is { Length: > 0 } error ? error : (await output.ConfigureAwait(false)).Trim());
            throw new InvalidOperationException($"The new version failed its self-check (exit code {process.ExitCode}): {Last(text, 500)}");
        }
    }

    private static string Last(string text, int length) => text.Length <= length ? text : "…" + text[^length..];

    private static bool IsWritable(string folder)
    {
        try
        {
            var work = Path.Combine(folder, WorkFolderName);
            Directory.CreateDirectory(work);
            var probe = Path.Combine(work, "write-test-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void DeleteStaged(string work)
    {
        if (!Directory.Exists(work))
        {
            return;
        }
        foreach (var folder in Directory.GetDirectories(work, "staged-*"))
        {
            DeleteFolder(folder);
        }
    }

    private void DeleteFolder(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Windows: the previous version's executable may still be running for a moment after the swap; deleted next time
            _logger.LogInformation("{Folder} could not be deleted yet: {Problem}", folder, exception.Message);
        }
    }

    /// <summary>Reads <see cref="ResultFileName"/>: lines <c>key=value</c> (from, to, at, error)</summary>
    internal static UpdateOutcome? ReadResult(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            var values = File.ReadAllLines(path)
                .Select(line => line.Split('=', 2))
                .Where(parts => parts.Length == 2)
                .GroupBy(parts => parts[0].Trim(), StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First()[1].Trim(), StringComparer.Ordinal);
            return values.TryGetValue("from", out var from) && values.TryGetValue("to", out var to) && values.TryGetValue("at", out var at)
                   && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
                ? new UpdateOutcome(from, to, time, values.TryGetValue("error", out var error) && error.Length > 0 ? error : null)
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
