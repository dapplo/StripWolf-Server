using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// What the signed-in user may do, decided exactly like the server's authorization policies (<c>Composition.Policies</c> and
/// <c>UploadService.MayUpload/MayReplace</c>), so the UI never offers an action the server answers with 403. As in Komga,
/// <c>ADMIN</c> does not imply <c>FILE_DOWNLOAD</c> or <c>PAGE_STREAMING</c>; it does imply StripWolf's <c>UPLOAD</c> and
/// <c>BOOK_REPLACE</c>.
/// </summary>
public static class Capabilities
{
    /// <summary>Administration: libraries, users, tasks, metadata edits, collections and read lists, posters, ignored files, conversions</summary>
    public static bool IsAdmin(IReadOnlyCollection<string>? roles) => Has(roles, UserRoles.Admin);

    /// <summary><c>GET books/{id}/file</c>, the CBZ download and <c>POST .../conversion</c>: FILE_DOWNLOAD only</summary>
    public static bool CanDownload(IReadOnlyCollection<string>? roles) => Has(roles, UserRoles.FileDownload);

    /// <summary><c>GET books/{id}/pages/{n}</c>, so the browser reader: PAGE_STREAMING only</summary>
    public static bool CanStreamPages(IReadOnlyCollection<string>? roles) => Has(roles, UserRoles.PageStreaming);

    /// <summary>Uploads and deleting one's own uploads: UPLOAD or ADMIN</summary>
    public static bool HasUploadRole(IReadOnlyCollection<string>? roles) => Has(roles, UserRoles.Upload) || IsAdmin(roles);

    /// <summary>An upload that replaces a book: ADMIN, or UPLOAD together with BOOK_REPLACE</summary>
    public static bool CanReplaceBooks(IReadOnlyCollection<string>? roles) =>
        IsAdmin(roles) || (Has(roles, UserRoles.Upload) && Has(roles, UserRoles.BookReplace));

    /// <summary>The panel editor (<c>PUT books/{id}/panels/{number}</c>): ADMIN or PANEL_EDIT</summary>
    public static bool CanEditPanels(IReadOnlyCollection<string>? roles) => IsAdmin(roles) || Has(roles, UserRoles.PanelEdit);

    private static bool Has(IReadOnlyCollection<string>? roles, string role) => roles?.Contains(role) == true;
}
