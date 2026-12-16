namespace StripWolf.Server.Recovery;

/// <summary>What the server does before it answers (shown on the starting page, <see cref="StartingHost"/>)</summary>
public enum StartupStep
{
    /// <summary>Anything not listed below: settings, the first admin, the services</summary>
    Preparing,

    /// <summary>The check of the database file (<c>StripWolf:Backup:CheckOnStart</c>)</summary>
    Checking,

    /// <summary>A restore of a backup (asked for on the Backups page, <c>restore.zip</c>, or <c>StripWolf:Backup:RestoreFrom</c>)</summary>
    Restoring,

    /// <summary>The copy of the database before an upgrade</summary>
    BackingUp,

    /// <summary>Opening the database and bringing its schema up to date</summary>
    Opening,
}

/// <summary>The step of the start the server is in, and since when (thread-safe: the starting page reads it while the start writes it)</summary>
public sealed class StartupProgress(TimeProvider clock)
{
    private readonly long _started = clock.GetTimestamp();
    private State _current = new(StartupStep.Preparing, clock.GetTimestamp());

    public StartupStep Step => Volatile.Read(ref _current).Step;

    /// <summary>Time since the process began this start</summary>
    public TimeSpan Elapsed => clock.GetElapsedTime(_started);

    /// <summary>Time spent in the current step</summary>
    public TimeSpan InStep => clock.GetElapsedTime(Volatile.Read(ref _current).Since);

    public void Begin(StartupStep step) => Volatile.Write(ref _current, new State(step, clock.GetTimestamp()));

    private sealed record State(StartupStep Step, long Since);
}
