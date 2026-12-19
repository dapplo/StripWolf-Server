using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Application.Updates;
using StripWolf.Server.Tests.Core;
using StripWolf.Server.Updates;

namespace StripWolf.Server.Tests.Server;

/// <summary>The update check and the self-update of the standalone downloads (docs/install.md, "Updating")</summary>
public class UpdateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("0.2.0-ci.9", "0.2.0-ci.10")]
    [InlineData("0.2.0-ci.137", "0.2.0")]
    [InlineData("0.2.0", "0.3.0-ci.1")]
    [InlineData("1.0.0-beta.1", "1.0.0-beta.2")]
    [InlineData("1.0.0-beta.9", "1.0.0-rc.1")]
    [InlineData("1.0.0-1", "1.0.0-beta")]
    [InlineData("1.9.0", "1.10.0")]
    [InlineData("v1.0.0", "1.0.1")]
    public void Versions_sort_by_semantic_versioning(string older, string newer)
    {
        Assert.True(ReleaseVersion.TryParse(older, out var a));
        Assert.True(ReleaseVersion.TryParse(newer, out var b));
        Assert.True(a < b);
        Assert.True(b > a);
        Assert.False(a.Equals(b));
    }

    [Theory]
    [InlineData("dev")]
    [InlineData("claude/project-thread-x")]
    [InlineData("1.2")]
    [InlineData("1.2.x")]
    [InlineData("1.2.0-")]
    [InlineData("1.2.0-a..b")]
    public void Branch_builds_are_no_release_versions(string text) => Assert.False(ReleaseVersion.TryParse(text, out _));

    [Fact]
    public void A_stable_server_is_offered_stable_releases_only_unless_asked_for_pre_releases()
    {
        var feed = new FakeFeed(Release("v0.2.0", false), Release("v0.3.0-ci.200", true), Release("v0.1.0", false), Release("not-a-version", false));
        var updates = NewService(feed, "0.1.0");
        updates.Evaluate(feed.Releases);
        var status = updates.Status();
        Assert.False(status.PreReleases);
        Assert.Equal("0.2.0", status.Latest!.Version.Text);
        Assert.Equal(["0.2.0"], status.Newer.Select(r => r.Version.Text));

        var options = new StripWolfOptions { Update = { PreReleases = true } };
        updates = NewService(feed, "0.1.0", options);
        updates.Evaluate(feed.Releases);
        Assert.Equal(["0.3.0-ci.200", "0.2.0"], updates.Status().Newer.Select(r => r.Version.Text));
    }

    [Fact]
    public void A_pre_release_server_stays_on_its_channel_and_sees_the_release_it_leads_to()
    {
        var feed = new FakeFeed(Release("v0.2.0-ci.380", true), Release("v0.2.0-ci.379", true), Release("v0.2.0-ci.378", true), Release("v0.2.0", false));
        var updates = NewService(feed, "0.2.0-ci.379");
        updates.Evaluate(feed.Releases);
        var status = updates.Status();
        Assert.True(status.PreReleases);
        Assert.Equal(["0.2.0", "0.2.0-ci.380"], status.Newer.Select(r => r.Version.Text));
        Assert.Equal("0.2.0", status.Latest!.Version.Text);
    }

    [Fact]
    public void A_branch_build_sees_the_newest_release_but_no_update()
    {
        var feed = new FakeFeed(Release("v0.2.0", false));
        var updates = NewService(feed, "my-branch");
        updates.Evaluate(feed.Releases);
        Assert.Equal("0.2.0", updates.Status().Latest!.Version.Text);
        Assert.Empty(updates.Status().Newer);
    }

    [Fact]
    public async Task A_failed_check_is_reported_and_the_last_good_result_kept()
    {
        var feed = new FakeFeed(Release("v0.3.0", false));
        var updates = NewService(feed, "0.2.0");
        Assert.Single((await updates.CheckAsync(Ct)).Newer);
        feed.Fail = true;
        var status = await updates.CheckAsync(Ct);
        Assert.Equal("GitHub is down", status.LastCheckError);
        Assert.Single(status.Newer);
    }

    [Fact]
    public async Task An_install_downloads_checks_the_sha256_stages_and_asks_for_the_restart()
    {
        var archive = Encoding.UTF8.GetBytes("the new server");
        var feed = new FakeFeed(Release("v0.3.0", false, ("stripwolf-server-0.3.0-linux-x64.tar.gz", archive)));
        var installation = new FakeInstallation();
        var restart = new RecordingRestart();
        var updates = NewService(feed, "0.2.0", installation: installation, restart: restart);
        await updates.CheckAsync(Ct);

        Assert.Equal(UpdateInstallPhase.Downloading, updates.StartInstall("0.3.0").Install.Phase);
        await WaitAsync(() => updates.Status().Install.Phase is UpdateInstallPhase.Restarting or UpdateInstallPhase.Failed);

        Assert.Equal(UpdateInstallPhase.Restarting, updates.Status().Install.Phase);
        Assert.Equal(archive, installation.Staged);
        Assert.Equal("0.3.0", restart.Staged!.ToVersion);
        // only versions of the last check, and one install at a time
        Assert.Equal(ServiceError.Conflict, Assert.Throws<ServiceException>(() => updates.StartInstall("0.3.0")).Error);
    }

    [Fact]
    public async Task A_damaged_download_is_refused_and_nothing_is_changed()
    {
        var feed = new FakeFeed(Release("v0.3.0", false, ("stripwolf-server-0.3.0-linux-x64.tar.gz", "the new server"u8.ToArray())));
        feed.Corrupt = true;
        var installation = new FakeInstallation();
        var restart = new RecordingRestart();
        var updates = NewService(feed, "0.2.0", installation: installation, restart: restart);
        await updates.CheckAsync(Ct);
        updates.StartInstall("0.3.0");
        await WaitAsync(() => updates.Status().Install.Phase is UpdateInstallPhase.Restarting or UpdateInstallPhase.Failed);

        var install = updates.Status().Install;
        Assert.Equal(UpdateInstallPhase.Failed, install.Phase);
        Assert.Contains("damaged", install.Error, StringComparison.Ordinal);
        Assert.Null(installation.Staged);
        Assert.Null(restart.Staged);
    }

    [Fact]
    public async Task Unknown_versions_and_servers_that_cannot_update_themselves_are_refused()
    {
        var feed = new FakeFeed(Release("v0.3.0", false, ("stripwolf-server-0.3.0-linux-x64.tar.gz", "x"u8.ToArray())));
        var updates = NewService(feed, "0.2.0");
        await updates.CheckAsync(Ct);
        Assert.Equal(ServiceError.NotFound, Assert.Throws<ServiceException>(() => updates.StartInstall("9.9.9")).Error);

        var container = NewService(feed, "0.2.0", installation: new FakeInstallation { Problem = InstallationProblems.Container });
        await container.CheckAsync(Ct);
        var refused = Assert.Throws<ServiceException>(() => container.StartInstall("0.3.0"));
        Assert.Equal(ServiceError.Conflict, refused.Error);
        Assert.Equal(InstallationProblems.Container, refused.Message);
    }

    [Fact]
    public async Task The_admin_api_reports_the_check_and_refuses_an_install_the_server_cannot_do()
    {
        var feed = new FakeFeed(Release("v99.0.0", false), Release("v0.0.1", false));
        using var server = new TestServer
        {
            ExtraServices = services => services.Replace(ServiceDescriptor.Singleton<IReleaseFeed>(feed)),
        };
        using var admin = server.WithApiKey(await UploadServer.ClaimAndKeyAsync(server));

        using (var status = await admin.GetAsync("/api/stripwolf/v1/admin/server/update", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            var json = await TestServer.JsonAsync(status);
            // the tests run from source
            Assert.Equal("DEVELOPMENT", json["installation"]!.GetValue<string>());
            Assert.False(json["canInstall"]!.GetValue<bool>());
            Assert.False(json["checkEnabled"]!.GetValue<bool>());
            Assert.Null(json["lastCheck"]);
        }

        using (var checkedNow = await admin.PostAsync("/api/stripwolf/v1/admin/server/update/check", null, Ct))
        {
            var json = await TestServer.JsonAsync(checkedNow);
            Assert.NotNull(json["lastCheck"]);
            Assert.Null(json["lastCheckError"]);
            Assert.Equal("99.0.0", json["latest"]!["version"]!.GetValue<string>());
            Assert.Equal("notes of v99.0.0", json["latest"]!["notes"]!.GetValue<string>());
            Assert.Equal("IDLE", json["install"]!["phase"]!.GetValue<string>());
        }

        using (var install = await admin.PostAsJsonAsync("/api/stripwolf/v1/admin/server/update/install", new { version = "99.0.0" }, Ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, install.StatusCode);
        }

        // admins only
        using (var refused = await server.Anonymous().GetAsync("/api/stripwolf/v1/admin/server/update", Ct))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        }
    }

    [Fact]
    public void The_installation_knows_when_it_cannot_update_itself()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.File("wwwroot"));
        var executable = folder.File("StripWolf.Server");
        File.WriteAllText(executable, "");

        Assert.Equal(InstallationProblems.Container, Describe(new InstallationFacts(true, true, executable, "linux-x64", "0.2.0")).Problem);
        Assert.Equal(InstallationProblems.Development, Describe(new InstallationFacts(false, false, executable, "linux-x64", "0.2.0")).Problem);
        Assert.Equal(InstallationProblems.NotARelease, Describe(new InstallationFacts(false, true, executable, "linux-x64", "my-branch")).Problem);
        Assert.Equal(InstallationProblems.Platform, Describe(new InstallationFacts(false, true, executable, null, "0.2.0")).Problem);
        var standalone = Describe(new InstallationFacts(false, true, executable, "linux-x64", "0.2.0-ci.5"));
        Assert.True(standalone.CanInstall);
        Assert.Equal(InstallationKind.Standalone, standalone.Kind);
        Assert.Equal(folder.Path, standalone.Folder);

        static InstallationInfo Describe(InstallationFacts facts) => new StandaloneInstallation(facts, NullLogger<StandaloneInstallation>.Instance).Describe();
    }

    [Fact]
    public async Task A_release_archive_is_unpacked_and_must_pass_its_self_check()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The stand-in executable is a shell script");
        }
        using var folder = new TempFolder();
        var install = folder.File("install");
        Directory.CreateDirectory(Path.Combine(install, "wwwroot"));
        var installation = new StandaloneInstallation(new InstallationFacts(false, true, Path.Combine(install, "StripWolf.Server"), "linux-x64", "0.2.0"),
            NullLogger<StandaloneInstallation>.Instance);
        Assert.True(ReleaseVersion.TryParse("0.3.0", out var version));

        var good = folder.File("good.tar.gz");
        WriteTarGz(good, "stripwolf-server-0.3.0-linux-x64", [("StripWolf.Server", "#!/bin/sh\n[ \"$1\" = --self-check ] && echo fine\n", true),
            ("wwwroot/index.html", "<html></html>", false)]);
        var staged = await installation.StageAsync(good, version, Ct);
        Assert.Equal("0.2.0", staged.FromVersion);
        Assert.Equal("0.3.0", staged.ToVersion);
        Assert.True(File.Exists(Path.Combine(staged.Folder, "wwwroot", "index.html")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(Path.Combine(staged.Folder, "StripWolf.Server")).HasFlag(UnixFileMode.UserExecute));
        }

        var failing = folder.File("failing.tar.gz");
        WriteTarGz(failing, "stripwolf-server-0.3.0-linux-x64", [("StripWolf.Server", "#!/bin/sh\necho 'PDFium is missing' >&2\nexit 1\n", true),
            ("wwwroot/index.html", "", false)]);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => installation.StageAsync(failing, version, Ct));
        Assert.Contains("PDFium is missing", error.Message, StringComparison.Ordinal);

        var wrongFolder = folder.File("wrong.tar.gz");
        WriteTarGz(wrongFolder, "something-else", [("StripWolf.Server", "", true), ("wwwroot/index.html", "", false)]);
        await Assert.ThrowsAsync<InvalidDataException>(() => installation.StageAsync(wrongFolder, version, Ct));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("root/../../outside.txt")]
    [InlineData("/etc/outside.txt")]
    public void Archive_entries_outside_the_folder_are_refused(string name)
    {
        using var folder = new TempFolder();
        var archive = folder.File("evil.tar.gz");
        using (var file = File.Create(archive))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream("x"u8.ToArray()) });
        }
        Assert.Throws<InvalidDataException>(() => UpdateArchive.Extract(archive, false, folder.File("out"), Ct));
        Assert.False(File.Exists(folder.File("outside.txt")));
    }

    [Fact]
    public void Links_in_an_archive_are_refused()
    {
        using var folder = new TempFolder();
        var archive = folder.File("link.tar.gz");
        using (var file = File.Create(archive))
        using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "root/passwd") { LinkName = "/etc/passwd" });
        }
        Assert.Throws<InvalidDataException>(() => UpdateArchive.Extract(archive, false, folder.File("out"), Ct));
    }

    [Fact]
    public void Zip_archives_are_unpacked_and_checked_the_same_way()
    {
        using var folder = new TempFolder();
        var archive = folder.File("server.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using (var writer = new StreamWriter(zip.CreateEntry("root/StripWolf.Server.exe").Open()))
            {
                writer.Write("exe");
            }
            zip.CreateEntry("root/wwwroot/");
        }
        UpdateArchive.Extract(archive, true, folder.File("out"), Ct);
        Assert.Equal("exe", File.ReadAllText(folder.File("out/root/StripWolf.Server.exe")));
        Assert.True(Directory.Exists(folder.File("out/root/wwwroot")));

        var evil = folder.File("evil.zip");
        using (var zip = ZipFile.Open(evil, ZipArchiveMode.Create))
        {
            zip.CreateEntry("../outside.txt");
        }
        Assert.Throws<InvalidDataException>(() => UpdateArchive.Extract(evil, true, folder.File("evil-out"), Ct));
    }

    [Fact]
    public void The_swap_replaces_the_program_keeps_settings_and_data_and_notes_the_outcome()
    {
        using var folder = new TempFolder();
        var install = folder.File("install");
        Write(install, "StripWolf.Server", "old program");
        Write(install, "wwwroot/_framework/old.wasm", "old client");
        Write(install, "appsettings.json", "my settings");
        Write(install, "data/stripwolf.db", "my comics");
        var staged = Path.Combine(install, ".update", "staged-0.3.0", "stripwolf-server-0.3.0-linux-x64");
        Write(staged, "StripWolf.Server", "new program");
        Write(staged, "wwwroot/_framework/new.wasm", "new client");
        Write(staged, "appsettings.json", "default settings");
        Write(staged, "README.md", "new readme");

        var at = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var outcome = SelfUpdate.Apply(new StagedUpdate(install, staged, "0.2.0", "0.3.0"), at);

        Assert.Null(outcome.Error);
        Assert.Equal("new program", File.ReadAllText(Path.Combine(install, "StripWolf.Server")));
        Assert.Equal(["new.wasm"], Directory.GetFiles(Path.Combine(install, "wwwroot", "_framework")).Select(Path.GetFileName));
        Assert.Equal("my settings", File.ReadAllText(Path.Combine(install, "appsettings.json")));
        Assert.Equal("my comics", File.ReadAllText(Path.Combine(install, "data", "stripwolf.db")));
        Assert.Equal("new readme", File.ReadAllText(Path.Combine(install, "README.md")));
        // the old version, to go back by hand
        var previous = Path.Combine(install, ".update", "previous");
        Assert.Equal("old program", File.ReadAllText(Path.Combine(previous, "StripWolf.Server")));
        Assert.True(File.Exists(Path.Combine(previous, "wwwroot", "_framework", "old.wasm")));
        Assert.False(Directory.Exists(Path.Combine(install, ".update", "staged-0.3.0")));

        var noted = new StandaloneInstallation(new InstallationFacts(false, true, Path.Combine(install, "StripWolf.Server"), "linux-x64", "0.3.0"),
            NullLogger<StandaloneInstallation>.Instance).LastUpdate;
        Assert.Equal(new UpdateOutcome("0.2.0", "0.3.0", at, null), noted);
    }

    [Fact]
    public void A_failed_swap_puts_the_old_version_back()
    {
        using var folder = new TempFolder();
        var install = folder.File("install");
        Write(install, "StripWolf.Server", "old program");
        Write(install, "wwwroot/index.html", "old client");
        var staged = Path.Combine(install, ".update", "staged-0.3.0", "root");
        Write(staged, "StripWolf.Server", "new program");
        Write(staged, "wwwroot/index.html", "new client");

        // the program is swapped, then moving the client aside fails
        var outcome = SelfUpdate.Apply(new StagedUpdate(install, staged, "0.2.0", "0.3.0"), DateTimeOffset.UtcNow, (from, _) =>
        {
            if (from.EndsWith("wwwroot", StringComparison.Ordinal) && from.StartsWith(install + Path.DirectorySeparatorChar + "wwwroot", StringComparison.Ordinal))
            {
                throw new IOException("the disk is full");
            }
        });

        Assert.Equal("the disk is full", outcome.Error);
        Assert.Equal("old program", File.ReadAllText(Path.Combine(install, "StripWolf.Server")));
        Assert.Equal("old client", File.ReadAllText(Path.Combine(install, "wwwroot", "index.html")));
        Assert.Equal("new program", File.ReadAllText(Path.Combine(staged, "StripWolf.Server")));
        var noted = StandaloneInstallation.ReadResult(Path.Combine(install, ".update", StandaloneInstallation.ResultFileName));
        Assert.Equal("the disk is full", noted!.Error);
    }

    private static void Write(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static void WriteTarGz(string path, string root, (string Name, string Content, bool Executable)[] files)
    {
        using var file = File.Create(path);
        using var gzip = new GZipStream(file, CompressionLevel.Fastest);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
        tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, root + "/") { Mode = (UnixFileMode)0b111_101_101 });
        foreach (var (name, content, executable) in files)
        {
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, root + "/" + name)
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)),
                Mode = executable ? (UnixFileMode)0b111_101_101 : (UnixFileMode)0b110_100_100,
            });
        }
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25, Ct);
        }
    }

    private static UpdateService NewService(FakeFeed feed, string version, StripWolfOptions? options = null, IServerInstallation? installation = null,
        ServerRestart? restart = null)
    {
        options ??= new StripWolfOptions();
        var data = Path.Combine(Path.GetTempPath(), "swupdate-" + Guid.NewGuid().ToString("N"));
        options.DataPath = data;
        return new UpdateService(feed, installation ?? new FakeInstallation(), restart ?? new RecordingRestart(), options, new ServerPaths(options),
            TimeProvider.System, NullLogger<UpdateService>.Instance) { CurrentVersion = version };
    }

    /// <summary>What the fake downloads serve, by address (unique per test)</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Downloads = new();

    private static Release Release(string tag, bool preRelease, params (string Name, byte[] Content)[] files)
    {
        var host = "https://" + Guid.NewGuid().ToString("N") + ".example.test/";
        foreach (var (name, content) in files)
        {
            Downloads[host + name] = content;
        }
        return new Release(tag, "", preRelease, DateTimeOffset.UnixEpoch, "notes of " + tag, "https://github.com/dapplo/StripWolf-Server/releases/tag/" + tag,
        [
            .. files.Select(file => new ReleaseAsset(file.Name, file.Content.Length, host + file.Name, null)),
            .. files.Select(file => new ReleaseAsset(file.Name + ".sha256", 100, host + file.Name + ".sha256", null)),
        ]);
    }

    private sealed class FakeFeed(params Release[] releases) : IReleaseFeed
    {
        public IReadOnlyList<Release> Releases { get; } = releases;

        public bool Fail { get; set; }

        public bool Corrupt { get; set; }

        public Task<IReadOnlyList<Release>> ListAsync(CancellationToken cancellationToken) =>
            Fail ? throw new HttpRequestException("GitHub is down") : Task.FromResult(Releases);

        public async Task DownloadAsync(string url, Stream target, long maxBytes, Action<long>? progress, CancellationToken cancellationToken)
        {
            if (url.EndsWith(".sha256", StringComparison.Ordinal) && Downloads.TryGetValue(url[..^7], out var listed))
            {
                var line = Convert.ToHexStringLower(SHA256.HashData(listed)) + "  " + Path.GetFileName(url[..^7]) + "\n";
                await target.WriteAsync(Encoding.UTF8.GetBytes(line), cancellationToken);
                return;
            }
            if (!Downloads.TryGetValue(url, out var content))
            {
                throw new HttpRequestException("404 " + url);
            }
            await target.WriteAsync(Corrupt ? [.. content, 0] : content, cancellationToken);
            progress?.Invoke(content.Length);
        }
    }

    private sealed class FakeInstallation : IServerInstallation
    {
        public string? Problem { get; init; }

        public byte[]? Staged { get; private set; }

        public UpdateOutcome? LastUpdate => null;

        public InstallationInfo Describe() => new(InstallationKind.Standalone, "linux-x64", "/opt/stripwolf", Problem);

        public string ArchiveName(ReleaseVersion version, string platform) => $"stripwolf-server-{version}-{platform}.tar.gz";

        public Task<StagedUpdate> StageAsync(string archivePath, ReleaseVersion version, CancellationToken cancellationToken)
        {
            Staged = File.ReadAllBytes(archivePath);
            return Task.FromResult(new StagedUpdate("/opt/stripwolf", "/opt/stripwolf/.update/staged", "0.2.0", version.Text));
        }
    }

    private sealed class RecordingRestart() : ServerRestart(new NoLifetime())
    {
        public StagedUpdate? Staged { get; private set; }

        public override void RequestUpdate(StagedUpdate update, TimeSpan delay) => Staged = update;
    }

    private sealed class NoLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication()
        {
        }
    }
}
