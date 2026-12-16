namespace StripWolf.Formats.Images;

/// <summary>An 8-bit greyscale image (what barcode reading and OCR work on), row by row without padding (<see cref="Pixels"/> may be longer than Width × Height: a reused buffer)</summary>
public readonly record struct LuminanceImage(byte[] Pixels, int Width, int Height);
