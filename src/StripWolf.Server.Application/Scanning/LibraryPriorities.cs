using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;

namespace StripWolf.Server.Application.Scanning;

/// <summary>
/// The <see cref="Library.BackgroundPriority"/> of every library, in memory, so the <see cref="TaskQueue"/> and the conversion worker
/// can order background work without a database read. The library repository keeps it current (list, create, update, delete);
/// <see cref="LibraryPrioritiesLoader"/> fills it before any background service starts.
/// </summary>
public sealed class LibraryPriorities
{
    private readonly ConcurrentDictionary<string, int> _priorities = new(StringComparer.Ordinal);

    /// <summary>The priority of a library (<see cref="LibraryPriority.Normal"/> for an unknown one or null)</summary>
    public int Of(string? libraryId) => libraryId is not null && _priorities.TryGetValue(libraryId, out var priority) ? priority : LibraryPriority.Normal;

    /// <summary>Remembers the priority of a library</summary>
    public void Set(Library library) => _priorities[library.Id] = library.BackgroundPriority;

    /// <summary>Forgets a deleted library</summary>
    public void Remove(string libraryId) => _priorities.TryRemove(libraryId, out _);
}

/// <summary>Reads the libraries' priorities before the background services start (registered right after the pause loader)</summary>
public sealed class LibraryPrioritiesLoader(ILibraryRepository libraries) : IHostedService
{
    // listing every library updates LibraryPriorities (the repository sets each one it reads)
    public Task StartAsync(CancellationToken cancellationToken) => libraries.ListAsync(LibraryAccess.All, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
