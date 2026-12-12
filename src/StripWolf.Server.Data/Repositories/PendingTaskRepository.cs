using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>A background task kept over a restart: its kind and arguments (the server maps it to and from its task types)</summary>
public sealed record PendingTask(string Kind, string LibraryId, string? SeriesId = null, string? BookId = null, bool Deep = false);

/// <summary>
/// The background tasks that had not finished when the server stopped (<c>pending_task</c>): saved at shutdown, taken (read and
/// deleted) at the next start, in their queue order
/// </summary>
public sealed class PendingTaskRepository(Database database)
{
    /// <summary>Replaces the saved tasks with <paramref name="tasks"/> (in queue order)</summary>
    public Task SaveAsync(IReadOnlyList<PendingTask> tasks, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            session.Exec("DELETE FROM pending_task");
            var position = 0;
            foreach (var task in tasks)
            {
                var insert = session.Command("""
                    INSERT INTO pending_task (position, kind, library_id, series_id, book_id, deep) VALUES ($p, $k, $l, $s, $b, $d)
                    """);
                insert.P("$p", position++).P("$k", task.Kind).P("$l", task.LibraryId).P("$s", task.SeriesId).P("$b", task.BookId).P("$d", task.Deep ? 1 : 0);
                insert.ExecuteNonQuery();
            }
        }, cancellationToken);
    }

    /// <summary>Removes the saved tasks with this kind and these arguments (a task that finished after the tasks were saved)</summary>
    public Task RemoveAsync(PendingTask task, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var delete = session.Command("""
                DELETE FROM pending_task WHERE kind = $k AND library_id = $l AND series_id IS $s AND book_id IS $b AND deep = $d
                """);
            delete.P("$k", task.Kind).P("$l", task.LibraryId).P("$s", task.SeriesId).P("$b", task.BookId).P("$d", task.Deep ? 1 : 0);
            delete.ExecuteNonQuery();
        }, cancellationToken);
    }

    /// <summary>The saved tasks in their queue order; they are deleted (each start takes them once)</summary>
    public Task<IReadOnlyList<PendingTask>> TakeAllAsync(CancellationToken cancellationToken = default)
    {
        return database.WriteAsync<IReadOnlyList<PendingTask>>(session =>
        {
            var list = new List<PendingTask>();
            using (var reader = session.Command("SELECT kind, library_id, series_id, book_id, deep FROM pending_task ORDER BY position").ExecuteReader())
            {
                while (reader.Read())
                {
                    list.Add(new PendingTask(reader.GetString(0), reader.GetString(1), reader.StrOrNull(2), reader.StrOrNull(3), reader.Long(4) != 0));
                }
            }
            session.Exec("DELETE FROM pending_task");
            return list;
        }, cancellationToken);
    }
}
