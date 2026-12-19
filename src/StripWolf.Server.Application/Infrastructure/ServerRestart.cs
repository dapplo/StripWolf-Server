using StripWolf.Server.Application.Updates;

namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// Restarts the server inside its process (the host's <c>Program</c> builds and starts it again when <see cref="Requested"/> is set),
/// so a restore needs no container restart policy. Used for restores (docs/backup.md) and for the self-update of a standalone
/// download (<see cref="RequestUpdate"/>: <c>Program</c> then swaps the files and starts the new version instead).
/// </summary>
public class ServerRestart(IHostApplicationLifetime lifetime)
{
    /// <summary>A restart was asked for; the host starts the server again after it stopped</summary>
    public bool Requested { get; private set; }

    /// <summary>The new version the host swaps in when the server stopped, null for a plain restart</summary>
    public StagedUpdate? Update { get; private set; }

    /// <summary>Stops the server after <paramref name="delay"/> (time for the answer to the request that asked for it) and starts it again</summary>
    public virtual void Request(TimeSpan delay)
    {
        Requested = true;
        _ = Task.Delay(delay).ContinueWith(_ => lifetime.StopApplication(), TaskScheduler.Default);
    }

    /// <summary>Stops the server after <paramref name="delay"/>; the host then swaps in <paramref name="update"/> and starts it</summary>
    public virtual void RequestUpdate(StagedUpdate update, TimeSpan delay)
    {
        Update = update;
        Request(delay);
    }
}
