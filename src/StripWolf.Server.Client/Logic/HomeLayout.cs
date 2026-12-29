namespace StripWolf.Server.Client.Logic;

/// <summary>The rows of the home page, in their default order. The names are stored in the browser: never rename one.</summary>
public enum HomeRow
{
    /// <summary>Books in progress, most recently read first</summary>
    KeepReading,

    /// <summary>The next unread book of each series the user has started ("on deck" in Komga)</summary>
    OnDeck,

    /// <summary>The books and series the user still wants to read</summary>
    WantToRead,

    /// <summary>The books added last</summary>
    RecentlyAddedBooks,

    /// <summary>The series added last</summary>
    RecentlyAddedSeries,

    /// <summary>The series changed last after they were added</summary>
    RecentlyUpdatedSeries,
}

/// <summary>What the rows have in common</summary>
public static class HomeRows
{
    /// <summary>One of the recently added and updated rows, which a user can mark as seen</summary>
    public static bool IsRecent(this HomeRow row) => row is HomeRow.RecentlyAddedBooks or HomeRow.RecentlyAddedSeries or HomeRow.RecentlyUpdatedSeries;
}

/// <summary>A row's place in a <see cref="HomeLayout"/></summary>
/// <param name="Row">The row</param>
/// <param name="Shown">Whether the home page shows it</param>
public sealed record HomeRowChoice(HomeRow Row, bool Shown);

/// <summary>Which rows a user's home page shows and in which order: always every <see cref="HomeRow"/> once, hidden ones keep their place</summary>
public sealed class HomeLayout
{
    private const char Hidden = '-';

    private HomeLayout(IReadOnlyList<HomeRowChoice> rows) => Rows = rows;

    /// <summary>Every row in its default order, until the user chooses</summary>
    public static HomeLayout Default { get; } = new([.. Enum.GetValues<HomeRow>().Select(row => new HomeRowChoice(row, true))]);

    /// <summary>Every row, in the user's order</summary>
    public IReadOnlyList<HomeRowChoice> Rows { get; }

    /// <summary>The rows the home page shows, in order</summary>
    public IEnumerable<HomeRow> Shown => Rows.Where(choice => choice.Shown).Select(choice => choice.Row);

    /// <summary>Nothing differs from <see cref="Default"/></summary>
    public bool IsDefault => Rows.SequenceEqual(Default.Rows);

    /// <summary>The layout with <paramref name="row"/> shown or hidden</summary>
    public HomeLayout With(HomeRow row, bool shown) => new([.. Rows.Select(choice => choice.Row == row ? choice with { Shown = shown } : choice)]);

    /// <summary>The layout with <paramref name="row"/> moved by <paramref name="offset"/> places (up when negative), at most to the ends</summary>
    public HomeLayout Moved(HomeRow row, int offset)
    {
        var rows = Rows.ToList();
        var from = rows.FindIndex(choice => choice.Row == row);
        var choice = rows[from];
        rows.RemoveAt(from);
        rows.Insert(Math.Clamp(from + offset, 0, rows.Count), choice);
        return new(rows);
    }

    /// <summary>The stored form: the row names in order, a hidden one with a leading minus (<c>OnDeck,-KeepReading,...</c>)</summary>
    public override string ToString() => string.Join(',', Rows.Select(choice => choice.Shown ? choice.Row.ToString() : Hidden + choice.Row.ToString()));

    /// <summary>
    /// Reads the stored form. Unknown and repeated names are left out, and rows it does not name (added by a newer version) are shown
    /// at the end, so any text gives a complete layout.
    /// </summary>
    public static HomeLayout Parse(string? stored)
    {
        var rows = new List<HomeRowChoice>();
        foreach (var part in (stored ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var name = part.TrimStart(Hidden);
            foreach (var row in Enum.GetValues<HomeRow>())
            {
                if (row.ToString() == name && rows.All(choice => choice.Row != row))
                {
                    rows.Add(new HomeRowChoice(row, part[0] != Hidden));
                }
            }
        }
        rows.AddRange(Default.Rows.Where(choice => rows.All(known => known.Row != choice.Row)).ToList());
        return new(rows);
    }
}
