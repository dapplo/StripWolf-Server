using System.Threading.Channels;

namespace StripWolf.Server.Application.Imports;

/// <summary>
/// Keeps the background work and an admin's actions on imported files apart: whoever changes a file or its entry takes a turn first. Also wakes
/// the background work before its next tick.
/// </summary>
public sealed class ImportTurns
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    /// <summary>Waits for the turn; it ends when the result is disposed. A turn is not taken twice: what needs one says so.</summary>
    internal async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        return new Turn(_turn);
    }

    /// <summary>Walks the import folders now (after an admin put files there)</summary>
    public void Wake() => _wake.Writer.TryWrite(true);

    /// <summary>Completes at the next <see cref="Wake"/></summary>
    internal async Task WaitForWakeAsync(CancellationToken cancellationToken) => await _wake.Reader.ReadAsync(cancellationToken);

    private sealed class Turn(SemaphoreSlim turn) : IDisposable
    {
        private SemaphoreSlim? _held = turn;

        public void Dispose() => Interlocked.Exchange(ref _held, null)?.Release();
    }
}
