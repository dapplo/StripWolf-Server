namespace StripWolf.Server.Application.Persistence;

/// <summary>Port to the upkeep of the database itself (implemented by the persistence adapter's <c>Database</c>)</summary>
public interface IDatabaseMaintenance
{
    /// <summary>The database file, null for an in-memory database</summary>
    string? FilePath { get; }

    /// <summary>The memory the database engine holds natively, in bytes</summary>
    long NativeMemoryUsed { get; }

    /// <summary>Raised after every committed write (the event hub reads the change feed then)</summary>
    event Action? Committed;

    /// <summary>Updates the query planner's statistics (<c>PRAGMA optimize</c>)</summary>
    Task OptimizeAsync(CancellationToken cancellationToken = default);

    /// <summary>Returns cached memory of idle connections to the system; the number of connections trimmed</summary>
    Task<int> ReleaseMemoryAsync(CancellationToken cancellationToken = default);
}
