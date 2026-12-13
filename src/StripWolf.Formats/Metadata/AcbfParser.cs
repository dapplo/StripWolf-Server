using System.Text;
using System.Xml;

namespace StripWolf.Formats.Metadata;

/// <summary>
/// Reads ACBF (Advanced Comic Book Format) documents with a hand-written <see cref="XmlReader"/> loop (Native AOT safe, no
/// XmlSerializer, no DOM: a standalone .acbf with embedded images can be hundreds of megabytes). Elements are matched by local name,
/// so ACBF 1.0, 1.1 and 1.2 (different namespaces) are all read. The input is untrusted: DTDs are prohibited (no entity expansion,
/// no external entities), no resolver is used, texts are cut and lists bounded. See docs/acbf.md.
/// </summary>
public static class AcbfParser
{
    /// <summary>Largest ACBF document inside an archive that is read (text layers of many languages make them bigger than ComicInfo).</summary>
    public const int DefaultMaxBytes = ComicInfoLimits.AcbfDefaultMaxBytes;

    /// <summary>Texts are cut to this many characters.</summary>
    public const int MaxTextLength = 10_000;

    /// <summary>At most this many entries are kept per list (authors, genres, characters, titles, ...).</summary>
    public const int MaxListEntries = 500;

    /// <summary>At most this many pages are kept.</summary>
    public const int MaxPages = 20_000;

    /// <summary>At most this many frames are kept per page (<see cref="AcbfPage.FrameCount"/> still counts them all).</summary>
    public const int MaxFramesPerPage = 1_000;

    /// <summary>The file extension of ACBF documents.</summary>
    public const string Extension = ".acbf";

    /// <summary>True when the (entry) name ends with .acbf, ignoring case.</summary>
    public static bool IsAcbfFileName(string name) => name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses an ACBF document from a stream (read to its end, at most <paramref name="maxBytes"/>; embedded images are skipped).</summary>
    /// <returns>The document, or null when it is too large, not well-formed, contains a DTD or has no ACBF root.</returns>
    public static AcbfDocument? Parse(Stream stream, int maxBytes = DefaultMaxBytes)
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
        buffer.Position = 0;
        return Parse(buffer);
    }

    /// <summary>Parses an ACBF document from bytes; null when it is not a well-formed ACBF document.</summary>
    public static AcbfDocument? Parse(ReadOnlySpan<byte> data) => Parse(new MemoryStream(data.ToArray()));

    private static AcbfDocument? Parse(MemoryStream stream)
    {
        try
        {
            using var reader = XmlReader.Create(stream, CreateSettings());
            return Read(reader, binary: null);
        }
        catch (Exception exception) when (exception is XmlException or InvalidDataException or ArgumentException or DecoderFallbackException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Settings for untrusted ACBF: no DTD, no resolver, no limit on the document size (the caller bounds the input).</summary>
    public static XmlReaderSettings CreateSettings() => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
        CloseInput = true,
    };

    /// <summary>
    /// Reads the document from a fresh reader. Each <c>data/binary</c> element (an embedded file) is handed to <paramref name="binary"/>,
    /// positioned on its start tag; it must consume the element (e.g. <see cref="XmlReader.Skip"/>). Null skips them.
    /// </summary>
    /// <exception cref="InvalidDataException">The root element is not ACBF.</exception>
    /// <exception cref="XmlException">The document is not well-formed or contains a DTD.</exception>
    public static AcbfDocument Read(XmlReader reader, Action<XmlReader>? binary)
    {
        reader.MoveToContent();
        if (reader.NodeType != XmlNodeType.Element || !reader.LocalName.Equals("ACBF", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The document is not ACBF.");
        }

        var document = new AcbfDocument();
        Children(reader, child =>
        {
            switch (child.LocalName)
            {
                case "meta-data":
                    Children(child, section =>
                    {
                        switch (section.LocalName)
                        {
                            case "book-info": ReadBookInfo(section, document); break;
                            case "publish-info": ReadPublishInfo(section, document); break;
                            default: section.Skip(); break;
                        }
                    });
                    break;
                case "body":
                    Children(child, page =>
                    {
                        if (page.LocalName != "page")
                        {
                            page.Skip();
                        }
                        else if (ReadPage(page, isCover: false) is { } read && document.Pages.Count < MaxPages)
                        {
                            document.Pages.Add(read);
                        }
                    });
                    break;
                case "data" when binary is not null:
                    Children(child, entry =>
                    {
                        if (entry.LocalName == "binary")
                        {
                            binary(entry);
                        }
                        else
                        {
                            entry.Skip();
                        }
                    });
                    break;
                default:
                    child.Skip();
                    break;
            }
        });
        return document;
    }

    private static void ReadBookInfo(XmlReader reader, AcbfDocument document)
    {
        AcbfPage? cover = null;
        Children(reader, element =>
        {
            switch (element.LocalName)
            {
                case "author":
                    var activity = Attribute(element, "activity");
                    if (ReadAuthorName(element) is { } name && document.Authors.Count < MaxListEntries)
                    {
                        document.Authors.Add(new AcbfAuthor(name, activity));
                    }
                    break;
                case "book-title": AddText(element, document.Titles); break;
                case "annotation": AddParagraphs(element, document.Annotations); break;
                case "keywords": AddText(element, document.Keywords); break;
                case "genre": AddValue(ReadText(element), document.Genres); break;
                case "characters":
                    Children(element, character =>
                    {
                        if (character.LocalName == "name")
                        {
                            AddValue(ReadText(character), document.Characters);
                        }
                        else
                        {
                            character.Skip();
                        }
                    });
                    break;
                case "coverpage":
                    cover = ReadPage(element, isCover: true);
                    break;
                case "languages":
                    Children(element, layer =>
                    {
                        var language = layer.LocalName == "text-layer" ? Attribute(layer, "lang") : null;
                        var show = Attribute(layer, "show");
                        layer.Skip();
                        if (language is not null && document.TextLayers.Count < MaxListEntries)
                        {
                            document.TextLayers.Add((language, !string.Equals(show, "false", StringComparison.OrdinalIgnoreCase)));
                        }
                    });
                    break;
                case "sequence":
                    var title = Attribute(element, "title");
                    var volume = Attribute(element, "volume");
                    var number = ReadText(element);
                    if (title is not null && document.Sequences.Count < MaxListEntries)
                    {
                        document.Sequences.Add(new AcbfSequence(title, number, volume));
                    }
                    break;
                case "databaseref":
                    var database = Attribute(element, "dbname");
                    var type = Attribute(element, "type");
                    if (ReadText(element) is { } reference && document.DatabaseReferences.Count < MaxListEntries)
                    {
                        document.DatabaseReferences.Add((database, type, reference));
                    }
                    break;
                case "content-rating": document.ContentRating ??= ReadText(element); break;
                case "reading-direction": document.ReadingDirection ??= ReadText(element); break;
                default: element.Skip(); break;
            }
        });
        if (cover is not null)
        {
            document.Pages.Insert(0, cover);
        }
    }

    private static void ReadPublishInfo(XmlReader reader, AcbfDocument document)
    {
        Children(reader, element =>
        {
            switch (element.LocalName)
            {
                case "publisher": document.Publisher ??= ReadText(element); break;
                case "publish-date":
                    document.PublishDateValue ??= Attribute(element, "value");
                    document.PublishDateText ??= ReadText(element);
                    break;
                case "isbn": document.Isbn ??= ReadText(element); break;
                default: element.Skip(); break;
            }
        });
    }

    /// <summary>A page (or the cover page): its first image, its titles and its frames; null without an image.</summary>
    private static AcbfPage? ReadPage(XmlReader reader, bool isCover)
    {
        string? href = null;
        var titles = new List<AcbfText>();
        var frameCount = 0;
        var frames = new List<AcbfFrame>();
        Children(reader, element =>
        {
            switch (element.LocalName)
            {
                case "image":
                    // ACBF writes href, some tools xlink:href: any attribute with the local name href
                    href ??= Href(element);
                    element.Skip();
                    break;
                case "title": AddText(element, titles); break;
                case "frame":
                    frameCount++;
                    if (frames.Count < MaxFramesPerPage && RawAttribute(element, "points") is { } points &&
                        AcbfFrames.ParsePoints(points) is { Count: >= 2 } shape)
                    {
                        frames.Add(new AcbfFrame(shape));
                    }
                    element.Skip();
                    break;
                default: element.Skip(); break;
            }
        });
        return href is null ? null : new AcbfPage(href, titles, isCover, frameCount) { Frames = frames };
    }

    private static string? Href(XmlReader reader)
    {
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (reader.LocalName == "href" && reader.Value.Trim() is { Length: > 0 and <= 4096 } value)
                {
                    reader.MoveToElement();
                    return value;
                }
            }
            while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
        return null;
    }

    private static string? ReadAuthorName(XmlReader reader)
    {
        string? first = null, middle = null, last = null, nickname = null;
        Children(reader, part =>
        {
            switch (part.LocalName)
            {
                case "first-name": first = ReadText(part); break;
                case "middle-name": middle = ReadText(part); break;
                case "last-name": last = ReadText(part); break;
                case "nickname": nickname = ReadText(part); break;
                default: part.Skip(); break;
            }
        });
        var name = string.Join(' ', new[] { first, middle, last }.Where(value => value is not null));
        return name.Length > 0 ? name : nickname;
    }

    private static void AddText(XmlReader reader, List<AcbfText> list)
    {
        var language = Attribute(reader, "lang");
        if (ReadText(reader) is { } text && list.Count < MaxListEntries)
        {
            list.Add(new AcbfText(language, text));
        }
    }

    /// <summary>An annotation: its <c>p</c> elements joined by line breaks.</summary>
    private static void AddParagraphs(XmlReader reader, List<AcbfText> list)
    {
        var language = Attribute(reader, "lang");
        var paragraphs = new List<string>();
        var length = 0;
        Children(reader, paragraph =>
        {
            if (ReadText(paragraph) is { } text && length < MaxTextLength)
            {
                paragraphs.Add(text);
                length += text.Length + 1;
            }
        });
        if (paragraphs.Count > 0 && list.Count < MaxListEntries)
        {
            list.Add(new AcbfText(language, Cut(string.Join('\n', paragraphs))));
        }
    }

    private static void AddValue(string? value, List<string> list)
    {
        if (value is not null && list.Count < MaxListEntries && !list.Contains(value, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(value);
        }
    }

    /// <summary>An attribute's value, trimmed but not cut (frame points can be longer than a text); null when absent or empty.</summary>
    private static string? RawAttribute(XmlReader reader, string localName)
    {
        if (reader.MoveToAttribute(localName))
        {
            var value = reader.Value.Trim();
            reader.MoveToElement();
            return value.Length == 0 ? null : value;
        }
        return null;
    }

    private static string? Attribute(XmlReader reader, string localName)
    {
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (reader.LocalName == localName)
                {
                    var value = reader.Value.Trim();
                    reader.MoveToElement();
                    return value.Length == 0 ? null : Cut(value);
                }
            }
            while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
        return null;
    }

    /// <summary>
    /// Calls <paramref name="child"/> for each child element of the current element, positioned on its start tag; the callback must
    /// consume the element (read it or skip it). Ends past the current element's end tag.
    /// </summary>
    private static void Children(XmlReader reader, Action<XmlReader> child)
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
            if (reader.NodeType == XmlNodeType.Element)
            {
                child(reader);
            }
            else
            {
                reader.Read();
            }
        }
        reader.Read();
    }

    /// <summary>The text of the current element and its children (inline markup such as strong or emphasis kept as text), trimmed and cut.</summary>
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
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace
                && text.Length <= MaxTextLength)
            {
                text.Append(reader.Value);
            }
            reader.Read();
        }
        reader.Read();
        var value = text.ToString().Trim();
        return value.Length == 0 ? null : Cut(value);
    }

    private static string Cut(string value) => value.Length > MaxTextLength ? value[..MaxTextLength] : value;
}
