namespace StripWolf.Helpers;

/// <summary>
/// The pages of one book for its search (<see cref="BarcodeSearch"/>, <see cref="TextSearch"/>), wherever they come from: the book's
/// file, or on a helper the server (docs/helpers.md). Used by one search at a time.
/// </summary>
public interface ISearchPages : IAsyncDisposable
{
    /// <summary>
    /// The page with this 1-based number; the caller disposes it. A drawn page (PDF) has its long edge at
    /// <paramref name="pdfLongEdge"/> pixels unless it is a JPEG of its own. Throws when the page cannot be read.
    /// </summary>
    Task<SearchPage> ReadAsync(int page, int pdfLongEdge, CancellationToken cancellationToken);
}

/// <summary>The pixels of a drawn page</summary>
public interface IDrawnPage : IDisposable
{
    /// <summary>Rows of BGR or BGRA/BGRx pixels without padding</summary>
    ReadOnlyMemory<byte> Pixels { get; }

    int Width { get; }

    int Height { get; }

    /// <summary>3 or 4</summary>
    int BytesPerPixel { get; }
}

/// <summary>A page of a search: its encoded image, or the pixels of a drawn page (exactly one of the two)</summary>
public sealed class SearchPage : IDisposable
{
    private readonly IDisposable _owned;

    /// <summary>An encoded image, positioned at its start</summary>
    public SearchPage(Stream encoded) => _owned = Encoded = encoded;

    /// <summary>A drawn page</summary>
    public SearchPage(IDrawnPage drawn) => _owned = Drawn = drawn;

    /// <summary>The encoded image (seekable), null for a drawn page</summary>
    public Stream? Encoded { get; }

    /// <summary>The drawn page, null for an encoded image</summary>
    public IDrawnPage? Drawn { get; }

    public void Dispose() => _owned.Dispose();
}
