using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Sql;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>The books in the write folders and the moves of their files into the root (<c>write_folder_move</c>)</summary>
public sealed class WriteFolderRepository(Database database) : IWriteFolderRepository
{
    public Task<List<WriteFolderBook>> ListBooksAsync(string libraryId, string folder, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("""
                SELECT id, url, file_size, file_last_modified FROM book
                WHERE library_id = $l AND deleted_date IS NULL AND substr(url, 1, length($f)) = $f
                ORDER BY url
                """);
            command.P("$l", libraryId).P("$f", Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar);
            var books = new List<WriteFolderBook>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                books.Add(new WriteFolderBook(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.Time(3)));
            }
            return books;
        }, cancellationToken);

    public Task<List<WriteFolderMove>> ListMovesAsync(string libraryId, CancellationToken cancellationToken = default) =>
        database.ReadAsync(session =>
        {
            var command = session.Command("SELECT source, target FROM write_folder_move WHERE library_id = $l ORDER BY source");
            command.P("$l", libraryId);
            var moves = new List<WriteFolderMove>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                moves.Add(new WriteFolderMove(reader.GetString(0), reader.GetString(1)));
            }
            return moves;
        }, cancellationToken);

    public Task StartMoveAsync(string libraryId, WriteFolderMove move, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("INSERT OR REPLACE INTO write_folder_move (library_id, source, target) VALUES ($l, $s, $t)");
            command.P("$l", libraryId).P("$s", move.Source).P("$t", move.Target);
            return command.ExecuteNonQuery();
        }, cancellationToken);

    public Task FollowMoveAsync(string libraryId, WriteFolderMove move, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            string[] statements =
            [
                "UPDATE OR REPLACE loose_book_join SET book_url = $t WHERE library_id = $l AND book_url = $s",
                // the path as IgnoreSql.RelativePath makes it: relative to the root, a file of the write folder in full
                """
                UPDATE OR REPLACE file_override
                SET path = (SELECT CASE WHEN substr($t, 1, length(l.root) + 1) = l.root || '/' THEN substr($t, length(l.root) + 2) ELSE $t END FROM library l WHERE l.id = $l)
                WHERE library_id = $l AND path = $s
                """,
                "UPDATE import_item SET placed_path = $t WHERE library_id = $l AND placed_path = $s",
            ];
            foreach (var statement in statements)
            {
                session.Command(statement).P("$l", libraryId).P("$s", move.Source).P("$t", move.Target).ExecuteNonQuery();
            }
        }, cancellationToken);

    public Task EndMoveAsync(string libraryId, WriteFolderMove move, CancellationToken cancellationToken = default) =>
        database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM write_folder_move WHERE library_id = $l AND source = $s");
            command.P("$l", libraryId).P("$s", move.Source);
            return command.ExecuteNonQuery();
        }, cancellationToken);
}
