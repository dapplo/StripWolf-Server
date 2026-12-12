using StripWolf.Server.Domain.Metadata;

namespace StripWolf.Server.Application.Imaging;

/// <summary>An 8-bit greyscale image, row by row without padding (<see cref="Pixels"/> may be longer than Width × Height: a reused buffer)</summary>
public readonly record struct LuminanceImage(byte[] Pixels, int Width, int Height);


/// <summary>An EAN-13 found on a page: <see cref="Code"/> its 13 digits, <see cref="Isbn"/> the same when it is an ISBN (978/979)</summary>
public sealed record BarcodeResult(string Code, string? Isbn);
