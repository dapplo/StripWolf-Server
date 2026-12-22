namespace StripWolf.Helpers;

/// <summary>Port: what <see cref="BarcodeSearch"/> and <see cref="TextSearch"/> need of the program they run in. Used by several searches at the same time.</summary>
public interface ISearchTools
{
    /// <summary>The version of the barcode reader</summary>
    int BarcodeVersion { get; }

    /// <summary>The smallest long edge, in pixels, a page is decoded at for the barcode reader</summary>
    int BarcodeLongEdge { get; }

    /// <summary>The barcode of a decoded page, null when none could be read</summary>
    BarcodeResult? FindBarcode(LuminanceImage page);

    /// <summary>The barcode of a drawn page, null when none could be read</summary>
    BarcodeResult? FindBarcode(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel);

    /// <summary>
    /// Decodes an encoded image as 8-bit grey, upright, reduced by halves (1/2, 1/4, 1/8) as long as its longest edge stays at least
    /// <paramref name="minLongEdge"/> (a JPEG with the scaled IDCT, other formats with a box filter), and runs <paramref name="work"/>
    /// on it. Not on the caller's thread; the pixels are only valid inside <paramref name="work"/>.
    /// </summary>
    Task<T> ReadGreyAsync<T>(Stream encoded, int minLongEdge, Func<LuminanceImage, T> work, CancellationToken cancellationToken);

    /// <summary>Runs work that computes for a while, not on the caller's thread</summary>
    Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken);

    /// <summary>As <see cref="RunAsync{T}"/> for the text recognition of one page: a place to limit how many are read at the same time (about 150 MB each)</summary>
    Task<T> RecognizeAsync<T>(Func<T> work, CancellationToken cancellationToken);

    /// <summary>A line for whoever looks for a cause: one page could not be read, a request failed</summary>
    void LogDetail(string message);
}
