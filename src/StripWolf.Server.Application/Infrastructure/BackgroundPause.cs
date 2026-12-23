using System.Globalization;

namespace StripWolf.Server.Application.Infrastructure;

/// <summary>
/// An admin's pause of the background work: scans, imports (analysis, hashing, barcodes, OCR, ISBN lookups) and conversions to CBZ.
/// While paused, the task worker takes no new task, a running scan stops before its next book, the barcode, OCR and ISBN searches
/// and the hashing stop before their next book, and the conversion worker starts no library or ahead-of-time conversion; nothing is
/// cancelled or forgotten, everything goes on where it stopped after <see cref="ResumeAsync"/>. New work (a scan that is due, the
/// file watcher's changes, an upload) is queued meanwhile and waits. Reading is never paused: a conversion a reader waits for runs.
/// The pause survives a restart (setting <see cref="SettingName"/>): the startup work is queued but waits.
/// <para>
/// The <see cref="TemperatureGuard"/> holds the same work when the server runs hot (<see cref="SetHeat"/>): at the slow level the
/// background work runs one book at a time and its threads rest as long as they worked (<see cref="SlowedForHeat"/>), at the pause
/// level it waits exactly as for an admin's pause, and goes on by itself once the server has cooled down. The heat pause is not
/// saved (the guard measures again right after a start) and an admin's resume does not end it.
/// </para>
/// </summary>
public sealed class BackgroundPause(IServerSettingRepository settings, TimeProvider clock, ILogger<BackgroundPause> logger)
{
    /// <summary>The setting that holds when the pause began (round-trip UTC time); not set while the work runs</summary>
    public const string SettingName = "background_paused_since";

    private readonly object _lock = new();
    private readonly AsyncLocal<object?> _work = new();
    private readonly AsyncLocal<bool> _exempt = new();
    private readonly Dictionary<object, int> _held = new(ReferenceEqualityComparer.Instance);
    private TaskCompletionSource _resumed = Resumed();
    private Task? _loaded;
    private DateTime? _since;
    private HeatState? _heat;

    /// <summary>Raised after a pause or a resume (outside the lock); handlers must return at once</summary>
    public event Action? Changed;

    /// <summary>When the admin paused the background work, or null while it runs (call <see cref="LoadAsync"/> once first)</summary>
    public DateTime? PausedSince
    {
        get
        {
            lock (_lock)
            {
                return _since;
            }
        }
    }

    /// <summary>The background work is paused: by an admin, or because the server is too hot</summary>
    public bool IsPaused
    {
        get
        {
            lock (_lock)
            {
                return _since is not null || _heat?.Level == HeatLevels.Paused;
            }
        }
    }

    /// <summary>What the temperature guard does now; null before its first reading (or in a setup without one)</summary>
    public HeatState? Heat
    {
        get
        {
            lock (_lock)
            {
                return _heat;
            }
        }
    }

    /// <summary>The temperature guard slows the background work down (or pauses it): one book at a time, with rests</summary>
    public bool SlowedForHeat => HeatLevels.Slowing(Heat?.Level);

    /// <summary>
    /// The temperature guard's new state (<see cref="TemperatureGuard"/>): at <see cref="HeatLevels.Paused"/> the work waits as for an
    /// admin's pause, at any other level the heat holds nothing (an admin's pause still does)
    /// </summary>
    public void SetHeat(HeatState heat)
    {
        bool changed;
        lock (_lock)
        {
            changed = _heat?.Level != heat.Level;
            _heat = heat;
        }
        if (changed)
        {
            Update();
        }
    }

    /// <summary>Reads the saved pause (once; later calls return the same task)</summary>
    public Task LoadAsync(CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            return _loaded ??= LoadCoreAsync(cancellationToken);
        }
    }

    private async Task LoadCoreAsync(CancellationToken cancellationToken)
    {
        string? saved;
        try
        {
            saved = await settings.GetAsync(SettingName, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Whether the background work was paused could not be read; it runs");
            return;
        }
        if (saved is not null && DateTime.TryParse(saved, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var since))
        {
            since = since.ToUniversalTime();
            Set(since);
            logger.LogWarning("Scans, imports and conversions are paused since {Since:u} (an admin paused them); resume them on the Libraries page", since);
        }
    }

    /// <summary>Pauses the background work (nothing happens when it is paused already); returns when the pause began</summary>
    public async Task<DateTime> PauseAsync(CancellationToken cancellationToken = default)
    {
        await LoadAsync(cancellationToken);
        if (PausedSince is { } already)
        {
            return already;
        }
        var now = clock.GetUtcNow().UtcDateTime;
        now = new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        await settings.SetAsync(SettingName, now.ToString("O", CultureInfo.InvariantCulture), cancellationToken);
        Set(now);
        logger.LogInformation("Scans, imports and conversions paused by an admin");
        return now;
    }

    /// <summary>Lets the background work go on (nothing happens when it runs)</summary>
    public async Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        await LoadAsync(cancellationToken);
        if (PausedSince is null)
        {
            return;
        }
        await settings.SetAsync(SettingName, null, cancellationToken);
        Set(null);
        logger.LogInformation("Scans, imports and conversions resumed by an admin");
    }

    /// <summary>
    /// Names the work that runs in the current async flow (the task a worker lane took) until the result is disposed: while a
    /// <see cref="WaitAsync"/> of that flow waits for the resume, <see cref="IsHolding"/> says so, so the admin's list of background
    /// work shows it as paused instead of running. Call it from a synchronous point of the flow (the value flows into what it awaits).
    /// <paramref name="exempt"/>: the work is something a person asked for directly (the quick lane, <c>ServerTask.Immediate</c>):
    /// no <see cref="WaitAsync"/> of its flow waits, not even deep inside it (a series analysis, a series' details write)
    /// </summary>
    public WorkScope Track(object work, bool exempt = false)
    {
        var previous = _work.Value;
        var previousExempt = _exempt.Value;
        _work.Value = work;
        _exempt.Value = exempt;
        return new WorkScope(this, previous, previousExempt);
    }

    /// <summary>The pause holds the work of the current async flow: paused, and the flow is not exempt (see <see cref="Track"/>)</summary>
    public bool HoldsThisFlow => IsPaused && !_exempt.Value;

    /// <summary>The current async flow is something a person asked for directly (see <see cref="Track"/>)</summary>
    public bool ExemptsThisFlow => _exempt.Value;

    /// <summary>The pause holds <paramref name="work"/> (named with <see cref="Track"/>): it waits for the resume, nothing of it runs</summary>
    public bool IsHolding(object work)
    {
        lock (_lock)
        {
            return _held.ContainsKey(work);
        }
    }

    /// <summary>Restores the work named before <see cref="Track"/></summary>
    public readonly struct WorkScope(BackgroundPause pause, object? previous, bool previousExempt) : IDisposable
    {
        public void Dispose()
        {
            if (pause is not null)
            {
                pause._work.Value = previous;
                pause._exempt.Value = previousExempt;
            }
        }
    }

    /// <summary>Returns at once while the work runs, else when it is resumed (or <paramref name="cancellationToken"/> is cancelled)</summary>
    public async ValueTask WaitAsync(CancellationToken cancellationToken)
    {
        if (_exempt.Value)
        {
            return;
        }
        var loaded = LoadAsync(cancellationToken);
        if (!loaded.IsCompleted)
        {
            await loaded.ConfigureAwait(false);
        }
        Task resumed;
        lock (_lock)
        {
            resumed = _resumed.Task;
        }
        if (resumed.IsCompleted)
        {
            return;
        }
        // several waits of one task at once (a scan's parallel turns) count each
        var work = _work.Value;
        if (work is not null)
        {
            Hold(work, 1);
        }
        try
        {
            await resumed.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (work is not null)
            {
                Hold(work, -1);
            }
        }
    }

    private void Hold(object work, int change)
    {
        lock (_lock)
        {
            var count = _held.GetValueOrDefault(work) + change;
            if (count > 0)
            {
                _held[work] = count;
            }
            else
            {
                _held.Remove(work);
            }
        }
    }

    private void Set(DateTime? since)
    {
        lock (_lock)
        {
            _since = since;
        }
        Update();
    }

    /// <summary>Lets the waiting work go on when neither the admin nor the heat holds it any more, else makes new waits wait</summary>
    private void Update()
    {
        lock (_lock)
        {
            if (_since is null && _heat?.Level != HeatLevels.Paused)
            {
                _resumed.TrySetResult();
            }
            else if (_resumed.Task.IsCompleted)
            {
                _resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        Changed?.Invoke();
    }

    private static TaskCompletionSource Resumed()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }
}

/// <summary>
/// Reads the saved pause before any background service starts (registered as the first hosted service; their starts run one after
/// the other). Without it a service that checks <see cref="BackgroundPause.IsPaused"/> without loading it first ran once after a
/// start although an admin had paused the background work.
/// </summary>
public sealed class BackgroundPauseLoader(BackgroundPause pause) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => pause.LoadAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
