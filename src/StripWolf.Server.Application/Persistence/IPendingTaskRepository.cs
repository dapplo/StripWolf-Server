
namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>PendingTaskRepository</c></summary>
public interface IPendingTaskRepository
{
    /// <summary>Replaces the saved tasks with <paramref name="tasks"/> (in queue order)</summary>
    Task SaveAsync(IReadOnlyList<PendingTask> tasks, CancellationToken cancellationToken = default);

    /// <summary>Removes the saved tasks with this kind and these arguments (a task that finished after the tasks were saved)</summary>
    Task RemoveAsync(PendingTask task, CancellationToken cancellationToken = default);

    /// <summary>The saved tasks in their queue order; they are deleted (each start takes them once)</summary>
    Task<IReadOnlyList<PendingTask>> TakeAllAsync(CancellationToken cancellationToken = default);
}
