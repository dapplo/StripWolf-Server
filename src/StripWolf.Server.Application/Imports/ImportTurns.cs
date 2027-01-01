using System.Threading.Channels;

namespace StripWolf.Server.Application.Imports;

/// <summary>
/// Keeps the background work and an admin's actions on imported files apart: whoever changes a file or its entry takes a turn first. Also wakes
/// the background work before its next tick.
/// </summary>
public sealed class ImportTurns
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Lock _lock = new();
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>Waits for the turn; it ends when the result is disposed. A turn is not taken twice: what needs one says so.</summary>
    internal async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        return new Turn(_turn);
    }

    /// <summary>The libraries woken for since the last round; null: all of them</summary>
    private HashSet<string>? _libraries = new(StringComparer.Ordinal);

    /// <summary>Walks the import folders now (after an admin put files there): of one library, or of all</summary>
    public void Wake(string? libraryId = null)
    {
        lock (_lock)
        {
            if (libraryId is null)
            {
                _libraries = null;
            }
            else
            {
                _libraries?.Add(libraryId);
            }
        }
        _wake.Writer.TryWrite(true);
    }

    /// <summary>Completes at the next <see cref="Wake"/>, with the libraries it was for (null: all of them)</summary>
    internal async Task<IReadOnlySet<string>?> WaitForWakeAsync(CancellationToken cancellationToken)
    {
        await _wake.Reader.ReadAsync(cancellationToken);
        lock (_lock)
        {
            var libraries = _libraries;
            _libraries = new(StringComparer.Ordinal);
            return libraries;
        }
    }

    private sealed class Turn(SemaphoreSlim turn) : IDisposable
    {
        private SemaphoreSlim? _held = turn;

        public void Dispose() => Interlocked.Exchange(ref _held, null)?.Release();
    }
}
