using StripWolf.Helpers;
using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>The computers that help with the barcode and text searches (<c>helper</c>, docs/helpers.md)</summary>
public sealed class HelperRepository(Database database) : IHelperRepository
{
    private const string Columns = "id, name, created_date, last_seen_date, books, codes";

    public Task<string> CreateAsync(string name, string keyHash, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var id = Tsid.New();
            var command = session.Command("INSERT INTO helper (id, name, key_hash, created_date) VALUES ($id, $n, $k, $now)");
            command.P("$id", id).P("$n", name).P("$k", keyHash).P("$now", session.Now());
            command.ExecuteNonQuery();
            return id;
        }, cancellationToken);

    public Task<Helper?> FindByKeyHashAsync(string keyHash, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command($"SELECT {Columns} FROM helper WHERE key_hash = $k");
            command.P("$k", keyHash);
            using var reader = command.ExecuteReader();
            return reader.Read() ? Read(reader) : null;
        }, cancellationToken);

    public Task<List<Helper>> ListAsync(CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var list = new List<Helper>();
            using var reader = session.Command($"SELECT {Columns} FROM helper ORDER BY name COLLATE NOCASE, id").ExecuteReader();
            while (reader.Read())
            {
                list.Add(Read(reader));
            }
            return list;
        }, cancellationToken);

    public Task NoteAsync(string id, DateTime seen, int books, int codes, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("UPDATE helper SET last_seen_date = $s, books = books + $b, codes = codes + $c WHERE id = $id");
            command.P("$s", seen).P("$b", books).P("$c", codes).P("$id", id);
            command.ExecuteNonQuery();
        }, cancellationToken);

    public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM helper WHERE id = $id");
            command.P("$id", id);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);

    public Task<List<HelperFile>> SampleFilesAsync(string libraryId, string folder, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            // the paths that start with the folder are a range of ux_book_library_url
            var separator = folder.Contains('/') ? '/' : '\\';
            var start = folder.TrimEnd(separator) + separator;
            const string Range = "SELECT url, file_size, file_last_modified FROM book WHERE library_id = $l AND url > $from AND url < $to AND deleted_date IS NULL AND ignored_reason IS NULL";
            var command = session.Command($"SELECT * FROM ({Range} ORDER BY url LIMIT 4) UNION SELECT * FROM ({Range} ORDER BY url DESC LIMIT 4)");
            command.P("$l", libraryId).P("$from", start).P("$to", start[..^1] + (char)(separator + 1));
            var files = new List<HelperFile>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                files.Add(new HelperFile(reader.GetString(0), reader.Long(1), reader.Time(2)));
            }
            return files;
        }, cancellationToken);

    private static Helper Read(Microsoft.Data.Sqlite.SqliteDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), reader.Time(2), reader.TimeOrNull(3), reader.Long(4), reader.Long(5));
}
