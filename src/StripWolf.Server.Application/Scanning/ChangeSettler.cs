namespace StripWolf.Server.Application.Scanning;

/// <summary>What a <see cref="ChangeSettler"/> hands over: the paths that settled, or a full scan of the library</summary>
public sealed record SettledChanges(bool FullScan, IReadOnlyList<string> Paths);

/// <summary>
/// Collects the changed paths of one watched library and decides when they have settled (<see cref="LibraryWatcher"/>). Pure logic
/// with explicit times, not thread-safe (the watcher locks).
/// <para>
/// A path is ready when nothing changed for <see cref="Settle"/>, neither the path itself, nor anything below it (a folder being
/// copied or moved in), nor anything in the same folder (the incremental scan lists that folder), nor a folder above it that
/// changed itself (a folder still being moved in). So a copy, move or rename in progress is not imported half-way; folders where
/// nothing happens settle on their own while another folder is still busy. A path that keeps changing is processed anyway after
/// <see cref="MaxWait"/> from its first change (a file written for hours must show up some time; a later change re-analyzes it).
/// </para>
/// <para>
/// Bounded: at most <see cref="MaxPending"/> paths; one more switches to a full scan of the library, which settles when nothing at
/// all changed for <see cref="Settle"/> (also what an event buffer overflow does, see <see cref="Overflow"/>). Nothing is kept per
/// path beyond the pending set, and it is empty again once handed over.
/// </para>
/// </summary>
public sealed class ChangeSettler(TimeSpan settle, int maxPending = ChangeSettler.DefaultMaxPending, TimeSpan? maxWait = null)
{
    /// <summary>Pending paths of one library before it falls back to a full scan</summary>
    public const int DefaultMaxPending = 4096;

    /// <summary>The default of <see cref="MaxWait"/></summary>
    public static readonly TimeSpan DefaultMaxWait = TimeSpan.FromHours(1);

    private readonly Dictionary<string, Entry> _pending = new(StringComparer.Ordinal);
    private bool _full;
    private DateTimeOffset _fullFirst;
    private DateTimeOffset _fullLast;

    public TimeSpan Settle { get; } = settle;

    public int MaxPending { get; } = Math.Max(1, maxPending);

    public TimeSpan MaxWait { get; } = maxWait ?? DefaultMaxWait;

    /// <summary>Nothing is pending</summary>
    public bool IsEmpty => !_full && _pending.Count == 0;

    /// <summary>Pending paths (0 while a full scan is pending)</summary>
    public int Count => _pending.Count;

    /// <summary>A full scan is pending (overflow)</summary>
    public bool FullScanPending => _full;

    /// <summary>
    /// A path changed (created, written, deleted, or either name of a rename); the caller filtered temporary and excluded paths.
    /// Returns false when this switched the library to a full scan (the pending set was full).
    /// </summary>
    public bool Record(string path, DateTimeOffset now)
    {
        if (_full)
        {
            Touch(now);
            return true;
        }
        if (_pending.TryGetValue(path, out var entry))
        {
            entry.Last = now;
            return true;
        }
        if (_pending.Count >= MaxPending)
        {
            Overflow(now);
            return false;
        }
        _pending.Add(path, new Entry(now));
        return true;
    }

    /// <summary>Events were lost (watcher buffer overflow, too many paths): the library needs a full scan once it is quiet</summary>
    public void Overflow(DateTimeOffset now)
    {
        if (!_full)
        {
            _full = true;
            _fullFirst = now;
            foreach (var entry in _pending.Values)
            {
                if (entry.First < _fullFirst)
                {
                    _fullFirst = entry.First;
                }
            }
            _pending.Clear();
            _pending.TrimExcess();
        }
        Touch(now);
    }

    /// <summary>
    /// When <see cref="Ready"/> can return something new at the earliest (the next settle or max-wait deadline of a busy path), null
    /// when nothing is pending. A path that settled but waits for a busy one becomes ready with the busy one (or at its max wait), so
    /// after <see cref="Take"/> this never lies in the past while a folder is busy: no timer spins. A settled path with nothing busy
    /// is due now: the timer may have checked a moment before it settled (timers fire a little early against the wall clock).
    /// </summary>
    public DateTimeOffset? NextDue(DateTimeOffset now)
    {
        if (_full)
        {
            return Min(_fullLast + Settle, _fullFirst + MaxWait);
        }
        DateTimeOffset? busyDue = null;
        DateTimeOffset? settledDue = null;
        foreach (var entry in _pending.Values)
        {
            if (IsSettled(entry, now))
            {
                settledDue = settledDue is { } s ? Min(s, entry.First + MaxWait) : entry.First + MaxWait;
            }
            else
            {
                var deadline = Min(entry.Last + Settle, entry.First + MaxWait);
                busyDue = busyDue is { } b ? Min(b, deadline) : deadline;
            }
        }
        if (settledDue is not null && busyDue is null)
        {
            return now;
        }
        var due = busyDue is { } busy ? settledDue is { } settled ? Min(busy, settled) : busy : settledDue;
        return due is { } value && value < now ? now : due;
    }

    /// <summary>
    /// The paths that settled at <paramref name="now"/> (see the class), without taking them; a pending full scan is ready when the
    /// whole library was quiet for <see cref="Settle"/>. Empty when nothing is ready.
    /// </summary>
    public SettledChanges Ready(DateTimeOffset now)
    {
        if (_full)
        {
            return _fullLast + Settle <= now || _fullFirst + MaxWait <= now ? new SettledChanges(true, []) : new SettledChanges(false, []);
        }
        if (_pending.Count == 0)
        {
            return new SettledChanges(false, []);
        }
        HashSet<string>? busy = null;
        HashSet<string>? busyFolders = null;
        HashSet<string>? busyAncestors = null;
        foreach (var (path, entry) in _pending)
        {
            if (!IsSettled(entry, now))
            {
                (busy ??= new HashSet<string>(StringComparer.Ordinal)).Add(path);
                busyFolders ??= new HashSet<string>(StringComparer.Ordinal);
                busyAncestors ??= new HashSet<string>(StringComparer.Ordinal);
                var parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent))
                {
                    busyFolders.Add(parent);
                }
                for (; !string.IsNullOrEmpty(parent) && busyAncestors.Add(parent); parent = Path.GetDirectoryName(parent))
                {
                }
            }
        }
        var ready = new List<string>();
        foreach (var (path, entry) in _pending)
        {
            if (busy is not null && busy.Contains(path))
            {
                continue;
            }
            if (busy is not null && entry.First + MaxWait > now && Blocked(path, busy, busyFolders!, busyAncestors!))
            {
                continue;
            }
            ready.Add(path);
        }
        ready.Sort(StringComparer.Ordinal);
        return new SettledChanges(false, ready);
    }

    /// <summary>
    /// Takes what <see cref="Ready"/> returned once the caller checked the files (size and time stable, readable): the
    /// <paramref name="taken"/> paths leave the set unless they changed again after <paramref name="checkedAt"/>; the
    /// <paramref name="unstable"/> ones count as changed at <paramref name="now"/>, so they wait another settle period. A full scan
    /// (<paramref name="fullScan"/>) clears everything.
    /// </summary>
    public void Complete(bool fullScan, IEnumerable<string> taken, IEnumerable<string> unstable, DateTimeOffset checkedAt, DateTimeOffset now)
    {
        if (fullScan)
        {
            if (_full && _fullLast <= checkedAt)
            {
                _full = false;
            }
            return;
        }
        foreach (var path in taken)
        {
            if (_pending.TryGetValue(path, out var entry) && entry.Last <= checkedAt)
            {
                _pending.Remove(path);
            }
        }
        foreach (var path in unstable)
        {
            if (_pending.TryGetValue(path, out var entry))
            {
                entry.Last = now;
            }
        }
        if (_pending.Count == 0)
        {
            // give the memory of a large batch back
            _pending.TrimExcess();
        }
    }

    /// <summary>
    /// <see cref="Ready"/> and <see cref="Complete"/> in one step: <paramref name="isStable"/> checks each ready path (true: take it).
    /// </summary>
    public SettledChanges Take(DateTimeOffset now, Func<string, bool>? isStable = null)
    {
        var ready = Ready(now);
        if (ready.FullScan)
        {
            Complete(true, [], [], now, now);
            return ready;
        }
        var taken = new List<string>();
        var unstable = new List<string>();
        foreach (var path in ready.Paths)
        {
            (isStable is null || isStable(path) ? taken : unstable).Add(path);
        }
        Complete(false, taken, unstable, now, now);
        return new SettledChanges(false, taken);
    }

    /// <summary>Forgets everything (the library is scanned in full anyway, or no longer watched)</summary>
    public void Clear()
    {
        _full = false;
        _pending.Clear();
        _pending.TrimExcess();
    }

    private bool IsSettled(Entry entry, DateTimeOffset now) => entry.Last + Settle <= now || entry.First + MaxWait <= now;

    /// <summary>
    /// A settled path waits while a busy path is in the same folder, below it, or is a folder above it (still moving in)
    /// </summary>
    private static bool Blocked(string path, HashSet<string> busy, HashSet<string> busyFolders, HashSet<string> busyAncestors)
    {
        // something below it is busy
        if (busyAncestors.Contains(path))
        {
            return true;
        }
        var parent = Path.GetDirectoryName(path);
        // something in the same folder is busy
        if (!string.IsNullOrEmpty(parent) && busyFolders.Contains(parent))
        {
            return true;
        }
        // a folder above it is busy itself
        for (var ancestor = parent; !string.IsNullOrEmpty(ancestor); ancestor = Path.GetDirectoryName(ancestor))
        {
            if (busy.Contains(ancestor))
            {
                return true;
            }
        }
        return false;
    }

    private void Touch(DateTimeOffset now)
    {
        if (now > _fullLast)
        {
            _fullLast = now;
        }
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private sealed class Entry(DateTimeOffset first)
    {
        public DateTimeOffset First { get; } = first;

        public DateTimeOffset Last { get; set; } = first;
    }
}
