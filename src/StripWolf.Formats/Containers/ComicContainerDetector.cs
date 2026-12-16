using System.Buffers.Binary;

namespace StripWolf.Formats.Containers;

/// <summary>The container format of a comic file, as its content says (not its extension).</summary>
public enum ComicContainer
{
    /// <summary>ZIP archive (.cbz, .zip).</summary>
    Zip,

    /// <summary>RAR archive (.cbr, .rar).</summary>
    Rar,

    /// <summary>7-Zip archive (.cb7, .7z).</summary>
    SevenZip,

    /// <summary>TAR archive (.cbt, .tar), with or without the ustar magic.</summary>
    Tar,

    /// <summary>PDF document.</summary>
    Pdf,

    /// <summary>EPUB: a ZIP archive whose first entry is the stored <c>mimetype</c> <c>application/epub+zip</c>.</summary>
    Epub,

    /// <summary>A standalone ACBF document: XML with the page images embedded as base64.</summary>
    Acbf,
}

/// <summary>What <see cref="ComicContainerDetector"/> found.</summary>
/// <param name="Container">The container format.</param>
/// <param name="RarVersion">For <see cref="ComicContainer.Rar"/>: 4 (RAR 1.5 to 4.x) or 5, null when the signature is neither.</param>
public readonly record struct DetectedContainer(ComicContainer Container, int? RarVersion = null);

/// <summary>
/// Detects the container format of a comic file from its first bytes, so a .cbr that is really a ZIP (common) is read as a ZIP.
/// The server and the app use it before choosing an archive reader.
/// </summary>
public static class ComicContainerDetector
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

    /// <summary>Detects the container of a file from its first <see cref="HeaderSize"/> bytes.</summary>
    /// <returns>The container, or null when the content is no supported comic format.</returns>
    public static DetectedContainer? Detect(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
        return Detect(stream);
    }

    /// <summary>
    /// Detects the container from the next <see cref="HeaderSize"/> bytes of a stream. A seekable stream is put back where it was,
    /// so it can be handed to an archive reader afterwards.
    /// </summary>
    /// <returns>The container, or null when the content is no supported comic format.</returns>
    public static DetectedContainer? Detect(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var start = stream.CanSeek ? stream.Position : 0;
        Span<byte> header = stackalloc byte[HeaderSize];
        var length = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (stream.CanSeek)
        {
            stream.Position = start;
        }

        return Detect(header[..length]);
    }

    /// <summary>Detects the container from the first bytes of a file.</summary>
    /// <param name="header">The first bytes of the file (<see cref="HeaderSize"/> is enough).</param>
    /// <returns>The container, or null when the content is no supported comic format.</returns>
    public static DetectedContainer? Detect(ReadOnlySpan<byte> header)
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
            return new DetectedContainer(ComicContainer.Rar, version);
        }

        if (header.StartsWith(SevenZipMagic))
        {
            return new DetectedContainer(ComicContainer.SevenZip);
        }

        if (header.StartsWith(ZipLocalHeader))
        {
            return new DetectedContainer(IsEpubHeader(header) ? ComicContainer.Epub : ComicContainer.Zip);
        }

        if (header.StartsWith(ZipEmptyArchive) || header.StartsWith(ZipSpanned))
        {
            return new DetectedContainer(ComicContainer.Zip);
        }

        // Before the PDF check, which looks for its magic anywhere in the first kilobyte
        if (IsAcbfHeader(header))
        {
            return new DetectedContainer(ComicContainer.Acbf);
        }

        // A PDF may have a few bytes of garbage before the header; readers accept it within the first 1024 bytes
        if (header[..Math.Min(header.Length, HeaderSize)].IndexOf(PdfMagic) >= 0)
        {
            return new DetectedContainer(ComicContainer.Pdf);
        }

        if (header.Length >= 262 && header[257..262].SequenceEqual("ustar"u8))
        {
            return new DetectedContainer(ComicContainer.Tar);
        }

        // Pre-POSIX (v7) TAR has no magic (SharpCompress writes it): accept a first header block whose checksum is valid
        if (IsValidTarHeader(header))
        {
            return new DetectedContainer(ComicContainer.Tar);
        }

        return null;
    }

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
    public static bool IsAcbfHeader(ReadOnlySpan<byte> header)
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
