using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
using Microsoft.Data.Sqlite;

namespace StripWolf.Server.Persistence;

/// <summary>
/// One connection while a unit of work uses it. <see cref="Command"/> hands out cached (prepared once, reused) commands
/// for static SQL; <see cref="NewCommand"/> creates a fresh one for dynamic SQL (search queries).
/// </summary>
public sealed class DbSession : IDisposable
{
    private const int MaxCachedCommands = 256;
    private readonly Dictionary<string, SqliteCommand> _commands = new(StringComparer.Ordinal);

    internal DbSession(SqliteConnection connection, Database database)
    {
        Connection = connection;
        Database = database;
    }

    public SqliteConnection Connection { get; }

    public Database Database { get; }

    /// <summary>The open transaction of a write, null for reads</summary>
    public SqliteTransaction? Transaction { get; private set; }

    /// <summary>true inside <see cref="Database.WriteAsync{T}"/></summary>
    public bool IsWriter => Transaction is not null;

    /// <summary>The current time of the database clock, in UTC with millisecond precision</summary>
    public DateTime Now()
    {
        var now = Database.Clock.GetUtcNow().UtcDateTime;
        return new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }

    /// <summary>A cached command for static SQL, parameters cleared</summary>
    public SqliteCommand Command(string sql)
    {
        if (!_commands.TryGetValue(sql, out var command))
        {
            if (_commands.Count >= MaxCachedCommands)
            {
                return NewCommand(sql);
            }
            command = Connection.CreateCommand();
            command.CommandText = sql;
            _commands[sql] = command;
        }
        command.Parameters.Clear();
        command.Transaction = Transaction;
        return command;
    }

    /// <summary>A new (not cached) command; dispose it</summary>
    public SqliteCommand NewCommand(string sql)
    {
        var command = Connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = Transaction;
        return command;
    }

    /// <summary>Executes SQL without parameters (not cached)</summary>
    public int Exec(string sql)
    {
        using var command = NewCommand(sql);
        return command.ExecuteNonQuery();
    }

    internal T InTransaction<T>(Func<DbSession, T> work)
    {
        if (Transaction is not null)
        {
            return work(this);
        }
        using var transaction = Connection.BeginTransaction(deferred: false);
        Transaction = transaction;
        try
        {
            var result = work(this);
            transaction.Commit();
            return result;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
        finally
        {
            Transaction = null;
        }
    }

    public void Dispose()
    {
        foreach (var command in _commands.Values)
        {
            command.Dispose();
        }
        _commands.Clear();
        Connection.Dispose();
    }
}
