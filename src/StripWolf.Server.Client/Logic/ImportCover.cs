using StripWolf.Server.Client.Services;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Client.Logic;

/// <summary>Which cover the Import page shows for a file</summary>
public static class ImportCover
{
    /// <summary>
    /// The cover URL, null for none (an empty box). A placed file shows its book's cover, as the library shows it: the server no
    /// longer makes import covers of a placed file (it left the import folder, and a converted PDF or solid archive has none). A file
    /// still in the import folder shows its first page, which the server makes of comic archives and of a converted CBZ, not of a PDF
    /// or an ACBF file. A discarded file shows none.
    /// </summary>
    public static string? Url(ImportItemDto item) => item.State switch
    {
        ImportStates.Placed => item.BookId is { } bookId ? ApiClient.ImportedBookCoverUrl(bookId, item.PlacedDate ?? item.LastModifiedDate) : null,
        ImportStates.Discarded => null,
        _ => (item.Converted || item.Format is not ("PDF" or "ACBF")) && item.Pages > 0 ? ApiClient.ImportCoverUrl(item.Id, item.LastModifiedDate) : null,
    };
}
