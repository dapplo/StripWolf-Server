namespace StripWolf.Helpers;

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
public sealed class HelperSearch(IHelperServer server, IHelperProgram program, TimeProvider clock)
{
    private readonly BarcodeSearch _barcodes = new(program);
    private readonly TextSearch _text = new(program);

    /// <summary>
    /// The result for the server and what was read; no result when the server could not be reached for a page (the book
    /// goes back). <paramref name="reader"/> is called when text is read, <paramref name="at"/> with
    /// every step.
    /// </summary>
    public async Task<(HelperResult? Result, HelperReading Reading)> SearchAsync(HelperConnection connection, HelperFolderMap folders, HelperBook book, HelperLibraryFacts facts,
        Func<Task<ITextReader>> reader, Func<int, byte[]> buffer, Action<HelperStep> at, CancellationToken cancellationToken)
    {
        var shapes = book.Pages.Select(page => page.Shape).ToList();
        var input = new TextSearchBook(book.Id, shapes, facts.Order, facts.MaxTextPages)
        {
            Kept = (book.Kept ?? []).ToDictionary(page => page.Page, page => new OcrPageText(page.Page, page.Version, page.Lines)),
            UnreadBarcodePage = book.UnreadBarcodePage,
            HasBarcode = book.HasBarcode,
            Known = facts.Known,
        };
        var file = folders.Find(book.File)?.FullName;
        var converted = book.Converted is { } cbz ? folders.Find(cbz)?.FullName : null;
        // when the server has a CBZ that is quicker to read, but not in a folder of this computer, its pages come from the server
        var local = converted is not null || (file is not null && book.Converted is null)
            // the pages of both searches: a file that can only be read from its start is read once for them
            ? program.Open(book, file, converted, [.. (book.Barcode ? BarcodeSearch.Pages(shapes) : []).Concat(book.Text ? TextSearch.Pages(input) : []).Distinct()])
            : null;
        // every single page of a file that can only be read from its start would cost the server as much as the whole search
        var canAskServer = !book.IsSequential || book.Converted is not null;
        if (local is null && !canAskServer)
        {
            return (new HelperResult(book.Id, Unreadable: true), HelperReading.None);
        }
        var step = HelperStep.Barcode;
        await using var pages = new HelperPages(server, connection, book.Id, local, canAskServer, clock, program, reading => at(reading ? HelperStep.Reading : step));
        BarcodeScan? barcode = null;
        if (book.Barcode)
        {
            barcode = await _barcodes.SearchAsync(book.Id, shapes, pages, cancellationToken);
            input = input with { UnreadBarcodePage = barcode.UnreadPage, HasBarcode = barcode.Code is not null };
        }
        OcrScan? read = null;
        if (book.Text && barcode?.Code is null && !pages.ServerLost && !pages.Unreadable)
        {
            at(step = HelperStep.Text);
            read = await _text.SearchAsync(await reader(), input, pages, buffer, cancellationToken);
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
                : new HelperResult(book.Id, barcode is null ? null : new BarcodeValue(_barcodes.Version, barcode.Result, barcode.Code, barcode.Page), barcode?.UnreadPage,
                    read is null ? null : OcrValue.Of(ImprintPages.Version, read)),
            pages.Reading);
    }
}
