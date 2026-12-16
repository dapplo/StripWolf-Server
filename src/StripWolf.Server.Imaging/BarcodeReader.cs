namespace StripWolf.Server.Imaging;

/// <summary>The <see cref="IBarcodeReader"/> port over <see cref="ComicBarcodes"/> (ZXing)</summary>
public sealed class BarcodeReader : IBarcodeReader
{
    public int Version => ComicBarcodes.Version;

    public int MinLongEdge => ComicBarcodes.MinLongEdge;

    public BarcodeResult? Find(LuminanceImage image) => ComicBarcodes.Find(image);

    public BarcodeResult? FindInPixels(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel) =>
        ComicBarcodes.FindInPixels(pixels, width, height, bytesPerPixel);
}
