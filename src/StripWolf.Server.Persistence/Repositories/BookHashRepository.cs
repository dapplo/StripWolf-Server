using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>The other checksums the books are known by (<c>book_known_hash</c>, docs/data-layer.md "Checksums of a book")</summary>
public sealed class BookHashRepository(Database database) : IBookHashRepository
{
    public async Task AddAsync(string bookId, IReadOnlyCollection<string> hashes, CancellationToken cancellationToken = default)
    {
        if (hashes.Count == 0)
        {
            return;
        }
        // read first: most downloads repeat one that is known, and need not wait for the writer
        var missing = await database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT COUNT(*) FROM book b, json_each($hashes) h WHERE b.id = $b AND h.value <> b.file_hash
                  AND NOT EXISTS (SELECT 1 FROM book_known_hash k WHERE k.book_id = b.id AND k.file_hash = h.value)
                """);
            command.P("$b", bookId).P("$hashes", Db.JsonArray(hashes));
            return command.ScalarLong() > 0;
        }, cancellationToken);
        if (missing)
        {
            await database.WriteAsync(session =>
            {
                KnownHashSql.Add(session, bookId, hashes);
                return true;
            }, cancellationToken);
        }
    }

    public Task AddOfRemoteImportAsync(string bookId, string libraryId, string path, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("""
                SELECT known_hashes, hash FROM remote_import WHERE library_id = $l AND path = $p AND state = 'DOWNLOADED' ORDER BY id DESC LIMIT 1
                """);
            command.P("$l", libraryId).P("$p", path);
            List<string> hashes;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return false;
                }
                hashes = [.. Db.ParseStrings(reader.GetString(0)), reader.GetString(1)];
            }
            KnownHashSql.Add(session, bookId, hashes);
            return true;
        }, cancellationToken);
}
