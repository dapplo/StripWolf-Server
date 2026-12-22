using System.IO.Compression;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using StripWolf.Server.Application.Backups;
using StripWolf.Server.Persistence;
using StripWolf.Server.Recovery;

namespace StripWolf.Server.Tests.Server;

/// <summary>Backups of the database and the recovery at start (docs/backup.md)</summary>
public class BackupTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Notes the restart a restore asks for instead of stopping the test server</summary>
    private sealed class NoRestart(IHostApplicationLifetime lifetime) : ServerRestart(lifetime)
    {
        public int Requests;

        public override void Request(TimeSpan delay) => Requests++;
    }

    private static async Task<ScannedServer> StartAsync(Action<ScannedServer>? configure = null)
    {
        var server = new ScannedServer
        {
            ExtraServices = services => services.AddSingleton<ServerRestart, NoRestart>(),
        };
        configure?.Invoke(server);
        await server.InitializeAsync();
        return server;
    }

    private static string BackupFolder(TestServer server) => Path.Combine(server.DataPath, "backups");

    private static string DatabaseFile(TestServer server) => Path.Combine(server.DataPath, DatabaseFiles.FileName);

    private static async Task<JsonNode> OverviewAsync(TestServer server, string key)
    {
        using var admin = server.WithApiKey(key);
        return await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/admin/backups", Ct));
    }

    private static async Task<string> CollectionAsync(TestServer server, string key, string name)
    {
        using var admin = server.WithApiKey(key);
        var series = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/series?unpaged=true", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        return (await TestServer.JsonAsync(await admin.PostAsJsonAsync("/api/stripwolf/v1/collections", new { name, ordered = false, seriesIds = new[] { series } }, Ct)))["id"]!.GetValue<string>();
    }

    /// <summary>The collections made by the tests (the test library's ComicInfo makes one of its own)</summary>
    private static async Task<List<string>> CollectionNamesAsync(TestServer server, string key)
    {
        using var admin = server.WithApiKey(key);
        var page = await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/collections?unpaged=true", Ct));
        return [.. page["content"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()).Where(name => name != "Wolf Universe").Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task A_backup_is_a_checked_zip_with_the_database_the_secret_and_what_it_holds()
    {
        await using var server = await StartAsync();
        var backup = await server.Services.GetRequiredService<BackupService>().CreateAsync(BackupReasons.Manual, cancellationToken: Ct);

        var overview = await OverviewAsync(server, server.AdminKey);
        var listed = Assert.Single(overview["backups"]!.AsArray())!;
        Assert.Equal(backup.Name, listed["name"]!.GetValue<string>());
        Assert.Equal("manual", listed["reason"]!.GetValue<string>());
        Assert.True(listed["restorable"]!.GetValue<bool>());
        Assert.Equal(2, listed["counts"]!["libraries"]!.GetValue<long>());
        Assert.True(listed["counts"]!["books"]!.GetValue<long>() > 0);
        Assert.Equal(2, listed["counts"]!["users"]!.GetValue<long>());
        Assert.Equal(BackupFolder(server), overview["folder"]!.GetValue<string>());
        Assert.True(overview["sameDiskAsData"]!.GetValue<bool>());

        using var admin = server.Admin();
        using var download = await admin.GetAsync($"/api/stripwolf/v1/admin/backups/{backup.Name}/download", Ct);
        Assert.Equal(HttpStatusCode.OK, download.StatusCode);
        Assert.Equal("application/zip", download.Content.Headers.ContentType?.MediaType);
        using var zip = new ZipArchive(await download.Content.ReadAsStreamAsync(Ct));
        Assert.Equal(["manifest.json", "secret.key", "stripwolf.db"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        Assert.Equal(File.ReadAllBytes(Path.Combine(server.DataPath, "secret.key")).Length, zip.GetEntry("secret.key")!.Length);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(BackupFolder(server), backup.Name)));
        }

        // the unpacked database is a standalone, complete file
        var folder = Path.Combine(server.Root, "unpacked");
        var (manifest, database, secret) = BackupArchive.Extract(Path.Combine(BackupFolder(server), backup.Name), folder);
        Assert.NotNull(secret);
        var inspection = DatabaseFiles.Inspect(database, full: true);
        Assert.True(inspection.Ok, inspection.Problem);
        Assert.Equal(manifest.Counts, inspection.Counts);
        Assert.False(File.Exists(database + "-wal"));
    }

    [Fact]
    public async Task Names_outside_the_backup_pattern_are_never_served_and_readers_see_nothing()
    {
        await using var server = await StartAsync();
        using var admin = server.Admin();
        foreach (var name in new[] { "..%2Fstripwolf.db", "secret.key", "stripwolf-backup-20261215-030000-evil.zip", "stripwolf-backup-20261215-030000-manual.zip" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/stripwolf/v1/admin/backups/{name}/download", Ct)).StatusCode);
        }
        using var reader = server.Reader();
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/stripwolf/v1/admin/backups", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync("/api/stripwolf/v1/admin/backups", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_restore_brings_the_backup_back_keeps_the_current_database_and_makes_apps_load_everything_again()
    {
        var server = await StartAsync();
        var key = server.AdminKey;
        await CollectionAsync(server, key, "Before");
        var backup = await server.Services.GetRequiredService<BackupService>().CreateAsync(BackupReasons.Manual, cancellationToken: Ct);
        await CollectionAsync(server, key, "After");

        using (var admin = server.Admin())
        {
            var cursor = (await TestServer.JsonAsync(await admin.GetAsync("/api/stripwolf/v1/sync?limit=5000", Ct)))["cursor"]!.GetValue<long>();
            var accepted = await admin.PostAsync($"/api/stripwolf/v1/admin/backups/{backup.Name}/restore", null, Ct);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            Assert.Equal(1, ((NoRestart)server.Services.GetRequiredService<ServerRestart>()).Requests);
            Assert.True(File.Exists(Path.Combine(server.DataPath, BackupService.RestoreRequestFileName)));

            await using var restored = await server.RestartAsync();
            Assert.Equal(["Before"], await CollectionNamesAsync(restored, key));
            Assert.False(File.Exists(Path.Combine(restored.DataPath, BackupService.RestoreRequestFileName)));

            // the cursor the app holds is older than the restore: it is told to start over, and a fresh pass continues normally
            using var again = restored.WithApiKey(key);
            var changes = await TestServer.JsonAsync(await again.GetAsync($"/api/stripwolf/v1/sync?since={cursor}&limit=5000", Ct));
            Assert.True(changes["resync"]!.GetValue<bool>());
            var fresh = (await TestServer.JsonAsync(await again.GetAsync("/api/stripwolf/v1/sync?limit=5000", Ct)))["cursor"]!.GetValue<long>();
            Assert.True(fresh > cursor + DatabaseFiles.RestoreCursorJump / 2);
            Assert.False((await TestServer.JsonAsync(await again.GetAsync($"/api/stripwolf/v1/sync?since={fresh}&limit=5000", Ct)))["resync"]!.GetValue<bool>());

            var overview = await OverviewAsync(restored, key);
            Assert.Equal(backup.Name, overview["lastRestore"]!["backupName"]!.GetValue<string>());
            // the database as it was before the restore (with "After") is a backup of its own
            var before = Assert.Single(overview["backups"]!.AsArray(), b => b!["reason"]!.GetValue<string>() == "before-restore")!;
            Assert.Equal(3, before["counts"]!["collections"]!.GetValue<long>());
        }
    }

    [Fact]
    public async Task A_missing_database_is_restored_without_asking_when_the_container_says_so()
    {
        var server = await StartAsync();
        var key = server.AdminKey;
        await CollectionAsync(server, key, "Kept");
        await server.Services.GetRequiredService<BackupService>().CreateAsync(BackupReasons.Scheduled, cancellationToken: Ct);
        server.Settings["StripWolf:Backup:RestoreFrom"] = "latest";
        await using var next = await server.RestartAsync();
        foreach (var file in DatabaseFiles.WithCompanions(DatabaseFile(next)).Where(File.Exists))
        {
            File.Delete(file);
        }

        Assert.Equal(["Kept"], await CollectionNamesAsync(next, key));
        Assert.NotNull((await OverviewAsync(next, key))["lastRestore"]);
    }

    [Fact]
    public async Task A_damaged_database_is_found_at_start_moved_aside_and_restored()
    {
        var server = await StartAsync();
        var key = server.AdminKey;
        await CollectionAsync(server, key, "Kept");
        await server.Services.GetRequiredService<BackupService>().CreateAsync(BackupReasons.Scheduled, cancellationToken: Ct);
        server.Settings["StripWolf:Backup:RestoreFrom"] = "latest";
        await using var next = await server.RestartAsync();
        Damage(DatabaseFile(next));
        Assert.False(DatabaseFiles.Inspect(DatabaseFile(next), full: false).Ok);
        // damaged in a crash: the write-ahead log is still there, so the start checks the file
        await File.WriteAllBytesAsync(DatabaseFile(next) + "-wal", new byte[32], Ct);

        Assert.Equal(["Kept"], await CollectionNamesAsync(next, key));
        // never deleted: the damaged file waits in the data folder for a manual look
        var aside = Assert.Single(Directory.GetDirectories(next.DataPath, "damaged-*"));
        Assert.True(File.Exists(Path.Combine(aside, DatabaseFiles.FileName)));
    }

    [Fact]
    public async Task A_backup_dropped_into_the_data_folder_is_restored_at_the_next_start()
    {
        var server = await StartAsync();
        var key = server.AdminKey;
        await CollectionAsync(server, key, "Dropped");
        var backup = await server.Services.GetRequiredService<BackupService>().CreateAsync(BackupReasons.Manual, cancellationToken: Ct);
        await CollectionAsync(server, key, "Later");
        await using var next = await server.RestartAsync();
        File.Copy(Path.Combine(BackupFolder(next), backup.Name), Path.Combine(next.DataPath, BackupService.DropInFileName));

        Assert.Equal(["Dropped"], await CollectionNamesAsync(next, key));
        Assert.False(File.Exists(Path.Combine(next.DataPath, BackupService.DropInFileName)));
        Assert.Single(Directory.GetFiles(next.DataPath, "restore.done-*.zip"));
    }

    [Fact]
    public async Task A_new_server_version_backs_up_the_database_before_it_opens_it()
    {
        var server = await StartAsync();
        var key = server.AdminKey;
        await using var next = await server.RestartAsync();
        using (var connection = new SqliteConnection($"Data Source={DatabaseFile(next)};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE meta SET value = '0.9.0' WHERE key = 'server_version'";
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        // the start only copies the database; the backup is checked and zipped once the server runs
        JsonNode? upgrade = null;
        for (var attempt = 0; attempt < 200 && upgrade is null; attempt++)
        {
            upgrade = (await OverviewAsync(next, key))["backups"]!.AsArray().SingleOrDefault();
            if (upgrade is null)
            {
                await Task.Delay(50, Ct);
            }
        }
        Assert.NotNull(upgrade);
        Assert.Equal("upgrade", upgrade["reason"]!.GetValue<string>());
        Assert.Equal("0.9.0", upgrade["previousVersion"]!.GetValue<string>());
        Assert.Empty(Directory.GetFiles(BackupFolder(next), BackupService.PendingUpgradePrefix + "*"));
    }

    [Fact]
    public async Task The_copy_before_an_upgrade_survives_a_stop_and_becomes_a_backup_at_the_next_start()
    {
        await using var server = await StartAsync();
        var backups = server.Services.GetRequiredService<BackupService>();
        // a copy the start made (its meta names the version that wrote it), left there by a stop before it was zipped
        var pending = Path.Combine(BackupFolder(server), BackupService.PendingUpgradePrefix + "20261216-080000.db");
        DatabaseFiles.Copy(DatabaseFile(server), pending, TimeSpan.FromSeconds(5));
        using (var connection = new SqliteConnection($"Data Source={pending};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE meta SET value = '0.8.0' WHERE key = 'server_version'";
            command.ExecuteNonQuery();
        }
        using (var cancelled = new CancellationTokenSource())
        {
            await cancelled.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => backups.FinishPendingUpgradesAsync(cancelled.Token));
        }
        Assert.True(File.Exists(pending));

        await backups.FinishPendingUpgradesAsync(Ct);

        Assert.False(File.Exists(pending));
        var upgrade = Assert.Single(backups.List(), b => b.Reason == BackupReasons.Upgrade);
        Assert.Equal("0.8.0", upgrade.Manifest!.PreviousVersion);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(BackupFolder(server), upgrade.Name)));
        }
    }

    [Fact]
    public async Task A_damaged_copy_before_an_upgrade_is_dropped_and_reported()
    {
        await using var server = await StartAsync();
        var backups = server.Services.GetRequiredService<BackupService>();
        var pending = Path.Combine(BackupFolder(server), BackupService.PendingUpgradePrefix + "20261216-080000.db");
        await File.WriteAllTextAsync(pending, "not a database, only some text of a certain length to look like a file", Ct);

        await backups.FinishPendingUpgradesAsync(Ct);

        Assert.False(File.Exists(pending));
        Assert.DoesNotContain(backups.List(), b => b.Reason == BackupReasons.Upgrade);
        Assert.NotNull(backups.LastResult?.Error);
    }

    [Fact]
    public async Task The_start_copies_the_database_before_an_upgrade_and_reports_its_steps()
    {
        using var folder = new Core.TempFolder();
        var options = new StripWolfOptions { DataPath = folder.File("data") };
        var paths = new ServerPaths(options);
        var file = Path.Combine(paths.DataPath, DatabaseFiles.FileName);
        await using (await Database.OpenAsync(new DatabaseOptions { DataPath = paths.DataPath }, Ct))
        {
        }
        using (var connection = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE meta SET value = '0.9.0' WHERE key = 'server_version'";
            command.ExecuteNonQuery();
        }
        var progress = new StartupProgress(TimeProvider.System);
        var startup = new DatabaseStartup(options, paths, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, progress);

        Assert.True(await startup.PrepareAsync((_, _, _) => Task.FromResult(false), Ct));

        Assert.Equal(StartupStep.BackingUp, progress.Step);
        var pending = Assert.Single(Directory.GetFiles(startup.BackupFolder, BackupService.PendingUpgradePrefix + "*.db"));
        Assert.Equal("0.9.0", DatabaseFiles.Inspect(pending, full: true).ServerVersion);
        Assert.Empty(Directory.GetFiles(startup.BackupFolder, "*.zip"));
        // the test closed the database cleanly: no check at start
        Assert.Null(startup.Check);
    }

    [Fact]
    public async Task An_uploaded_file_is_checked_completely_before_it_is_kept()
    {
        await using var server = await StartAsync();
        var backups = server.Services.GetRequiredService<BackupService>();
        var backup = await backups.CreateAsync(BackupReasons.Manual, cancellationToken: Ct);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(BackupFolder(server), backup.Name), Ct);
        using var admin = server.Admin();

        var garbage = await admin.PostAsync("/api/stripwolf/v1/admin/backups/upload", new ByteArrayContent("not a zip"u8.ToArray()), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, garbage.StatusCode);

        // a changed byte in the database: the SHA-256 in the manifest no longer matches
        var tampered = Tamper(bytes);
        var refused = await admin.PostAsync("/api/stripwolf/v1/admin/backups/upload", new ByteArrayContent(tampered), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        backups.Delete(backup.Name);
        var stored = await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/admin/backups/upload", new ByteArrayContent(bytes), Ct));
        Assert.Equal("uploaded", stored["reason"]!.GetValue<string>());
        Assert.True(stored["restorable"]!.GetValue<bool>());
        Assert.Empty(Directory.GetFiles(BackupFolder(server), ".upload-*"));
    }

    [Fact]
    public async Task Deleting_a_library_backs_up_first()
    {
        await using var server = await StartAsync();
        using var admin = server.Admin();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/stripwolf/v1/admin/libraries/{server.OtherLibraryId}", Ct)).StatusCode);
        var backup = Assert.Single((await OverviewAsync(server, server.AdminKey))["backups"]!.AsArray())!;
        Assert.Equal("before-delete", backup["reason"]!.GetValue<string>());
        Assert.Equal(2, backup["counts"]!["libraries"]!.GetValue<long>());
    }

    [Fact]
    public async Task The_check_of_the_database_reports_a_healthy_file()
    {
        await using var server = await StartAsync();
        using var admin = server.Admin();
        var check = await TestServer.JsonAsync(await admin.PostAsync("/api/stripwolf/v1/admin/backups/check", null, Ct));
        Assert.Null(check["problem"]);
        Assert.Null((await OverviewAsync(server, server.AdminKey))["damage"]);
    }

    [Fact]
    public void The_startup_tells_a_new_installation_from_a_lost_database()
    {
        using var folder = new Core.TempFolder();
        var options = new StripWolfOptions { DataPath = folder.File("data") };
        var paths = new ServerPaths(options);
        var startup = new DatabaseStartup(options, paths, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        Assert.Equal(DatabaseState.Ready, startup.Inspect().State);

        File.WriteAllBytes(paths.SecretFile, new byte[64]);
        Assert.Equal(DatabaseState.Missing, startup.Inspect().State);

        File.WriteAllText(Path.Combine(paths.DataPath, DatabaseFiles.FileName), "this is not a database, it is a text file of some length");
        Assert.Equal(DatabaseState.Damaged, startup.Inspect().State);
    }

    [Fact]
    public void A_file_counts_as_fragmented_when_its_pieces_average_under_a_megabyte()
    {
        Assert.False(FileLayout.IsFragmented(32L * 1024 * 1024, 10_000));
        Assert.False(FileLayout.IsFragmented(530L * 1024 * 1024, 40));
        Assert.True(FileLayout.IsFragmented(530L * 1024 * 1024, 10_628));
        using var folder = new Core.TempFolder();
        var file = folder.File("new.db");
        // ext4 and tmpfs have no copy-on-write setting: the empty file is made anyway
        FileLayout.CreateEmptyNoCow(file);
        Assert.Equal(0, new FileInfo(file).Length);
    }

    [Fact]
    public void A_clone_is_identical_or_not_made_at_all()
    {
        using var folder = new Core.TempFolder();
        var source = folder.File("source.bin");
        var bytes = new byte[256 * 1024];
        new Random(3).NextBytes(bytes);
        File.WriteAllBytes(source, bytes);
        var target = folder.File("clone.bin");
        // ext4 and tmpfs refuse a clone, btrfs and XFS make one: either way no half-made file is left
        if (FileClone.TryClone(source, target))
        {
            Assert.Equal(bytes, File.ReadAllBytes(target));
        }
        else
        {
            Assert.False(File.Exists(target));
        }
    }

    [Fact]
    public async Task The_start_checks_the_database_only_after_a_stop_that_did_not_close_it()
    {
        using var folder = new Core.TempFolder();
        var options = new StripWolfOptions { DataPath = folder.File("data") };
        var paths = new ServerPaths(options);
        var file = Path.Combine(paths.DataPath, DatabaseFiles.FileName);
        await using (await Database.OpenAsync(new DatabaseOptions { DataPath = paths.DataPath }, Ct))
        {
        }
        SqliteConnection.ClearAllPools();
        var startup = new DatabaseStartup(options, paths, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        Assert.True(DatabaseStartup.ClosedCleanly(file));
        Assert.Equal(DatabaseState.Ready, startup.Inspect().State);
        Assert.Null(startup.Check);

        // a write-ahead log left beside the file: the last server did not close it
        await File.WriteAllBytesAsync(file + "-wal", new byte[32], Ct);
        Assert.False(DatabaseStartup.ClosedCleanly(file));
        Assert.Equal(DatabaseState.Ready, startup.Inspect().State);
        Assert.NotNull(startup.Check);
        File.Delete(file + "-wal");

        Damage(file);
        await File.WriteAllBytesAsync(file + "-wal", new byte[32], Ct);
        Assert.Equal(DatabaseState.Damaged, startup.Inspect().State);
    }

    /// <summary>
    /// Overwrites a page in use in the middle of a database file with noise: the root page of the b-tree in the middle of the file.
    /// A fixed offset could hit a free page, which no check reads (the file's layout depends on what the server wrote before).
    /// </summary>
    internal static void Damage(string file)
    {
        long pageSize;
        long page;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
        {
            connection.Open();
            // a read that outlives the server's shutdown keeps the write-ahead log, whose copy of a page hides the noise in the file
            using var checkpoint = connection.CreateCommand();
            checkpoint.CommandText = "PRAGMA busy_timeout=10000; PRAGMA wal_checkpoint(TRUNCATE);";
            checkpoint.ExecuteNonQuery();
            using var size = connection.CreateCommand();
            size.CommandText = "PRAGMA page_size";
            pageSize = (long)size.ExecuteScalar()!;
            using var roots = connection.CreateCommand();
            roots.CommandText = "SELECT rootpage FROM sqlite_schema WHERE rootpage > 1 ORDER BY rootpage";
            var pages = new List<long>();
            using (var reader = roots.ExecuteReader())
            {
                while (reader.Read())
                {
                    pages.Add(reader.GetInt64(0));
                }
            }
            page = pages[pages.Count / 2];
        }
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Write);
        var noise = new byte[pageSize];
        new Random(7).NextBytes(noise);
        stream.Position = (page - 1) * pageSize;
        stream.Write(noise);
    }

    private static byte[] Tamper(byte[] zipBytes)
    {
        using var input = new MemoryStream(zipBytes);
        using var output = new MemoryStream();
        using (var source = new ZipArchive(input, ZipArchiveMode.Read))
        using (var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                using var read = entry.Open();
                using var buffer = new MemoryStream();
                read.CopyTo(buffer);
                var data = buffer.ToArray();
                if (entry.FullName == BackupArchive.DatabaseEntry)
                {
                    data[data.Length / 2] ^= 0x5A;
                }
                using var write = target.CreateEntry(entry.FullName).Open();
                write.Write(data);
            }
        }
        return output.ToArray();
    }
}
