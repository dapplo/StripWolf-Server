namespace StripWolf.Server.Client.Logic;

/// <summary>The steps of the setup wizard (<c>Pages/Admin/Setup.razor</c>) and their order; the names are also in its address</summary>
public static class SetupSteps
{
    public const string Welcome = "welcome";
    public const string Library = "library";
    public const string Files = "files";
    public const string Details = "details";
    public const string Workload = "workload";
    public const string Address = "address";
    public const string Safety = "safety";
    public const string People = "people";
    public const string Finish = "finish";

    private static readonly string[] All = [Welcome, Library, Files, Details, Workload, Address, Safety, People, Finish];

    /// <summary>The steps to go through: without a library there is nothing to say about its files and the details of its comics</summary>
    public static IReadOnlyList<string> For(bool hasLibraries) =>
        hasLibraries ? All : [.. All.Where(step => step is not (Files or Details))];

    /// <summary>The steps to count at <paramref name="step"/>: up to the library's step most people still add one, so its steps count already</summary>
    public static IReadOnlyList<string> Counted(string step, bool hasLibraries) => For(hasLibraries || step is Welcome or Library);

    /// <summary>The step named in the address or remembered by the server; one that is not there (yet) is the library's, an unknown one the first</summary>
    public static string Parse(string? step, bool hasLibraries) =>
        step is null || !All.Contains(step) ? Welcome : For(hasLibraries).Contains(step) ? step : Library;

    /// <summary>The step after <paramref name="step"/>; the last one stays</summary>
    public static string Next(string step, bool hasLibraries) => Move(step, hasLibraries, 1);

    /// <summary>The step before <paramref name="step"/>; the first one stays</summary>
    public static string Previous(string step, bool hasLibraries) => Move(step, hasLibraries, -1);

    /// <summary>A name for a library from the last part of its folder ("/comics/Nederlands": "Nederlands"); empty for a drive or the root</summary>
    public static string NameOf(string folder)
    {
        var path = folder.Trim().TrimEnd('/', '\\');
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..].Trim();
        return name.EndsWith(':') ? "" : name;
    }

    private static string Move(string step, bool hasLibraries, int by)
    {
        var steps = For(hasLibraries).ToList();
        return steps[Math.Clamp(steps.IndexOf(step) + by, 0, steps.Count - 1)];
    }
}
