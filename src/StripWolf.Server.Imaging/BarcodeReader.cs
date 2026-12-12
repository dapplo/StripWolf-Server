namespace StripWolf.Server.Imaging;

/// <summary>The <see cref="IBarcodeReader"/> port over <see cref="BackCoverBarcode"/> (ZXing)</summary>
public sealed class BarcodeReader : IBarcodeReader
{
    public int Version => BackCoverBarcode.Version;

    public int MinLongEdge => BackCoverBarcode.MinLongEdge;

    public BarcodeResult? Find(LuminanceImage image) => BackCoverBarcode.Find(image);

    public BarcodeResult? FindInPixels(ReadOnlySpan<byte> pixels, int width, int height, int bytesPerPixel) =>
        BackCoverBarcode.FindInPixels(pixels, width, height, bytesPerPixel);
}
