using StripWolf.Server.Contracts.StripWolf;
using StripWolf.Formats.Identifiers;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// What the searches for a book's ISBN and barcode found, for admins: each answer has its own endpoint (<c>books/{id}/isbn-lookup</c>,
/// <c>admin/books/{id}/barcode</c>, <c>admin/books/{id}/ocr</c>), and <c>admin/books/{id}/overview</c> has them all. Only reads.
/// </summary>
internal static class BookIdentification
{
    /// <summary>The book's last ISBN lookup and what it filled from which catalogue; null when it was never looked up</summary>
    public static async Task<BookIsbnLookupDto?> IsbnLookupAsync(string bookId, HttpContext context)
    {
        var services = context.RequestServices;
        if (await services.GetRequiredService<IIsbnLookupRepository>().GetBookLookupAsync(bookId, context.RequestAborted) is not { } lookup)
        {
            return null;
        }
        var unavailable = lookup.Result is IsbnLookupResults.Partial or IsbnLookupResults.Failed
            ? await services.GetRequiredService<IsbnLookupService>().UnavailableAsync(lookup.Isbn, context.RequestAborted) : [];
        return new BookIsbnLookupDto(lookup.Isbn, lookup.Result, lookup.LookedUp,
            lookup.Fields.Select(f => new IsbnFilledFieldDto(f.Field, f.Sources)).ToList())
        {
            Unavailable = unavailable.Select(StripWolfEndpoints.UnavailableDto).ToList(),
        };
    }

    /// <summary>
    /// The barcode read by the barcode search, else its numbers read by the OCR (docs/ocr.md, "Finding UPCs"), and what its first digits
    /// say; null when neither found one
    /// </summary>
    public static async Task<BookBarcodeDto?> BarcodeAsync(BookFileInfo file, HttpContext context)
    {
        var services = context.RequestServices;
        var source = "BARCODE";
        if (await services.GetRequiredService<IBarcodeRepository>().GetFoundAsync(file.Id, context.RequestAborted) is not { } found)
        {
            if (await services.GetRequiredService<IOcrRepository>().GetAsync(file.Id, context.RequestAborted, file.FileSize, file.FileLastModified)
                is not { Code: { } code, CodePage: { } codePage })
            {
                return null;
            }
            found = (code, codePage);
            source = "OCR";
        }
        var main = found.Code.Split(' ')[0];
        var prefix = Gtin.Kind(main);
        return new BookBarcodeDto(found.Code, found.Page, prefix, prefix == "EAN" ? Gtin.Country(main) : null, source);
    }

    /// <summary>
    /// The book's stored OCR search and whether it can be read again (docs/ocr.md, "A book's search"); null when it was never searched and
    /// cannot be
    /// </summary>
    public static async Task<BookOcrDto?> OcrAsync(Book book, HttpContext context)
    {
        var services = context.RequestServices;
        var books = services.GetRequiredService<IBookRepository>();
        var ocr = services.GetRequiredService<IOcrRepository>();
        var barcodes = services.GetRequiredService<IBarcodeRepository>();
        var queue = services.GetRequiredService<TaskQueue>();
        var access = Http.ById(context.CurrentUser());
        var id = book.Id;
        var key = ReadBookIsbnTextTask.BookKey(id);
        var reading = queue.IsRunning(key) ? "RUNNING" : queue.IsQueued(key) ? "QUEUED" : null;
        var library = await services.GetRequiredService<ILibraryRepository>().GetAsync(book.LibraryId, LibraryAccess.All, context.RequestAborted);
        var canReadAgain = library is { Unavailable: false, ImportOcrIsbn: true } && services.GetRequiredService<ITextRecognition>().IsAvailable && !book.Metadata.IsbnLock
            && (book.Metadata.Isbn.Length == 0 || book.Metadata.IsbnSource == IsbnSources.Matched);
        if (await ocr.GetAsync(id, context.RequestAborted) is not { } state)
        {
            // not searched (yet, or its search was forgotten): still offer to read it, else the book page has no button for it
            return reading is null && !canReadAgain
                ? null
                : new BookOcrDto(null, null, 0, false, 0, 0, [], [], CanReadAgain: canReadAgain, Reading: reading);
        }
        var file = await books.GetFileInfoAsync(id, access, context.RequestAborted) ?? throw ServiceException.NotFound();
        // a book its barcode names (a UPC, a press code with its issue add-on) is not read again by a newer search
        var named = await barcodes.GetFoundAsync(id, context.RequestAborted) is { } barcode && Gtin.DuplicateKey(barcode.Code) is not null;
        var current = await ocr.GetAsync(id, context.RequestAborted, file.FileSize, file.FileLastModified) is not null
            && (state.ReaderVersion >= ImprintPages.Version || state.Result == OcrResults.Found || named
                // the versions before read the same pages of a book without a barcode the barcode search could not read, and that
                // ends with its back cover (IOcrRepository's list agrees)
                || (state.ReaderVersion >= ImprintPages.AddedPagesVersion - 1
                    && await barcodes.GetUnreadPageAsync(id, file.FileSize, file.FileLastModified, context.RequestAborted) is null
                    && (state.ReaderVersion == ImprintPages.AddedPagesVersion || await EndsWithBackCoverAsync(books, id, access, context.RequestAborted))));
        return new BookOcrDto(state.Result, state.ScannedDate, state.ReaderVersion, current, state.Pages, Math.Round(state.Seconds, 2),
            [.. state.ReadPages], [.. state.FailedPages], state.Isbn, state.Page, state.Line, canReadAgain, reading);
    }

    /// <summary>The book's last page is taken for its back cover: no page a scanner added follows it, as far as can be told</summary>
    private static async Task<bool> EndsWithBackCoverAsync(IBookRepository books, string id, LibraryAccess access, CancellationToken cancellationToken) =>
        await books.GetPageInfosAsync(id, access, cancellationToken) is { } pages
        && BookCovers.BackCoverCandidates(pages.ConvertAll(page => page.Shape)) is [var back] && back == pages.Count;
}
