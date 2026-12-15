namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The selection of a page's series or books for bulk actions. Selection mode starts with the first selected item (a tick on a
/// card, a long press on a phone) or the page's "Select" button, and ends with <see cref="Exit"/>; while it is on, a tap on a card
/// selects it instead of opening it. Shift-click selects every item between the last clicked one and the clicked one, in the
/// page's order (<see cref="Order"/>).
/// </summary>
public sealed class Selection
{
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private readonly List<string> _ordered = [];

    /// <summary>The ids of the page's items in the order shown; used for shift-click ranges</summary>
    public Func<IReadOnlyList<string>> Order { get; set; } = () => [];

    /// <summary>True while selection mode is on (it may be on with nothing selected yet)</summary>
    public bool Active { get; private set; }

    /// <summary>The item a shift-click range starts from: the last item ticked or unticked by a plain click</summary>
    public string? Anchor { get; private set; }

    public int Count => _selected.Count;

    /// <summary>The selected ids in the order they were selected</summary>
    public IReadOnlyList<string> Ids => _ordered;

    /// <summary>Raised after every change, so the page and its cards render again</summary>
    public event Action? Changed;

    public bool IsSelected(string id) => _selected.Contains(id);

    /// <summary>Turns selection mode on with nothing selected</summary>
    public void Start()
    {
        if (!Active)
        {
            Active = true;
            Changed?.Invoke();
        }
    }

    /// <summary>The page's "Select" button: turns selection mode on, or leaves it</summary>
    public void ToggleMode()
    {
        if (Active)
        {
            Exit();
        }
        else
        {
            Start();
        }
    }

    /// <summary>A plain click or tap on an item's tick: selects or unselects it and makes it the start of the next range</summary>
    public void Toggle(string id)
    {
        Active = true;
        if (!_selected.Remove(id))
        {
            _selected.Add(id);
            _ordered.Add(id);
        }
        else
        {
            _ordered.Remove(id);
        }
        Anchor = id;
        Changed?.Invoke();
    }

    /// <summary>
    /// A shift-click: selects every item from <see cref="Anchor"/> to <paramref name="id"/> (both included). Without an anchor, or
    /// when the anchor is no longer shown, it is a plain <see cref="Toggle"/>.
    /// </summary>
    public void SelectRange(string id)
    {
        var order = Order();
        var from = Anchor is null ? -1 : IndexOf(order, Anchor);
        var to = IndexOf(order, id);
        if (from < 0 || to < 0)
        {
            Toggle(id);
            return;
        }
        Active = true;
        var (start, end) = from <= to ? (from, to) : (to, from);
        for (var i = start; i <= end; i++)
        {
            Add(order[i]);
        }
        Anchor = id;
        Changed?.Invoke();
    }

    /// <summary>Selects all of <paramref name="ids"/> in addition to what is selected</summary>
    public void SelectAll(IEnumerable<string> ids)
    {
        Active = true;
        foreach (var id in ids)
        {
            Add(id);
        }
        Changed?.Invoke();
    }

    /// <summary>Unselects everything and stays in selection mode</summary>
    public void Clear()
    {
        _selected.Clear();
        _ordered.Clear();
        Anchor = null;
        Changed?.Invoke();
    }

    /// <summary>Unselects everything and leaves selection mode</summary>
    public void Exit()
    {
        var was = Active || _selected.Count > 0;
        _selected.Clear();
        _ordered.Clear();
        Anchor = null;
        Active = false;
        if (was)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>The selected ids in parts of at most <paramref name="size"/>: a bulk request takes at most 1000 ids</summary>
    public IEnumerable<IReadOnlyList<string>> Chunks(int size = 500) => _ordered.Chunk(size).Select(chunk => (IReadOnlyList<string>)chunk);

    private void Add(string id)
    {
        if (_selected.Add(id))
        {
            _ordered.Add(id);
        }
    }

    private static int IndexOf(IReadOnlyList<string> order, string id)
    {
        for (var i = 0; i < order.Count; i++)
        {
            if (string.Equals(order[i], id, StringComparison.Ordinal))
            {
                return i;
            }
        }
        return -1;
    }
}
