namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The steps of the two setup wizards and their order; the names are also in their addresses. The one for the server
/// (<c>Pages/Admin/Setup.razor</c>) leads to the one for a library (<c>Pages/Admin/SetupLibrary.razor</c>), which also adds every later library.
/// </summary>
public static class SetupSteps
{
    public const string Welcome = "welcome";
    public const string Workload = "workload";
    public const string Address = "address";
    public const string Safety = "safety";

    public const string Library = "library";
    public const string Files = "files";
    public const string Details = "details";
    public const string Finish = "finish";

    /// <summary>What concerns the whole server</summary>
    public static IReadOnlyList<string> ForServer { get; } = [Welcome, Workload, Address, Safety];

    /// <summary>What concerns one library</summary>
    public static IReadOnlyList<string> ForLibrary { get; } = [Library, Files, Details, Finish];

    /// <summary>The step named in an address; the first one when it is not a step of this wizard</summary>
    public static string Parse(IReadOnlyList<string> steps, string? step) => step is not null && steps.Contains(step) ? step : steps[0];

    /// <summary>The step after <paramref name="step"/>; null after the last one</summary>
    public static string? Next(IReadOnlyList<string> steps, string step) => steps.SkipWhile(other => other != step).Skip(1).FirstOrDefault();

    /// <summary>The step before <paramref name="step"/>; null before the first one</summary>
    public static string? Previous(IReadOnlyList<string> steps, string step) => steps.TakeWhile(other => other != step).LastOrDefault();

    /// <summary>The address of a step of the server's wizard</summary>
    public static string ServerLink(string step) => "admin/setup?step=" + step;

    /// <summary>The address of a step of the library's wizard</summary>
    /// <param name="step">The step</param>
    /// <param name="libraryId">The library made at the first step; null before that</param>
    /// <param name="first">It is the second part of a new server's setup</param>
    public static string LibraryLink(string step, string? libraryId, bool first) =>
        "admin/setup/library?step=" + step + (libraryId is null ? "" : "&library=" + Uri.EscapeDataString(libraryId)) + (first ? "&first=true" : "");

    /// <summary>The address to go on at with the setup of a new server that was left at <paramref name="step"/></summary>
    public static string Resume(string? step) =>
        step is not null && ForLibrary.Contains(step) ? LibraryLink(step, null, first: true) : ServerLink(Parse(ForServer, step));

    /// <summary>A name for a library from the last part of its folder ("/comics/Nederlands": "Nederlands"); empty for a drive or the root</summary>
    public static string NameOf(string folder)
    {
        var path = folder.Trim().TrimEnd('/', '\\');
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..].Trim();
        return name.EndsWith(':') ? "" : name;
    }
}
