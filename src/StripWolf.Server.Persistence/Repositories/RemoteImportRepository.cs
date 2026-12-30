using Microsoft.Data.Sqlite;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// Books picked on remote servers to import (<c>remote_import</c>, docs/imports.md "Import from a remote server"). Deleting a remote
/// server or a library's import folder deletes its entries (foreign keys).
/// </summary>
public sealed class RemoteImportRepository(Database database) : IRemoteImportRepository
{
    private const string Columns = """
        id, remote_id, remote_book_id, library_id, series, folder, file_name, size, hash, isbn, oneshot, state, error, path, created_date, ended_date, known_hashes
        """;

    private static RemoteImport Read(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        RemoteId = r.GetString(1),
        RemoteBookId = r.GetString(2),
        LibraryId = r.GetString(3),
        Series = r.GetString(4),
        Folder = r.StrOrNull(5),
        FileName = r.GetString(6),
        Size = r.GetInt64(7),
        Hash = r.GetString(8),
        Isbn = r.GetString(9),
        Oneshot = r.Bool(10),
        State = r.GetString(11),
        Error = r.StrOrNull(12),
        Path = r.StrOrNull(13),
        CreatedDate = r.Time(14),
        EndedDate = r.TimeOrNull(15),
        KnownHashes = Db.ParseStrings(r.GetString(16)),
    };

    private static List<RemoteImport> ReadAll(SqliteCommand command)
    {
        var list = new List<RemoteImport>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(Read(reader));
        }
        return list;
    }

    public Task<List<RemoteImport>> AddAsync(IReadOnlyList<RemoteImport> imports, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var now = session.Now();
            var added = new List<RemoteImport>();
            foreach (var import in imports)
            {
                var command = session.Command("""
                    INSERT INTO remote_import (remote_id, remote_book_id, library_id, series, folder, file_name, size, hash, known_hashes, isbn, oneshot, state, created_date)
                    VALUES ($remote, $book, $library, $series, $folder, $file, $size, $hash, $known, $isbn, $oneshot, $state, $now) RETURNING id
                    """);
                command.P("$remote", import.RemoteId).P("$book", import.RemoteBookId).P("$library", import.LibraryId).P("$series", import.Series)
                    .P("$folder", import.Folder).P("$file", import.FileName).P("$size", import.Size).P("$hash", import.Hash).P("$known", Db.JsonArray(import.KnownHashes)).P("$isbn", import.Isbn)
                    .P("$oneshot", import.Oneshot).P("$state", import.State).P("$now", now);
                added.Add(import with { Id = command.ScalarLong(), CreatedDate = now });
            }
            return added;
        }, cancellationToken);

    public Task<RemoteImport?> GetAsync(long id, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {Columns} FROM remote_import WHERE id = $id");
            command.P("$id", id);
            return ReadAll(command).FirstOrDefault();
        }, cancellationToken);

    public Task<List<RemoteImport>> ListAsync(string? remoteId, string? libraryId, IReadOnlyCollection<string> states, int limit, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT {Columns} FROM remote_import
                WHERE ($remote IS NULL OR remote_id = $remote) AND ($library IS NULL OR library_id = $library)
                  AND ($states IS NULL OR state IN (SELECT value FROM json_each($states)))
                ORDER BY CASE state WHEN 'FAILED' THEN 0 WHEN 'DOWNLOADING' THEN 1 WHEN 'QUEUED' THEN 2 ELSE 3 END, CASE state WHEN 'QUEUED' THEN id ELSE -id END
                LIMIT $limit
                """);
            command.P("$remote", remoteId).P("$library", libraryId).P("$states", states.Count == 0 ? null : Db.JsonArray(states)).P("$limit", limit);
            return ReadAll(command);
        }, cancellationToken);

    public Task<Dictionary<string, Dictionary<string, int>>> CountsAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var libraries = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            var command = session.Command("SELECT library_id, state, count(*) FROM remote_import GROUP BY library_id, state");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var library = reader.GetString(0);
                if (!libraries.TryGetValue(library, out var counts))
                {
                    libraries[library] = counts = new Dictionary<string, int>(StringComparer.Ordinal);
                }
                counts[reader.GetString(1)] = reader.GetInt32(2);
            }
            return libraries;
        }, cancellationToken);

    public Task<Dictionary<string, RemoteImport>> LatestAsync(string remoteId, IReadOnlyCollection<string> remoteBookIds, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"""
                SELECT {Columns} FROM remote_import
                WHERE remote_id = $remote AND remote_book_id IN (SELECT value FROM json_each($books))
                ORDER BY id
                """);
            command.P("$remote", remoteId).P("$books", Db.JsonArray(remoteBookIds));
            // the newest wins (ordered by id)
            var latest = new Dictionary<string, RemoteImport>(StringComparer.Ordinal);
            foreach (var import in ReadAll(command))
            {
                latest[import.RemoteBookId] = import;
            }
            return latest;
        }, cancellationToken);

    public Task<RemoteImport?> NextQueuedAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {Columns} FROM remote_import WHERE state = 'QUEUED' ORDER BY id LIMIT 1");
            return ReadAll(command).FirstOrDefault();
        }, cancellationToken);

    public Task UpdateAsync(RemoteImport import, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("""
                UPDATE remote_import SET state = $state, error = $error, path = $path, ended_date = $ended WHERE id = $id
                """);
            command.P("$id", import.Id).P("$state", import.State).P("$error", import.Error).P("$path", import.Path).P("$ended", import.EndedDate);
            command.ExecuteNonQuery();
            return true;
        }, cancellationToken);

    public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM remote_import WHERE id = $id");
            command.P("$id", id);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);

    public Task<int> RequeueInterruptedAsync(CancellationToken cancellationToken = default) =>
        database.WriteAsync(session => session.Command("UPDATE remote_import SET state = 'QUEUED' WHERE state = 'DOWNLOADING'").ExecuteNonQuery(), cancellationToken);

    public Task<int> PruneAsync(DateTime before, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM remote_import WHERE state IN ('DOWNLOADED', 'FAILED') AND ended_date < $before");
            command.P("$before", before);
            return command.ExecuteNonQuery();
        }, cancellationToken);
}
