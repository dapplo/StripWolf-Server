using System.Buffers.Binary;

namespace StripWolf.Server.Core.Formats;

/// <summary>A detected book format with its Komga media type.</summary>
/// <param name="Format">The container format.</param>
/// <param name="MediaType">Komga's media type string (for RAR with <c>; version=4</c> or <c>; version=5</c>).</param>
public readonly record struct DetectedBookFormat(BookFormat Format, string MediaType);

/// <summary>
/// Recognizes book files by their first bytes (magic numbers), like Komga's content detection; the extension is ignored.
/// (The one case where the extension matters, a ".epub" that is a plain ZIP, is decided by <c>BookAnalyzer</c>, as in Komga.)
/// Ported from StripWolf's <c>ComicConstants.DetectComicExtension</c>.
/// </summary>
public static class BookFormatDetector
{
    /// <summary>How many bytes from the start of a file the detection looks at.</summary>
    public const int HeaderSize = 1024;

    private static ReadOnlySpan<byte> RarMagic => "Rar!\x1A\x07"u8;
    private static ReadOnlySpan<byte> SevenZipMagic => [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    private static ReadOnlySpan<byte> ZipLocalHeader => "PK\x03\x04"u8;
    private static ReadOnlySpan<byte> ZipEmptyArchive => "PK\x05\x06"u8;
    private static ReadOnlySpan<byte> ZipSpanned => "PK\x07\x08"u8;
    private static ReadOnlySpan<byte> PdfMagic => "%PDF-"u8;
    private static ReadOnlySpan<byte> EpubMimetypeName => "mimetype"u8;
    private static ReadOnlySpan<byte> EpubMimetype => "application/epub+zip"u8;

    /// <summary>Detects the format of a file from its first <see cref="HeaderSize"/> bytes.</summary>
    /// <returns>The format, or null when the content is not a supported book format.</returns>
    public static DetectedBookFormat? Detect(string path)
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        int length;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1))
        {
            length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        }

        return Detect(header[..length]);
    }

    /// <summary>Detects the format from the first bytes of a file.</summary>
    /// <param name="header">The first bytes of the file (<see cref="HeaderSize"/> is enough).</param>
    /// <returns>The format, or null when the content is not a supported book format.</returns>
    public static DetectedBookFormat? Detect(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(RarMagic) && header.Length >= 7)
        {
            // RAR 1.5-4.x: "Rar!\x1A\x07\x00", RAR 5: "Rar!\x1A\x07\x01\x00"
            int? version = header[6] switch
            {
                0x00 => 4,
                0x01 when header.Length >= 8 && header[7] == 0x00 => 5,
                _ => null,
            };
            return new DetectedBookFormat(BookFormat.Cbr, BookFormats.GetMediaType(BookFormat.Cbr, version));
        }

        if (header.StartsWith(SevenZipMagic))
        {
            return Create(BookFormat.Cb7);
        }

        if (header.StartsWith(ZipLocalHeader))
        {
            return Create(IsEpubHeader(header) ? BookFormat.Epub : BookFormat.Cbz);
        }

        if (header.StartsWith(ZipEmptyArchive) || header.StartsWith(ZipSpanned))
        {
            return Create(BookFormat.Cbz);
        }

        // Before the PDF check, which looks for its magic anywhere in the first kilobyte
        if (IsAcbfHeader(header))
        {
            return Create(BookFormat.Acbf);
        }

        // A PDF may have a few bytes of garbage before the header; readers accept it within the first 1024 bytes
        if (header[..Math.Min(header.Length, HeaderSize)].IndexOf(PdfMagic) >= 0)
        {
            return Create(BookFormat.Pdf);
        }

        if (header.Length >= 262 && header[257..262].SequenceEqual("ustar"u8))
        {
            return Create(BookFormat.Cbt);
        }

        // Pre-POSIX (v7) TAR has no magic (SharpCompress writes it): accept a first header block whose checksum is valid
        if (IsValidTarHeader(header))
        {
            return Create(BookFormat.Cbt);
        }

        return null;
    }

    private static DetectedBookFormat Create(BookFormat format) => new(format, BookFormats.GetMediaType(format));

    /// <summary>
    /// An EPUB starts with a stored (uncompressed) entry named "mimetype" containing "application/epub+zip"
    /// (OCF container spec), which can be read straight from the first local file header.
    /// </summary>
    private static bool IsEpubHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 30)
        {
            return false;
        }

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]);
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
        var dataStart = 30 + nameLength + extraLength;
        if (nameLength != EpubMimetypeName.Length || header.Length < dataStart + EpubMimetype.Length)
        {
            return false;
        }

        return header.Slice(30, nameLength).SequenceEqual(EpubMimetypeName) && header[dataStart..].StartsWith(EpubMimetype);
    }

    /// <summary>
    /// A standalone ACBF document: an XML document whose first element is <c>ACBF</c> (optionally after a byte order mark, the XML
    /// declaration, processing instructions such as a stylesheet, comments and whitespace) within the header.
    /// </summary>
    internal static bool IsAcbfHeader(ReadOnlySpan<byte> header)
    {
        string text;
        if (header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            text = System.Text.Encoding.Unicode.GetString(header[2..(header.Length & ~1)]);
        }
        else if (header.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            text = System.Text.Encoding.BigEndianUnicode.GetString(header[2..(header.Length & ~1)]);
        }
        else
        {
            // ASCII is enough: everything before the root element is ASCII in practice, and the root's name is
            text = System.Text.Encoding.Latin1.GetString(header.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? header[3..] : header);
        }

        var position = 0;
        while (position < text.Length)
        {
            if (char.IsWhiteSpace(text[position]))
            {
                position++;
                continue;
            }
            if (text[position] != '<')
            {
                return false;
            }
            var rest = text.AsSpan(position);
            if (rest.StartsWith("<?", StringComparison.Ordinal) || rest.StartsWith("<!--", StringComparison.Ordinal))
            {
                var end = rest.StartsWith("<?", StringComparison.Ordinal) ? rest.IndexOf("?>", StringComparison.Ordinal) : rest.IndexOf("-->", StringComparison.Ordinal);
                if (end < 0)
                {
                    return false;
                }
                position += end + (rest[1] == '?' ? 2 : 3);
                continue;
            }
            // the first element: <ACBF followed by whitespace, '>' or '/' (a prefixed <x:ACBF is accepted too)
            var name = rest[1..];
            var colon = name.IndexOfAny(':', ' ', '>');
            if (colon >= 0 && name[colon] == ':')
            {
                name = name[(colon + 1)..];
            }
            return name.Length > 4 && name.StartsWith("ACBF", StringComparison.Ordinal) && (char.IsWhiteSpace(name[4]) || name[4] is '>' or '/');
        }
        return false;
    }

    /// <summary>Validates the checksum of a TAR header block (bytes 148-155, computed with the checksum field as spaces).</summary>
    private static bool IsValidTarHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 512 || header[0] == 0)
        {
            return false;
        }

        long stored = 0;
        var digits = 0;
        foreach (var b in header.Slice(148, 8))
        {
            if (b is >= (byte)'0' and <= (byte)'7')
            {
                stored = (stored * 8) + (b - '0');
                digits++;
            }
            else if (b is 0 or (byte)' ' && digits > 0)
            {
                break;
            }
            else if (b != ' ')
            {
                return false;
            }
        }

        if (digits == 0)
        {
            return false;
        }

        long sum = 0;
        for (var i = 0; i < 512; i++)
        {
            sum += i is >= 148 and < 156 ? ' ' : header[i];
        }

        return sum == stored;
    }
}
