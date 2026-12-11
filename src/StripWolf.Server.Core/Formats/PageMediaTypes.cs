using SixLabors.ImageSharp;
using StripWolf.Server.Core.Images;

namespace StripWolf.Server.Core.Formats;

/// <summary>Image formats of book pages: extensions, media types and content sniffing.</summary>
public static class PageMediaTypes
{
    /// <summary>The page image extensions (lower case, with the dot) and their media types.</summary>
    public static IReadOnlyDictionary<string, string> ByExtension { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".tiff"] = "image/tiff",
        [".tif"] = "image/tiff",
        [".avif"] = "image/avif",
        [".jxl"] = "image/jxl",
    };

    /// <summary>The page image extensions.</summary>
    public static IReadOnlyCollection<string> ImageExtensions => (IReadOnlyCollection<string>)ByExtension.Keys;

    /// <summary>True when the (entry) name has a supported page image extension.</summary>
    public static bool IsImageFileName(string name) => ByExtension.ContainsKey(Path.GetExtension(name));

    /// <summary>The media type for the extension of a name, or null.</summary>
    public static string? FromFileName(string name) => ByExtension.GetValueOrDefault(Path.GetExtension(name));

    /// <summary>How many leading bytes <see cref="Sniff"/> needs at most.</summary>
    public const int SniffHeaderSize = 64;

    /// <summary>
    /// Detects the image media type from the first bytes: ImageSharp's format detectors (JPEG, PNG, GIF, WebP, BMP, TIFF, ...)
    /// plus AVIF and JPEG XL, which ImageSharp cannot decode but browsers can show.
    /// </summary>
    /// <returns>The media type, or null when the bytes are not a known image format.</returns>
    public static string? Sniff(ReadOnlySpan<byte> header)
    {
        if (header.IsEmpty)
        {
            return null;
        }

        // JPEG XL: a bare codestream (FF 0A) or the ISO BMFF container signature
        if (header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0x0A]) ||
            header.StartsWith((ReadOnlySpan<byte>)[0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A]))
        {
            return "image/jxl";
        }

        if (IsAvif(header))
        {
            return "image/avif";
        }

        // The usual page formats by their signature (what ImageSharp's detectors check), without asking ImageSharp
        if (Common(header) is { } common)
        {
            return common;
        }

        // The rest (TGA, PBM, ICO, ...) and content that is no image: ImageSharp's detectors, which throw for "unknown" (only reached
        // for exotic formats and for entries that are not images at all)
        try
        {
            return Image.DetectFormat(ImageSharpConfigurations.DetectionOptions, header).DefaultMimeType;
        }
        catch (UnknownImageFormatException)
        {
            return null;
        }
    }

    private static string? Common(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return "image/jpeg";
        }
        if (header.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return "image/png";
        }
        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }
        if (header.Length >= 12 && header.StartsWith("RIFF"u8) && header.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }
        if (header.StartsWith("II*\0"u8) || header.StartsWith("MM\0*"u8))
        {
            return "image/tiff";
        }
        if (header.StartsWith("BM"u8) || header.StartsWith("BA"u8))
        {
            return "image/bmp";
        }
        if (header.StartsWith("qoif"u8))
        {
            return "image/qoi";
        }
        return null;
    }

    /// <summary>An ISO BMFF "ftyp" box whose major or a compatible brand is "avif" or "avis".</summary>
    private static bool IsAvif(ReadOnlySpan<byte> header)
    {
        if (header.Length < 16 || !header[4..8].SequenceEqual("ftyp"u8))
        {
            return false;
        }

        var boxSize = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
        var end = Math.Min(header.Length, boxSize < 16 ? 16 : boxSize);
        for (var offset = 8; offset + 4 <= end; offset += 4)
        {
            if (offset == 12)
            {
                continue; // minor version
            }

            var brand = header.Slice(offset, 4);
            if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8))
            {
                return true;
            }
        }

        return false;
    }
}
