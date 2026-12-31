namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The tabs of the Libraries page. A tab holds one or more views (what used to be a page of its own each); the address names the view
/// (<c>admin/libraries?tab=duplicates</c>) and, when one library is chosen, that library (<c>&amp;library=</c>). The views are named like
/// the last part of the pages' earlier addresses, which still lead here (<c>Pages/Admin/LibraryPageMoved.razor</c>).
/// </summary>
public static class LibraryTabs
{
    /// <summary>The page's address without a tab: the overview</summary>
    public const string Page = "admin/libraries";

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

    /// <summary>The tabs in the order the page shows them</summary>
    public static IReadOnlyList<Tab> All { get; } =
    [
        new("overview", [Overview]),
        new("cleanup", [Ignored, Duplicates, RepeatedPages, Files]),
        new("series", [LooseBooks, MissingBooks]),
        new("conversions", [Conversions]),
        new("transfer", [Import, RemoteImport, Sync, RemoteServers]),
    ];

    /// <summary>The view named in the address, or the overview</summary>
    public static string Parse(string? view) =>
        All.SelectMany(tab => tab.Views).FirstOrDefault(known => string.Equals(known, view, StringComparison.OrdinalIgnoreCase)) ?? Overview;

    /// <summary>The tab that holds a view</summary>
    public static Tab Of(string view) => All.First(tab => tab.Views.Contains(view, StringComparer.Ordinal));

    /// <summary>The address of a view, for one library or ("") for all of them</summary>
    public static string Link(string view, string libraryId = "")
    {
        var tab = view == Overview ? "" : "tab=" + view;
        var library = libraryId.Length == 0 ? "" : "library=" + Uri.EscapeDataString(libraryId);
        var query = string.Join('&', new[] { tab, library }.Where(part => part.Length > 0));
        return query.Length == 0 ? Page : $"{Page}?{query}";
    }

    /// <summary>The address of the Missing books view for one series, where its books are ticked and retrieved</summary>
    public static string MissingBooksOf(string seriesId) => $"{Page}?tab={MissingBooks}&series={Uri.EscapeDataString(seriesId)}";

    /// <summary>Whether a view can show one library; the sync and the remote servers belong to no single one</summary>
    public static bool HasLibraries(string view) => view is not (Sync or RemoteServers);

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
}
