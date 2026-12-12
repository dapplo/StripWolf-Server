using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The history of finished conversions to CBZ (<c>conversion_history</c>): one row per converted or failed book, the newest
/// <see cref="Kept"/> kept. Conversions that turned out to have nothing to do are not recorded.
/// </summary>
public sealed class ConversionHistoryRepository(Database database) : IConversionHistoryRepository
{
    /// <summary>Rows kept; older ones are deleted when a new one is added</summary>
    public const int Kept = 2000;

    /// <summary>Records a finished conversion (its <see cref="ConversionHistory.Id"/> and <see cref="ConversionHistory.EndedAt"/> are set here)</summary>
    public Task AddAsync(ConversionHistory entry, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            // target_library_id and target_book_id are left empty: a converted CBZ is no longer a book of another library
            var insert = session.Command("""
                INSERT INTO conversion_history (ended_date, book_id, book_name, library_id, source, reason, destination, target_library_id,
                    target_book_id, target_file, pages, bytes, seconds, error)
                VALUES ($d, $b, $n, $l, $s, $r, $dest, $tl, $tb, $tf, $p, $bytes, $sec, $e)
                """);
            insert.P("$d", session.Now()).P("$b", entry.BookId).P("$n", entry.BookName).P("$l", entry.LibraryId).P("$s", entry.Source)
                .P("$r", entry.Reason).P("$dest", entry.Destination).P("$tl", null).P("$tb", null)
                .P("$tf", entry.TargetFile).P("$p", entry.Pages).P("$bytes", entry.Bytes).P("$sec", Math.Round(entry.Seconds, 1)).P("$e", entry.Error);
            insert.ExecuteNonQuery();
            var prune = session.Command("DELETE FROM conversion_history WHERE id <= (SELECT MAX(id) FROM conversion_history) - $k");
            prune.P("$k", Kept);
            prune.ExecuteNonQuery();
        }, cancellationToken);
    }

    /// <summary>
    /// The newest entries of the libraries <paramref name="libraryIds"/>, older than <paramref name="before"/> when set, at most
    /// <paramref name="size"/>
    /// </summary>
    public Task<ConversionHistoryPage> ListAsync(IReadOnlyCollection<string> libraryIds, long? before, int size, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT id, ended_date, book_id, book_name, library_id, source, reason, destination, target_library_id, target_book_id,
                    target_file, pages, bytes, seconds, error
                FROM conversion_history
                WHERE id < $before AND library_id IN (SELECT value FROM json_each($libs))
                ORDER BY id DESC LIMIT $size
                """);
            command.P("$before", before ?? long.MaxValue).P("$libs", Db.JsonArray(libraryIds)).P("$size", size + 1);
            var list = new List<ConversionHistory>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ConversionHistory(reader.GetInt64(0), reader.Time(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.StrOrNull(10),
                    (int)reader.Long(11), reader.Long(12), reader.GetDouble(13), reader.StrOrNull(14)));
            }
            var more = list.Count > size;
            if (more)
            {
                list.RemoveAt(size);
            }
            return new ConversionHistoryPage(list, more ? list[^1].Id : null);
        }, cancellationToken);
    }
}
