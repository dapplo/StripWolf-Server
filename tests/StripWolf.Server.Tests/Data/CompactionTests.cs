using Microsoft.Data.Sqlite;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Tests.Data;

/// <summary>The database file shrinks again after big deletions (IDatabaseMaintenance.CompactAsync)</summary>
public sealed class CompactionTests
{
    private const long MiB = 1024 * 1024;

    private static CancellationToken Ct => TestDatabase.Ct;

    private static string NewFolder() => Path.Combine(Path.GetTempPath(), "stripwolf-tests", Guid.NewGuid().ToString("N"));

    private static long Size(Database database) => new FileInfo(database.FilePath!).Length;

    private static long WalSize(Database database) => File.Exists(database.FilePath + "-wal") ? new FileInfo(database.FilePath + "-wal").Length : 0;

    private static Task<long> AutoVacuumAsync(Database database) => database.WriteAsync(s => s.Command("PRAGMA auto_vacuum").ScalarLong(), Ct); // the writer: pooled readers keep the mode they saw when they opened

    /// <summary>Writes about <paramref name="mib"/> MiB into a scratch table, then deletes it again (as deleting a library does)</summary>
    private static async Task FillAndDeleteAsync(Database database, int mib)
    {
        await database.WriteAsync(s => s.Exec($"""
            CREATE TABLE scratch (data BLOB NOT NULL);
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {mib * 16})
            INSERT INTO scratch (data) SELECT randomblob(65536) FROM n;
            """), Ct);
        await database.OptimizeAsync(Ct);
        await database.WriteAsync(s => s.Exec("DROP TABLE scratch"), Ct);
    }

    [Fact]
    public async Task A_new_database_frees_deleted_pages_in_place()
    {
        var folder = NewFolder();
        try
        {
            await using var database = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            Assert.Equal(2, await AutoVacuumAsync(database));
            await FillAndDeleteAsync(database, 32);
            var before = Size(database);
            Assert.True(before > 30 * MiB, $"filled file is {before} bytes");

            var result = await database.CompactAsync(_ => 0, cancellationToken: Ct);

            Assert.Equal(DatabaseCompactionOutcome.Incremental, result.Outcome);
            Assert.True(result.FreeBytesBefore > 30 * MiB);
            Assert.True(Size(database) < 4 * MiB, $"compacted file is {Size(database)} bytes");
            Assert.Equal(Size(database), result.BytesAfter);
            Assert.Equal(0, WalSize(database));

            // nothing left to free
            Assert.Equal(DatabaseCompactionOutcome.NotNeeded, (await database.CompactAsync(_ => 0, cancellationToken: Ct)).Outcome);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task An_older_database_is_rebuilt_once_when_the_disk_has_room()
    {
        var folder = NewFolder();
        Directory.CreateDirectory(folder);
        try
        {
            // a file made before auto_vacuum was set: it already has a table, so opening it cannot change the mode
            using (var connection = new SqliteConnection($"Data Source={Path.Combine(folder, "stripwolf.db")};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE early (id INTEGER PRIMARY KEY)";
                command.ExecuteNonQuery();
            }
            await using var database = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            Assert.Equal(0, await AutoVacuumAsync(database));
            await FillAndDeleteAsync(database, 32);
            var before = Size(database);

            var full = await database.CompactAsync(_ => 10 * MiB, cancellationToken: Ct);
            Assert.Equal(DatabaseCompactionOutcome.NoDiskSpace, full.Outcome);
            Assert.Equal(before, Size(database));

            var result = await database.CompactAsync(_ => long.MaxValue, cancellationToken: Ct);
            Assert.Equal(DatabaseCompactionOutcome.Rebuilt, result.Outcome);
            Assert.True(Size(database) < 4 * MiB, $"rebuilt file is {Size(database)} bytes");
            Assert.True(WalSize(database) <= Database.WalSizeLimit);
            Assert.Equal(2, await AutoVacuumAsync(database));

            // from now on it frees in place, without a copy
            await FillAndDeleteAsync(database, 16);
            Assert.Equal(DatabaseCompactionOutcome.Incremental, (await database.CompactAsync(_ => 0, cancellationToken: Ct)).Outcome);
            Assert.True(Size(database) < 4 * MiB);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_little_free_space_is_left_alone()
    {
        var folder = NewFolder();
        try
        {
            await using var database = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            await FillAndDeleteAsync(database, 2);
            var before = Size(database);
            var result = await database.CompactAsync(_ => long.MaxValue, cancellationToken: Ct);
            Assert.Equal(DatabaseCompactionOutcome.NotNeeded, result.Outcome);
            Assert.Equal(before, Size(database));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Asked_for_it_gives_back_even_a_little_free_space_and_reports_the_file()
    {
        var folder = NewFolder();
        try
        {
            await using var database = await Database.OpenAsync(new DatabaseOptions { DataPath = folder }, Ct);
            await FillAndDeleteAsync(database, 2);
            var state = await database.FileStateAsync(Ct);
            Assert.Equal(Size(database), state.Bytes);
            Assert.True(state.FreeBytes > 1 * MiB, $"{state.FreeBytes} free bytes");

            // what "Clean up now" passes: any free page counts
            var result = await database.CompactAsync(_ => long.MaxValue, minFreeShare: 0, minFreeBytes: 1, cancellationToken: Ct);

            Assert.Equal(DatabaseCompactionOutcome.Incremental, result.Outcome);
            var after = await database.FileStateAsync(Ct);
            Assert.Equal(0, after.FreeBytes);
            Assert.True(after.Bytes < state.Bytes);
            Assert.Equal(0, after.WalBytes);
            Assert.Equal(DatabaseCompactionOutcome.NotNeeded,
                (await database.CompactAsync(_ => long.MaxValue, minFreeShare: 0, minFreeBytes: 1, cancellationToken: Ct)).Outcome);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }
}
