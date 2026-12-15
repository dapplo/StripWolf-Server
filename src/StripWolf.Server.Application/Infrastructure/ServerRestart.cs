namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// Restarts the server inside its process (the host's <c>Program</c> builds and starts it again when <see cref="Requested"/> is set),
/// so a restore needs no container restart policy. Used only for restores (docs/backup.md).
/// </summary>
public class ServerRestart(IHostApplicationLifetime lifetime)
{
    /// <summary>A restart was asked for; the host starts the server again after it stopped</summary>
    public bool Requested { get; private set; }

    /// <summary>Stops the server after <paramref name="delay"/> (time for the answer to the request that asked for it) and starts it again</summary>
    public virtual void Request(TimeSpan delay)
    {
        Requested = true;
        _ = Task.Delay(delay).ContinueWith(_ => lifetime.StopApplication(), TaskScheduler.Default);
    }
}
