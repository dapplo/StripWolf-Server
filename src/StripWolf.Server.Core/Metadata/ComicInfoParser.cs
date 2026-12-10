using System.Globalization;
using System.Text;
using System.Xml;

namespace StripWolf.Server.Core.Metadata;

/// <summary>
/// Reads ComicInfo.xml with a hand-written <see cref="XmlReader"/> loop (Native AOT safe, no XmlSerializer).
/// The input is untrusted: DTDs are prohibited (no entity expansion, no external entities), no resolver is used and the
/// document size is bounded. Ported from StripWolf's <c>ComicInfoXmlService.Read</c>.
/// </summary>
public static class ComicInfoParser
{
    /// <summary>Default maximum size of a ComicInfo.xml in bytes (a Pages list of a thousand pages is ~100 KB).</summary>
    public const int DefaultMaxBytes = 2 * 1024 * 1024;

    /// <summary>Upper bound of the number of Page elements kept.</summary>
    public const int MaxPages = 20_000;

    /// <summary>Longer <c>Page</c> attribute values (Type, Bookmark, Key) are cut to this many characters.</summary>
    public const int MaxAttributeLength = 256;

    /// <summary>The file name of ComicInfo, compared ignoring case.</summary>
    public const string FileName = "ComicInfo.xml";

    /// <summary>True when the (entry) name's last segment is ComicInfo.xml, ignoring case; any folder depth.</summary>
    public static bool IsComicInfoFileName(string name)
    {
        var lastSeparator = name.AsSpan().LastIndexOfAny('/', '\\');
        return name.AsSpan(lastSeparator + 1).Equals(FileName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Parses ComicInfo.xml from a stream (read to its end, at most <paramref name="maxBytes"/>).
    /// </summary>
    /// <returns>The metadata, or null when the document is too large, not well-formed, contains a DTD or has no ComicInfo root.</returns>
    public static ComicInfo? Parse(Stream stream, int maxBytes = DefaultMaxBytes)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return Parse(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
    }

    /// <summary>Parses ComicInfo.xml from bytes.</summary>
    /// <returns>The metadata, or null when the document is not well-formed, contains a DTD or has no ComicInfo root.</returns>
    public static ComicInfo? Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            return ParseText(Decode(data));
        }
        catch (Exception exception) when (exception is XmlException or ArgumentException or DecoderFallbackException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Decodes the bytes to text ourselves: with invariant globalization only Unicode encodings and Latin-1 are available, and
    /// ComicInfo files declaring windows-1252 or iso-8859-1 are common. The XmlReader then reads from a TextReader, which
    /// ignores the encoding declaration.
    /// </summary>
    private static string Decode(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(data[3..]);
        }

        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(data[2..]);
        }

        if (data.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode.GetString(data[2..]);
        }

        // Without a BOM: UTF-8 unless the declaration names a single-byte encoding; invalid UTF-8 falls back to Latin-1
        var declared = GetDeclaredEncoding(data);
        if (declared is not null && !declared.StartsWith("utf", StringComparison.OrdinalIgnoreCase))
        {
            return Encoding.Latin1.GetString(data);
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(data);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(data);
        }
    }

    private static string? GetDeclaredEncoding(ReadOnlySpan<byte> data)
    {
        if (!data.StartsWith("<?xml"u8))
        {
            return null;
        }

        var end = data.IndexOf("?>"u8);
        if (end < 0)
        {
            return null;
        }

        var declaration = Encoding.ASCII.GetString(data[..end]);
        var index = declaration.IndexOf("encoding", StringComparison.Ordinal);
        if (index < 0)
        {
            return null;
        }

        var quoteStart = declaration.IndexOfAny(['"', '\''], index);
        if (quoteStart < 0)
        {
            return null;
        }

        var quoteEnd = declaration.IndexOf(declaration[quoteStart], quoteStart + 1);
        return quoteEnd < 0 ? null : declaration[(quoteStart + 1)..quoteEnd].Trim();
    }

    private static ComicInfo? ParseText(string text)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = DefaultMaxBytes * 2L,
            IgnoreWhitespace = true,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CloseInput = true,
        };

        using var reader = XmlReader.Create(new StringReader(text), settings);
        if (!reader.ReadToFollowing("ComicInfo"))
        {
            return null;
        }

        var info = new ComicInfo();
        if (reader.IsEmptyElement)
        {
            return info;
        }

        var rootDepth = reader.Depth;
        reader.Read();
        while (!reader.EOF && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == rootDepth))
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }

            switch (reader.LocalName)
            {
                case "Title": info.Title = ReadText(reader); break;
                case "Series": info.Series = ReadText(reader); break;
                case "Number": info.Number = ReadText(reader); break;
                case "Count": info.Count = ReadInt(reader); break;
                case "Volume": info.Volume = ReadInt(reader); break;
                case "AlternateSeries": info.AlternateSeries = ReadText(reader); break;
                case "AlternateNumber": info.AlternateNumber = ReadText(reader); break;
                case "AlternateCount": info.AlternateCount = ReadInt(reader); break;
                case "Summary": info.Summary = ReadText(reader); break;
                case "Notes": info.Notes = ReadText(reader); break;
                case "Year": info.Year = ReadInt(reader); break;
                case "Month": info.Month = ReadInt(reader); break;
                case "Day": info.Day = ReadInt(reader); break;
                case "Writer": info.Writer = ReadText(reader); break;
                case "Penciller": info.Penciller = ReadText(reader); break;
                case "Inker": info.Inker = ReadText(reader); break;
                case "Colorist": info.Colorist = ReadText(reader); break;
                case "Letterer": info.Letterer = ReadText(reader); break;
                case "CoverArtist": info.CoverArtist = ReadText(reader); break;
                case "Editor": info.Editor = ReadText(reader); break;
                case "Translator": info.Translator = ReadText(reader); break;
                case "Publisher": info.Publisher = ReadText(reader); break;
                case "Imprint": info.Imprint = ReadText(reader); break;
                case "Genre": info.Genre = ReadText(reader); break;
                case "Tags": info.Tags = ReadText(reader); break;
                case "Web": info.Web = ReadText(reader); break;
                case "PageCount": info.PageCount = ReadInt(reader); break;
                case "LanguageISO": info.LanguageISO = ReadText(reader); break;
                case "Format": info.Format = ReadText(reader); break;
                case "BlackAndWhite": info.BlackAndWhite = ParseYesNo(ReadText(reader)); break;
                case "Manga": info.Manga = ParseManga(ReadText(reader)); break;
                case "PageProgressionDirection": info.PageProgressionDirection = ReadText(reader); break;
                case "Characters": info.Characters = ReadText(reader); break;
                case "Teams": info.Teams = ReadText(reader); break;
                case "Locations": info.Locations = ReadText(reader); break;
                case "ScanInformation": info.ScanInformation = ReadText(reader); break;
                case "StoryArc": info.StoryArc = ReadText(reader); break;
                case "StoryArcNumber": info.StoryArcNumber = ReadText(reader); break;
                case "SeriesGroup": info.SeriesGroup = ReadText(reader); break;
                case "AgeRating": info.AgeRating = ReadText(reader); break;
                case "CommunityRating": info.CommunityRating = ReadDecimal(reader); break;
                case "GTIN": info.GTIN = ReadText(reader); break;
                case "MainCharacterOrTeam": info.MainCharacterOrTeam = ReadText(reader); break;
                case "Review": info.Review = ReadText(reader); break;
                case "Pages": ReadPages(reader, info.Pages); break;
                default:
                    // Unknown element: skip it with its children
                    reader.Skip();
                    break;
            }
        }

        return info;
    }

    /// <summary>
    /// Reads the text of the current element and moves past its end tag. Unlike ReadElementContentAsString it tolerates
    /// child markup (e.g. unescaped HTML in a Summary) and keeps the text of child elements. Empty text gives null.
    /// </summary>
    private static string? ReadText(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return null;
        }

        var depth = reader.Depth;
        var text = new StringBuilder();
        reader.Read();
        while (!reader.EOF && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                text.Append(reader.Value);
            }

            reader.Read();
        }

        reader.Read();
        var value = text.ToString().Trim();
        return value.Length == 0 ? null : value;
    }

    private static int? ReadInt(XmlReader reader) =>
        int.TryParse(ReadText(reader), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static decimal? ReadDecimal(XmlReader reader) =>
        decimal.TryParse(ReadText(reader), NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static YesNo? ParseYesNo(string? value) => value?.ToLowerInvariant() switch
    {
        "yes" or "true" => YesNo.Yes,
        "no" or "false" => YesNo.No,
        "unknown" => YesNo.Unknown,
        _ => null,
    };

    private static Manga? ParseManga(string? value) => value?.ToLowerInvariant() switch
    {
        "yes" or "true" => Manga.Yes,
        "no" or "false" => Manga.No,
        "yesandrighttoleft" => Manga.YesAndRightToLeft,
        "unknown" => Manga.Unknown,
        _ => null,
    };

    private static void ReadPages(XmlReader reader, List<ComicInfoPage> pages)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return;
        }

        var depth = reader.Depth;
        reader.Read();
        while (!reader.EOF && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Page" && reader.Depth == depth + 1 && pages.Count < MaxPages)
            {
                var page = new ComicInfoPage
                {
                    Image = ParseAttributeInt(reader.GetAttribute("Image")),
                    Type = NullIfEmpty(reader.GetAttribute("Type")),
                    DoublePage = reader.GetAttribute("DoublePage")?.Trim().ToLowerInvariant() is "yes" or "true",
                    ImageWidth = ParseAttributeInt(reader.GetAttribute("ImageWidth")),
                    ImageHeight = ParseAttributeInt(reader.GetAttribute("ImageHeight")),
                    ImageSize = long.TryParse(reader.GetAttribute("ImageSize"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) ? size : null,
                    Bookmark = NullIfEmpty(reader.GetAttribute("Bookmark")),
                    Key = NullIfEmpty(reader.GetAttribute("Key")),
                };
                pages.Add(page);
            }

            if (reader.NodeType == XmlNodeType.Element && reader.Depth > depth)
            {
                reader.Skip();
            }
            else
            {
                reader.Read();
            }
        }

        reader.Read();
    }

    private static int? ParseAttributeInt(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : null;

    private static string? NullIfEmpty(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length <= MaxAttributeLength)
        {
            return trimmed;
        }

        // never split a surrogate pair
        var length = char.IsHighSurrogate(trimmed[MaxAttributeLength - 1]) ? MaxAttributeLength - 1 : MaxAttributeLength;
        return trimmed[..length].TrimEnd();
    }
}
