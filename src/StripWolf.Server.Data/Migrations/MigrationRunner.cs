using Microsoft.Data.Sqlite;
using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Migrations;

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
        var current = (int)session.NewCommand("SELECT COALESCE(MAX(version), 0) FROM schema_version").ScalarLong();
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
        AddColumn(session, "library", "import_ocr_isbn", "INTEGER NOT NULL DEFAULT 0");
        return current;
    }

    /// <summary>
    /// Adds a column added in place to the initial migration before the first release to a database made before it existed (the
    /// definition must have a default, SQLite fills it into the existing rows)
    /// </summary>
    private static void AddColumn(DbSession session, string table, string column, string definition)
    {
        using var check = session.NewCommand($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $c");
        check.P("$c", column);
        if (check.ScalarLong() == 0)
        {
            session.Exec($"ALTER TABLE {table} ADD COLUMN {column} {definition}");
        }
    }
}
