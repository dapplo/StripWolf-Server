namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The views of the library administration and their addresses. What concerns one library is on that library's own page
/// (<c>admin/libraries/{id}?tab=duplicates</c>, <c>Pages/Admin/LibraryAdmin.razor</c>), in tabs that hold one or more views; what
/// belongs to no single library (the list of them, the sync, the remote servers) is on the Libraries page
/// (<c>admin/libraries?tab=sync</c>, <c>Pages/Admin/Libraries.razor</c>). The views are named like the last part of the addresses they
/// had as pages of their own, which still lead here (<c>Pages/Admin/LibraryPageMoved.razor</c>).
/// </summary>
public static class LibraryTabs
{
    /// <summary>The address of the Libraries page; a library's own page is below it</summary>
    public const string Page = "admin/libraries";

    /// <summary>The list of libraries on the Libraries page, and the library itself on its own page</summary>
    public const string Overview = "overview";
    public const string Ignored = "ignored";
    public const string Duplicates = "duplicates";
    public const string RepeatedPages = "repeated-pages";
    public const string Files = "files";
    public const string LooseBooks = "loose-books";
    public const string MissingBooks = "missing-books";
    public const string Conversions = "conversions";
    public const string Import = "import";
    public const string RemoteImport = "remote-import";
    public const string Sync = "sync";
    public const string RemoteServers = "remote-servers";

    /// <summary>A tab and its views, in the order the page shows them</summary>
    public sealed record Tab(string Key, IReadOnlyList<string> Views);

    /// <summary>The tabs of a library's page, in the order it shows them</summary>
    public static IReadOnlyList<Tab> OfLibrary { get; } =
    [
        new("overview", [Overview]),
        new("cleanup", [Ignored, Duplicates, RepeatedPages, Files]),
        new("series", [LooseBooks, MissingBooks]),
        new("conversions", [Conversions]),
        new("import", [Import, RemoteImport]),
    ];

    /// <summary>The views of the Libraries page, each a tab: what belongs to no single library</summary>
    public static IReadOnlyList<string> OfServer { get; } = [Overview, Sync, RemoteServers];

    /// <summary>The view named in the address, or the overview</summary>
    public static string Parse(string? view) =>
        OfLibrary.SelectMany(tab => tab.Views).Concat(OfServer).FirstOrDefault(known => string.Equals(known, view, StringComparison.OrdinalIgnoreCase)) ?? Overview;

    /// <summary>The tab of a library's page that holds a view; the overview for a view of the Libraries page</summary>
    public static Tab Of(string view) => OfLibrary.FirstOrDefault(tab => tab.Views.Contains(view, StringComparer.Ordinal)) ?? OfLibrary[0];

    /// <summary>
    /// The address of a view: on the page of the library, or on the Libraries page for a view that belongs to no single one. Without
    /// a library ("") the Libraries page asks which one is meant. <paramref name="seriesId"/>: the series the Missing books view opens at.
    /// </summary>
    public static string Link(string view, string libraryId = "", string? seriesId = null)
    {
        var page = libraryId.Length == 0 || view is Sync or RemoteServers ? Page : $"{Page}/{Uri.EscapeDataString(libraryId)}";
        var series = view == MissingBooks && !string.IsNullOrEmpty(seriesId) ? "&series=" + Uri.EscapeDataString(seriesId) : "";
        return view == Overview ? page : $"{page}?tab={view}{series}";
    }

    /// <summary>The address of the Missing books view for one series, where its books are ticked and retrieved</summary>
    public static string MissingBooksOf(string seriesId, string libraryId) => Link(MissingBooks, libraryId, seriesId);

    /// <summary>How many things wait for an admin in a view (0 for a view that never asks for anything, and while the counts are loading)</summary>
    public static int Attention(string view, LibraryAttentionDto? counts) => counts is null ? 0 : view switch
    {
        Ignored => counts.Ignored,
        Duplicates => counts.Duplicates,
        RepeatedPages => counts.RepeatedPages,
        Files => counts.Files,
        LooseBooks => counts.LooseBooks,
        MissingBooks => counts.MissingBooks,
        Conversions => counts.Conversions,
        Import => counts.Imports,
        RemoteImport => counts.RemoteImports,
        Sync => counts.Sync,
        _ => 0,
    };

    /// <summary>How many things wait for an admin in all views of a tab</summary>
    public static int Attention(Tab tab, LibraryAttentionDto? counts) => tab.Views.Sum(view => Attention(view, counts));

    /// <summary>The views of a library where something waits for an admin, with how much, in the order of the tabs</summary>
    public static IReadOnlyList<(string View, int Count)> Waiting(LibraryAttentionDto? counts) =>
        [.. OfLibrary.SelectMany(tab => tab.Views).Select(view => (view, Attention(view, counts))).Where(entry => entry.Item2 > 0)];
}
