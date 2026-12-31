using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>The runs that arranged the files of the libraries (<c>folder_arrangement</c>)</summary>
public sealed class FolderArrangementRepository(Database database) : IFolderArrangementRepository
{
    /// <summary>The runs kept per library; an older one can only be undone when every newer one was</summary>
    private const int KeptRuns = 10;

    public Task<List<ArrangeableSeries>> ListSeriesAsync(string libraryId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var writers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var people = session.Command($"SELECT a.book_id, a.name FROM {BookCreditSql.Of("SELECT id FROM book WHERE library_id = $l")} a WHERE a.role = 'writer' ORDER BY a.book_id, a.position");
            people.P("$l", libraryId);
            using (var reader = people.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (!writers.TryGetValue(reader.GetString(0), out var names))
                    {
                        writers[reader.GetString(0)] = names = [];
                    }
                    names.Add(reader.GetString(1));
                }
            }
            var command = session.Command("""
                SELECT s.id, s.url, sm.title, b.id, b.url, b.file_number_sort
                FROM series s JOIN series_metadata sm ON sm.series_id = s.id JOIN book b ON b.series_id = s.id
                WHERE s.library_id = $l AND s.deleted_date IS NULL AND s.oneshot = 0 AND b.deleted_date IS NULL
                ORDER BY s.url, s.id, b.url
                """);
            command.P("$l", libraryId);
            var list = new List<ArrangeableSeries>();
            var books = new List<ArrangeableBook>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (list.Count == 0 || list[^1].Id != reader.GetString(0))
                    {
                        books = [];
                        list.Add(new ArrangeableSeries(reader.GetString(0), reader.GetString(1), reader.GetString(2), books));
                    }
                    books.Add(new ArrangeableBook(reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : (float)reader.GetDouble(5),
                        writers.GetValueOrDefault(reader.GetString(3)) ?? []));
                }
            }
            return list;
        }, cancellationToken);

    public Task<long> CreateAsync(string libraryId, FolderTarget target, IReadOnlyList<SeriesMove> moves, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var run = Id(session.Command("INSERT INTO folder_arrangement (library_id, target, created_date) VALUES ($l, $t, $now) RETURNING id")
                .P("$l", libraryId).P("$t", EnumNames.Of(target)).P("$now", session.Now()));
            foreach (var move in moves)
            {
                var id = Id(session.Command("""
                    INSERT INTO folder_arrangement_series (arrangement_id, series_id, title, folder_from, folder_to, state) VALUES ($r, $s, $n, $f, $t, $st) RETURNING id
                    """).P("$r", run).P("$s", move.SeriesId).P("$n", move.Title).P("$f", move.From).P("$t", move.To).P("$st", move.State));
                InsertFiles(session, id, move.Files);
            }
            session.Command("""
                DELETE FROM folder_arrangement WHERE library_id = $l AND id NOT IN (SELECT id FROM folder_arrangement WHERE library_id = $l ORDER BY id DESC LIMIT $n)
                """).P("$l", libraryId).P("$n", KeptRuns).ExecuteNonQuery();
            return run;
        }, cancellationToken);

    public Task<List<ArrangementRun>> ListRunsAsync(string libraryId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var series = Read(session, "a.library_id = $l", libraryId, null, null).ToLookup(entry => entry.Run, entry => entry.Move);
            var command = session.Command("SELECT id, target, created_date FROM folder_arrangement WHERE library_id = $l ORDER BY id DESC");
            command.P("$l", libraryId);
            var runs = new List<ArrangementRun>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                runs.Add(new ArrangementRun(reader.GetInt64(0), EnumNames.ParseFolderTarget(reader.GetString(1)), reader.Time(2), series[reader.GetInt64(0)].ToList()));
            }
            return runs;
        }, cancellationToken);

    public Task<List<SeriesMove>> ListMovesAsync(string libraryId, long? runId, IReadOnlyCollection<string> states, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            const string where = "a.library_id = $l AND ($r IS NULL OR a.id = $r) AND m.state IN (SELECT value FROM json_each($s))";
            var files = new Dictionary<long, List<MovedFile>>();
            var command = session.Command($"""
                SELECT f.series_move_id, f.source, f.target, f.book_id, f.loose
                FROM folder_arrangement a JOIN folder_arrangement_series m ON m.arrangement_id = a.id JOIN folder_arrangement_file f ON f.series_move_id = m.id
                WHERE {where} ORDER BY f.series_move_id, f.source
                """);
            command.P("$l", libraryId).P("$r", runId).P("$s", Db.JsonArray(states));
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    if (!files.TryGetValue(reader.GetInt64(0), out var list))
                    {
                        files[reader.GetInt64(0)] = list = [];
                    }
                    list.Add(new MovedFile(reader.GetString(1), reader.GetString(2), reader.StrOrNull(3), reader.Bool(4)));
                }
            }
            return Read(session, where, libraryId, runId, states).Select(entry => entry.Move with { Files = files.GetValueOrDefault(entry.Move.Id) ?? [] }).ToList();
        }, cancellationToken);

    public Task SaveAsync(SeriesMove move, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            session.Command("""
                UPDATE folder_arrangement_series SET state = $st, joined = $j, mark_from = $mf, mark_to = $mt, problem = $p, detail = $d WHERE id = $id
                """).P("$st", move.State).P("$j", move.Joined).P("$mf", move.MarkFrom).P("$mt", move.MarkTo).P("$p", move.Problem).P("$d", move.Detail).P("$id", move.Id)
                .ExecuteNonQuery();
            session.Command("DELETE FROM folder_arrangement_file WHERE series_move_id = $id").P("$id", move.Id).ExecuteNonQuery();
            InsertFiles(session, move.Id, move.Files);
            return true;
        }, cancellationToken);

    public Task FollowAsync(FollowedMove move, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            foreach (var file in move.Files.Where(file => file.BookId is not null))
            {
                FollowBook(session, move, file);
            }
            if (move.SeriesId is { } seriesId)
            {
                // the files other people put in it keep it (docs/loose-books.md)
                session.Command("UPDATE loose_book_join SET series_url = $t WHERE library_id = $l AND series_url = $f")
                    .P("$l", move.LibraryId).P("$t", move.To).P("$f", move.From).ExecuteNonQuery();
                if (TakeUrl(session, "series", move.LibraryId, seriesId, move.From, move.To))
                {
                    Writes.Log(session, ChangeKind.Series, seriesId);
                }
            }
            return true;
        }, cancellationToken);

    private static void FollowBook(DbSession session, FollowedMove move, MovedFile file)
    {
        var id = file.BookId!;
        // the name its author folder gave it: gone with the folder, unless it is stored now
        session.Command("""
            INSERT INTO book_author (book_id, position, name, role)
            SELECT b.id, COALESCE((SELECT MAX(position) + 1 FROM book_author WHERE book_id = b.id), 0), s.folder_author, 'writer'
            FROM book b JOIN series s ON s.id = b.series_id JOIN book_metadata bm ON bm.book_id = b.id
            WHERE b.id = $id AND b.url <> $t AND bm.authors_lock = 0 AND s.folder_author IS NOT NULL AND s.folder_author <> COALESCE($a, '') COLLATE NOCASE
                AND NOT EXISTS (SELECT 1 FROM book_author w WHERE w.book_id = b.id AND w.role = 'writer')
            """).P("$id", id).P("$t", file.Target).P("$a", move.Author).ExecuteNonQuery();
        if (TakeUrl(session, "book", move.LibraryId, id, file.Source, file.Target))
        {
            Writes.IndexBook(session, id);
            Writes.Log(session, ChangeKind.Book, id);
        }
        if (file.Loose)
        {
            if (move.Joins)
            {
                session.Command("""
                    INSERT INTO loose_book_join (library_id, book_url, series_url, joined_date) VALUES ($l, $b, $s, $now)
                    ON CONFLICT (library_id, book_url) DO UPDATE SET series_url = excluded.series_url
                    """).P("$l", move.LibraryId).P("$b", file.Target).P("$s", move.To).P("$now", session.Now()).ExecuteNonQuery();
            }
            else
            {
                session.Command("DELETE FROM loose_book_join WHERE library_id = $l AND book_url = $b").P("$l", move.LibraryId).P("$b", file.Source).ExecuteNonQuery();
            }
        }
        var root = Path.TrimEndingDirectorySeparator(move.Root) + Path.DirectorySeparatorChar;
        string Relative(string path) => path.StartsWith(root, StringComparison.Ordinal) ? path[root.Length..] : path;
        session.Command("UPDATE OR REPLACE file_override SET path = $t WHERE library_id = $l AND path = $s")
            .P("$l", move.LibraryId).P("$s", Relative(file.Source)).P("$t", Relative(file.Target)).ExecuteNonQuery();
        session.Command("UPDATE import_item SET placed_path = $t WHERE library_id = $l AND placed_path = $s")
            .P("$l", move.LibraryId).P("$s", file.Source).P("$t", file.Target).ExecuteNonQuery();
    }

    /// <summary>
    /// Gives a book or series another path; false when it has it. A row that still has that path is in the trash (its file is gone, or the
    /// new one could not be there): it changes places with this one.
    /// </summary>
    private static bool TakeUrl(DbSession session, string table, string libraryId, string id, string from, string to)
    {
        if (session.Command($"SELECT url FROM {table} WHERE id = $id AND library_id = $l").P("$id", id).P("$l", libraryId).ExecuteScalar() is not string url || url == to)
        {
            return false;
        }
        var other = session.Command($"SELECT id FROM {table} WHERE library_id = $l AND url = $t").P("$l", libraryId).P("$t", to).ExecuteScalar() as string;
        if (other is not null)
        {
            Set(other, to + "\n" + other);
        }
        Set(id, to);
        if (other is not null && session.Command($"SELECT 1 FROM {table} WHERE library_id = $l AND url = $f").P("$l", libraryId).P("$f", from).ExecuteScalar() is null)
        {
            Set(other, from);
        }
        return true;

        void Set(string row, string path) => session.Command($"UPDATE {table} SET url = $u, last_modified_date = $now WHERE id = $id")
            .P("$u", path).P("$now", session.Now()).P("$id", row).ExecuteNonQuery();
    }

    private static void InsertFiles(DbSession session, long moveId, IReadOnlyList<MovedFile> files)
    {
        foreach (var file in files)
        {
            session.Command("INSERT INTO folder_arrangement_file (series_move_id, source, target, book_id, loose) VALUES ($m, $s, $t, $b, $o)")
                .P("$m", moveId).P("$s", file.Source).P("$t", file.Target).P("$b", file.BookId).P("$o", file.Loose).ExecuteNonQuery();
        }
    }

    private static long Id(Microsoft.Data.Sqlite.SqliteCommand command) => (long)command.ExecuteScalar()!;

    private static List<(long Run, SeriesMove Move)> Read(DbSession session, string where, string libraryId, long? runId, IReadOnlyCollection<string>? states)
    {
        var command = session.Command($"""
            SELECT m.arrangement_id, m.id, m.series_id, m.title, m.folder_from, m.folder_to, m.state, m.joined, m.mark_from, m.mark_to, m.problem, m.detail
            FROM folder_arrangement a JOIN folder_arrangement_series m ON m.arrangement_id = a.id WHERE {where} ORDER BY m.id
            """);
        command.P("$l", libraryId);
        if (states is not null)
        {
            command.P("$r", runId).P("$s", Db.JsonArray(states));
        }
        var moves = new List<(long, SeriesMove)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            moves.Add((reader.GetInt64(0), new SeriesMove(reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.GetString(6), [], reader.Bool(7), reader.Bool(8), reader.Bool(9), reader.StrOrNull(10), reader.StrOrNull(11))));
        }
        return moves;
    }
}
