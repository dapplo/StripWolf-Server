using StripWolf.Server.Application.Barcodes;

namespace StripWolf.Server.Application.Helpers;

/// <summary>A library's <see cref="HelperLibrary"/> as the text search uses it</summary>
public sealed class HelperLibraryFacts(HelperLibrary library)
{
    public ImprintPageOrder Order { get; } = ImprintPageOrder.From(library.Finds.Select(find => (find.Page, find.PageCount, find.Count)));

    /// <summary>Codes found here are added: the next issues of their series can be completed from them</summary>
    public KnownUpcs Known { get; } = new(library.KnownUpcs);

    public int MaxTextPages { get; } = Math.Max(1, library.MaxTextPages);

    /// <summary>Facts about a library the server sent none for (a book without a text search)</summary>
    public static HelperLibraryFacts None { get; } = new(new HelperLibrary("", [], [], 1, 0));
}

/// <summary>What a helper does with a book</summary>
public enum HelperStep
{
    /// <summary>Waits for a page: reads it and unpacks or draws it</summary>
    Reading,

    /// <summary>Looks for a barcode</summary>
    Barcode,

    /// <summary>Reads the text</summary>
    Text,
}

/// <summary>Searches one book on a helper: for its barcode, and its text when that found no code, with every page read once</summary>
public sealed class HelperSearch(IHelperServer server, BarcodeSearch barcodes, TextSearch text, SearchPageFiles files, ArchiveCache archives, TimeProvider clock,
    ILogger<HelperSearch> logger)
{
    /// <summary>
    /// The result for the server and what was read; no result when the server could not be reached for a page (the book
    /// goes back). <paramref name="reader"/> is called when text is read, <paramref name="at"/> with
    /// every step.
    /// </summary>
    public async Task<(HelperResult? Result, HelperReading Reading)> SearchAsync(HelperConnection connection, HelperFolderMap folders, HelperBook book, HelperLibraryFacts facts,
        Func<Task<ITextReader>> reader, Func<int, byte[]> buffer, Action<HelperStep> at, CancellationToken cancellationToken)
    {
        var info = new BookFileInfo(book.Id, "", book.LibraryId, "", book.File.Path, book.File.Size, book.File.Modified, "", "READY", book.MediaType, book.Pages.Length,
            false, Solid: book.Solid);
        var sequential = ConversionService.IsSequential(info);
        var file = folders.Find(book.File);
        var converted = book.Converted is { } cbz ? folders.Find(cbz) : null;
        // the server has a CBZ that is quicker to read, but not in a folder of this computer: its pages come from the server
        var here = converted is not null || (file is not null && book.Converted is null);
        if (sequential && !here && book.Converted is null)
        {
            // every single page would cost the server as much as the whole search
            return (new HelperResult(book.Id, Unreadable: true), HelperReading.None);
        }
        var input = new TextSearchBook(book.Id, book.Pages, facts.Order, facts.MaxTextPages)
        {
            Kept = (book.Kept ?? []).ToDictionary(page => page.Page, page => new OcrPageText(page.Page, page.Version, page.Lines)),
            UnreadBarcodePage = book.UnreadBarcodePage,
            HasBarcode = book.HasBarcode,
            Known = facts.Known,
        };
        // a place of its own in the archive cache while the book is searched (several are at the same time)
        using var place = archives.ReserveForBackgroundWork();
        ISearchPages? local = null;
        if (here)
        {
            var path = file?.FullName ?? converted!.FullName;
            var readable = new ReadableBook(info with { Url = path, ConvertedFile = converted?.FullName }, path);
            // the pages of both searches: a file that can only be read from its start is read once for them
            local = files.Open(readable, [.. (book.Barcode ? BarcodeSearch.Pages(book.Pages) : []).Concat(book.Text ? TextSearch.Pages(input) : []).DistinctBy(page => page.Number)]);
        }
        try
        {
            var step = HelperStep.Barcode;
            await using var pages = new HelperPages(server, connection, book.Id, local, canAskServer: !sequential || book.Converted is not null, clock, logger,
                reading => at(reading ? HelperStep.Reading : step));
            BarcodeScan? barcode = null;
            if (book.Barcode)
            {
                barcode = await barcodes.SearchAsync(book.Id, book.Pages, pages, cancellationToken);
                input = input with { UnreadBarcodePage = barcode.UnreadPage, HasBarcode = barcode.Code is not null };
            }
            OcrScan? read = null;
            if (book.Text && barcode?.Code is null && !pages.ServerLost && !pages.Unreadable)
            {
                at(step = HelperStep.Text);
                read = await text.SearchAsync(await reader(), input, pages, buffer, cancellationToken);
                if (read.Code is { Length: > 13 } code)
                {
                    facts.Known.Add(code[..13]);
                }
            }
            if (pages.ServerLost)
            {
                return (null, pages.Reading);
            }
            return (pages.Unreadable
                    ? new HelperResult(book.Id, Unreadable: true)
                    : new HelperResult(book.Id, barcode is null ? null : new BarcodeValue(barcodes.Version, barcode.Result, barcode.Code, barcode.Page), barcode?.UnreadPage,
                        read is null ? null : OcrValue.Of(ImprintPages.Version, read)),
                pages.Reading);
        }
        finally
        {
            foreach (var used in new[] { file, converted })
            {
                if (used is not null)
                {
                    archives.ReleaseAfterBackgroundWork(used.FullName);
                }
            }
        }
    }
}
