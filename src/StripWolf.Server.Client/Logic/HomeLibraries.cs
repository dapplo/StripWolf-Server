namespace StripWolf.Server.Client.Logic;

/// <summary>
/// Which libraries a user's home page shows. The hidden ones are remembered, not the shown ones, so a library added later shows up
/// until the user hides it. When every library there is now is hidden (the shown ones were deleted), all of them are shown.
/// </summary>
public sealed class HomeLibraries
{
    private readonly HashSet<string> _hidden;

    private HomeLibraries(IEnumerable<string> hidden) => _hidden = new(hidden, StringComparer.Ordinal);

    /// <summary>Every library, until the user chooses</summary>
    public static HomeLibraries All { get; } = new([]);

    /// <summary>The ids of <paramref name="libraries"/> (all the user may see) that the home page shows</summary>
    public IReadOnlyList<string> Shown(IReadOnlyCollection<string> libraries)
    {
        var shown = libraries.Where(id => !_hidden.Contains(id)).ToList();
        return shown.Count > 0 ? shown : [.. libraries];
    }

    /// <summary>The ids to narrow a request to; empty when the home page shows every library</summary>
    public IReadOnlyList<string> Filter(IReadOnlyCollection<string> libraries)
    {
        var shown = Shown(libraries);
        return shown.Count < libraries.Count ? shown : [];
    }

    /// <summary>With one library shown or hidden; the last one shown stays</summary>
    public HomeLibraries With(string library, bool show, IReadOnlyCollection<string> libraries)
    {
        var shown = Shown(libraries).Where(id => id != library).ToList();
        if (show)
        {
            shown.Add(library);
        }
        return shown.Count > 0 ? Showing(shown, libraries) : this;
    }

    /// <summary>Of <paramref name="libraries"/> only this one</summary>
    public HomeLibraries Only(string library, IReadOnlyCollection<string> libraries) => Showing([library], libraries);

    // a hidden library that is not there now (no longer shared with the user) stays hidden for when it comes back
    private HomeLibraries Showing(List<string> shown, IReadOnlyCollection<string> libraries) =>
        new(_hidden.Except(libraries).Concat(libraries.Except(shown)));

    /// <summary>The stored form: the ids of the hidden libraries, separated by commas</summary>
    public override string ToString() => string.Join(',', _hidden.Order(StringComparer.Ordinal));

    /// <summary>Reads the stored form</summary>
    public static HomeLibraries Parse(string? stored) =>
        new((stored ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}
