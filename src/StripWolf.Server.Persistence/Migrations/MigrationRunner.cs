using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Migrations;

/// <summary>A numbered schema migration. Never edit one that has shipped; add the next number instead.</summary>
public sealed record Migration(int Version, string Name, string Sql);

/// <summary>Applies pending migrations, each in its own transaction, recording them in <c>schema_version</c></summary>
internal static class MigrationRunner
{
    /// <summary>All migrations in order</summary>
    public static IReadOnlyList<Migration> All { get; } =
    [
        M0001Initial.Migration,
    ];

    public static int Apply(DbSession session)
    {
        session.Exec("CREATE TABLE IF NOT EXISTS schema_version (version INTEGER PRIMARY KEY NOT NULL, name TEXT NOT NULL, applied_date TEXT NOT NULL);");
        using var version = session.NewCommand("SELECT COALESCE(MAX(version), 0) FROM schema_version");
        var current = (int)version.ScalarLong();
        var latest = All.Count == 0 ? 0 : All[^1].Version;
        if (current > latest)
        {
            throw new InvalidOperationException($"The database schema version {current} is newer than this server ({latest}); refusing to start.");
        }
        foreach (var migration in All)
        {
            if (migration.Version <= current)
            {
                continue;
            }
            session.InTransaction(s =>
            {
                s.Exec(migration.Sql);
                using var command = s.NewCommand("INSERT INTO schema_version (version, name, applied_date) VALUES ($v, $n, $d)");
                command.P("$v", migration.Version).P("$n", migration.Name).P("$d", s.Now());
                command.ExecuteNonQuery();
                return true;
            });
            current = migration.Version;
        }
        // tables added to the initial migration after pre-releases had applied it (nothing is released yet, see M0001Initial)
        session.Exec(M0001Initial.ConversionHistorySql);
        session.Exec(M0001Initial.PendingTaskSql);
        session.Exec(M0001Initial.DuplicateChoiceSql);
        session.Exec(M0001Initial.BookOcrSql);
        session.Exec(M0001Initial.BookIsbnSql);
        session.Exec(M0001Initial.RemoteSyncSql);
        session.Exec(M0001Initial.ShelfSql);
        session.Exec(M0001Initial.BookPdfMetadataSql);
        session.Exec(M0001Initial.ImportSql);
        session.Exec(M0001Initial.PageHashSql);
        session.Exec(M0001Initial.ScanHistorySql);
        session.Exec(M0001Initial.AccessAttemptSql);
        session.Exec(M0001Initial.LooseBookJoinSql);
        session.Exec(M0001Initial.BookKnownHashSql);
        session.Exec(M0001Initial.PagePanelSql);
        session.Exec(M0001Initial.BookFileWriteSql);
        session.Exec(M0001Initial.WriteFolderMoveSql);
        session.Exec(M0001Initial.FolderArrangementSql);
        session.Exec(M0001Initial.CoverChoiceSql);
        session.Exec(M0001Initial.AccountSetupSql);
        session.Exec(M0001Initial.KnownIdentificationSql);
        session.Exec(M0001Initial.BookTitleMatchSql);
        session.Exec(M0001Initial.CatalogueMatchSql);
        session.Exec(M0001Initial.MissingBooksSql);
        session.Exec(M0001Initial.RecentSeenSql);
        session.Exec(M0001Initial.PageBookmarkSql);
        session.Exec(M0001Initial.ReadingMarkSql);
        session.Exec(M0001Initial.ReadingHistorySql);
        session.Exec(M0001Initial.HelperSql);
        session.Exec(M0001Initial.DamagedPageSql);
        // book_gtin is made (and filled from older data) by PatchPreRelease
        M0001Initial.PatchPreRelease(session);
        return current;
    }
}
