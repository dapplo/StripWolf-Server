namespace StripWolf.Server.Application.Threading;

/// <summary>Who waits for a <see cref="PriorityGate"/> slot</summary>
public enum WorkPriority
{
    /// <summary>A request someone waits for (a reader's page, a page thumbnail, a cover made on request)</summary>
    Interactive,

    /// <summary>Work nobody waits for right now (a scan's covers, conversions)</summary>
    Background,
}

/// <summary>
/// A semaphore with two classes of callers: background work may hold at most <see cref="BackgroundSlots"/> slots, interactive work
/// may also take the <see cref="ReservedSlots"/> extra ones, and waiting interactive callers always get the next free slot before
/// waiting background callers. So a request never queues behind background work: there is a free slot, or it is next. Waiters are
/// served first come, first served within their class; cancelling a wait removes it.
/// </summary>
public sealed class PriorityGate
{
    private readonly object _lock = new();
    private readonly LinkedList<Waiter> _interactive = new();
    private readonly LinkedList<Waiter> _background = new();
    private int _running;
    private int _runningBackground;

    /// <summary>Creates the gate</summary>
    /// <param name="backgroundSlots">Slots background work may use (at least 1)</param>
    /// <param name="reservedSlots">Further slots only interactive work may use</param>
    public PriorityGate(int backgroundSlots, int reservedSlots = 1)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(backgroundSlots, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(reservedSlots);
        _backgroundSlots = () => backgroundSlots;
        ReservedSlots = reservedSlots;
    }

    /// <summary>Creates a gate whose background slots may change while it is used</summary>
    /// <param name="backgroundSlots">
    /// Slots background work may use now (less than 1 counts as 1), asked whenever a caller arrives or a slot is given back; it is
    /// called inside the gate's lock, so it must not wait. More slots are used from the next arrival or release on, fewer once the
    /// work that holds them is done.
    /// </param>
    /// <param name="reservedSlots">Further slots only interactive work may use</param>
    public PriorityGate(Func<int> backgroundSlots, int reservedSlots = 1)
    {
        ArgumentNullException.ThrowIfNull(backgroundSlots);
        ArgumentOutOfRangeException.ThrowIfNegative(reservedSlots);
        _backgroundSlots = backgroundSlots;
        ReservedSlots = reservedSlots;
    }

    private readonly Func<int> _backgroundSlots;

    /// <summary>Slots background work may use</summary>
    public int BackgroundSlots => Math.Max(1, _backgroundSlots());

    /// <summary>Slots only interactive work may use</summary>
    public int ReservedSlots { get; }

    /// <summary>Slots in use now</summary>
    public int Running
    {
        get
        {
            lock (_lock)
            {
                return _running;
            }
        }
    }

    /// <summary>Callers waiting now (both classes)</summary>
    public int Waiting
    {
        get
        {
            lock (_lock)
            {
                return _interactive.Count + _background.Count;
            }
        }
    }

    /// <summary>Waits for a slot; dispose the result to give it back</summary>
    public ValueTask<Slot> EnterAsync(WorkPriority priority, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var background = priority == WorkPriority.Background;
        Waiter waiter;
        lock (_lock)
        {
            if (CanRun(background, queued: false))
            {
                Take(background);
                return ValueTask.FromResult(new Slot(this, background));
            }
            waiter = new Waiter(background);
            waiter.Node = (background ? _background : _interactive).AddLast(waiter);
        }
        if (cancellationToken.CanBeCanceled)
        {
            waiter.Registration = cancellationToken.UnsafeRegister(static (state, token) => ((PriorityGate)((object[])state!)[0]).Cancel((Waiter)((object[])state!)[1], token),
                new object[] { this, waiter });
        }
        return WaitAsync(waiter);
    }

    private async ValueTask<Slot> WaitAsync(Waiter waiter)
    {
        try
        {
            await waiter.Completion.Task.ConfigureAwait(false);
        }
        finally
        {
            await waiter.Registration.DisposeAsync().ConfigureAwait(false);
        }
        return new Slot(this, waiter.Background);
    }

    private bool CanRun(bool background, bool queued)
    {
        var backgroundSlots = BackgroundSlots;
        if (_running >= backgroundSlots + ReservedSlots)
        {
            return false;
        }
        if (!background)
        {
            // a new interactive caller does not overtake interactive callers that wait already
            return queued || _interactive.Count == 0;
        }
        return _runningBackground < backgroundSlots && _interactive.Count == 0 && (queued || _background.Count == 0);
    }

    private void Take(bool background)
    {
        _running++;
        if (background)
        {
            _runningBackground++;
        }
    }

    private void Release(bool background)
    {
        List<Waiter>? granted = null;
        lock (_lock)
        {
            _running--;
            if (background)
            {
                _runningBackground--;
            }
            while (_interactive.First is { } first && CanRun(false, queued: true))
            {
                _interactive.RemoveFirst();
                first.Value.Node = null;
                Take(false);
                (granted ??= []).Add(first.Value);
            }
            while (_background.First is { } first && CanRun(true, queued: true))
            {
                _background.RemoveFirst();
                first.Value.Node = null;
                Take(true);
                (granted ??= []).Add(first.Value);
            }
        }
        if (granted is not null)
        {
            foreach (var waiter in granted)
            {
                waiter.Completion.TrySetResult();
            }
        }
    }

    private void Cancel(Waiter waiter, CancellationToken token)
    {
        lock (_lock)
        {
            if (waiter.Node is null)
            {
                // granted already: the caller gets the slot and gives it back
                return;
            }
            (waiter.Background ? _background : _interactive).Remove(waiter.Node);
            waiter.Node = null;
        }
        waiter.Completion.TrySetCanceled(token);
    }

    private sealed class Waiter(bool background)
    {
        public readonly bool Background = background;
        public readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Waiter>? Node;
        public CancellationTokenRegistration Registration;
    }

    /// <summary>A held slot; dispose it once to give it back</summary>
    public sealed class Slot : IDisposable
    {
        private PriorityGate? _gate;
        private readonly bool _background;

        internal Slot(PriorityGate gate, bool background)
        {
            _gate = gate;
            _background = background;
        }

        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release(_background);
    }
}
