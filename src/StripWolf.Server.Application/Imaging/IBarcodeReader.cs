namespace StripWolf.Server.Application.Imaging;

/// <summary>Port to the barcode search on back covers (EAN-13 ISBNs); implemented by the Imaging adapter</summary>
public interface IBarcodeReader
{
    /// <summary>Raised when the search finds more than before; stored results of older versions are searched again</summary>
    int Version { get; }

    /// <summary>The smallest long edge, in pixels, a page is decoded at for the search</summary>
    int MinLongEdge { get; }

    BarcodeResult? Find(LuminanceImage image);

    BarcodeResult? FindInPixels(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel);
}
