using System.Text;
using System.Xml;

namespace StripWolf.Formats.Metadata;

/// <summary>
/// Copies an ACBF document with its image hrefs changed: for a CBZ made from a book whose pages get new names (<c>0001.jpg</c> ...),
/// so the copy's pages, frames and text layers still point at the right images (docs/acbf.md). Comments and processing instructions
/// are dropped; the input is read with the same untrusted-input settings as <see cref="AcbfParser"/>. <see cref="ReplaceFrames"/> copies
/// a document with new frames (panels) for some of its pages.
/// </summary>
public static class AcbfRewriter
{
    /// <summary>
    /// Rewrites the <c>href</c> of every <c>image</c> element for which <paramref name="mapHref"/> gives a new value (others stay as
    /// they are); <paramref name="dropData"/> leaves out the <c>data</c> section (embedded files). Null when the input is not a
    /// well-formed ACBF document or the copy exceeds <paramref name="maxBytes"/>.
    /// </summary>
    public static byte[]? Rewrite(Stream source, Func<string, string?> mapHref, bool dropData, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(mapHref);
        try
        {
            using var output = new MemoryStream();
            var settings = AcbfParser.CreateSettings();
            settings.CloseInput = false;
            using (var reader = XmlReader.Create(source, settings))
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, CloseOutput = false }))
            {
                reader.MoveToContent();
                if (reader.NodeType != XmlNodeType.Element || !reader.LocalName.Equals("ACBF", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                writer.WriteStartDocument();
                while (!reader.EOF)
                {
                    if (output.Length > maxBytes)
                    {
                        return null;
                    }
                    switch (reader.NodeType)
                    {
                        case XmlNodeType.Element when dropData && reader.Depth == 1 && reader.LocalName == "data":
                            reader.Skip();
                            continue;
                        case XmlNodeType.Element:
                            CopyElement(reader, writer, mapHref);
                            break;
                        case XmlNodeType.EndElement:
                            writer.WriteFullEndElement();
                            break;
                        case XmlNodeType.Text:
                        case XmlNodeType.SignificantWhitespace:
                            writer.WriteString(reader.Value);
                            break;
                        case XmlNodeType.CDATA:
                            writer.WriteCData(reader.Value);
                            break;
                    }
                    reader.Read();
                }
                writer.WriteEndDocument();
            }
            return output.Length > maxBytes ? null : output.ToArray();
        }
        catch (Exception exception) when (exception is XmlException or InvalidOperationException or ArgumentException or DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>
    /// Copies an ACBF document with the frames (panels) of some pages replaced, everything else (metadata, text layers, jumps, embedded
    /// data) kept: <paramref name="framesFor"/> gets the <c>href</c> of a page's first image (cover page and body pages) and returns
    /// the frames to write for it, or null to keep the page's frames as they are; replaced frames take the place of the old ones
    /// (before the page's <c>jump</c> elements). <paramref name="addPages"/> are appended to the end of the <c>body</c> (a body is
    /// added when the document has none), for book pages the document does not list. Null when the input is not a well-formed ACBF
    /// document or the copy exceeds <paramref name="maxBytes"/>.
    /// </summary>
    public static byte[]? ReplaceFrames(Stream source, Func<string, IReadOnlyList<AcbfFrame>?> framesFor, IReadOnlyList<AcbfPage> addPages, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(framesFor);
        ArgumentNullException.ThrowIfNull(addPages);
        try
        {
            using var output = new MemoryStream();
            var settings = AcbfParser.CreateSettings();
            settings.CloseInput = false;
            using (var reader = XmlReader.Create(source, settings))
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, CloseOutput = false }))
            {
                reader.MoveToContent();
                if (reader.NodeType != XmlNodeType.Element || !reader.LocalName.Equals("ACBF", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                var rootNamespace = reader.NamespaceURI;
                var pageDepth = -1;
                var imageSeen = false;
                var framesWritten = false;
                IReadOnlyList<AcbfFrame>? frames = null;
                var bodySeen = false;

                void WritePendingFrames()
                {
                    if (frames is not null && !framesWritten)
                    {
                        WriteFrames(writer, frames, reader.NamespaceURI);
                        framesWritten = true;
                    }
                }

                writer.WriteStartDocument();
                while (!reader.EOF)
                {
                    if (output.Length > maxBytes)
                    {
                        return null;
                    }
                    switch (reader.NodeType)
                    {
                        case XmlNodeType.Element when pageDepth < 0 && reader.LocalName is "page" or "coverpage":
                            if (!reader.IsEmptyElement)
                            {
                                pageDepth = reader.Depth;
                                imageSeen = framesWritten = false;
                                frames = null;
                            }
                            CopyElement(reader, writer, static _ => null);
                            break;
                        case XmlNodeType.Element when pageDepth >= 0 && reader.Depth == pageDepth + 1 && reader.LocalName == "image" && !imageSeen:
                            imageSeen = true;
                            frames = reader.GetAttribute("href") is { } href ? framesFor(href.Trim()) : null;
                            CopyElement(reader, writer, static _ => null);
                            break;
                        case XmlNodeType.Element when pageDepth >= 0 && reader.Depth == pageDepth + 1 && reader.LocalName == "frame" && frames is not null:
                            reader.Skip();
                            continue;
                        case XmlNodeType.Element when pageDepth >= 0 && reader.Depth == pageDepth + 1 && reader.LocalName == "jump":
                            WritePendingFrames();
                            CopyElement(reader, writer, static _ => null);
                            break;
                        case XmlNodeType.Element when reader.Depth == 1 && reader.LocalName == "body":
                            bodySeen = true;
                            var emptyBody = reader.IsEmptyElement;
                            CopyElement(reader, writer, static _ => null, keepOpen: true);
                            if (emptyBody)
                            {
                                WritePages(writer, addPages, reader.NamespaceURI);
                                writer.WriteFullEndElement();
                            }
                            break;
                        case XmlNodeType.Element:
                            CopyElement(reader, writer, static _ => null);
                            break;
                        case XmlNodeType.EndElement when pageDepth >= 0 && reader.Depth == pageDepth:
                            WritePendingFrames();
                            pageDepth = -1;
                            writer.WriteFullEndElement();
                            break;
                        case XmlNodeType.EndElement when reader.Depth == 1 && reader.LocalName == "body":
                            WritePages(writer, addPages, reader.NamespaceURI);
                            writer.WriteFullEndElement();
                            break;
                        case XmlNodeType.EndElement when reader.Depth == 0:
                            if (!bodySeen && addPages.Count > 0)
                            {
                                writer.WriteStartElement("body", rootNamespace);
                                WritePages(writer, addPages, rootNamespace);
                                writer.WriteEndElement();
                            }
                            writer.WriteFullEndElement();
                            break;
                        case XmlNodeType.EndElement:
                            writer.WriteFullEndElement();
                            break;
                        case XmlNodeType.Text:
                        case XmlNodeType.SignificantWhitespace:
                            writer.WriteString(reader.Value);
                            break;
                        case XmlNodeType.CDATA:
                            writer.WriteCData(reader.Value);
                            break;
                    }
                    reader.Read();
                }
                writer.WriteEndDocument();
            }
            return output.Length > maxBytes ? null : output.ToArray();
        }
        catch (Exception exception) when (exception is XmlException or InvalidOperationException or ArgumentException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static void WriteFrames(XmlWriter writer, IReadOnlyList<AcbfFrame> frames, string ns)
    {
        foreach (var frame in frames)
        {
            if (frame.Points.Count < 2)
            {
                continue;
            }
            writer.WriteStartElement("frame", ns);
            writer.WriteAttributeString("points", AcbfFrames.FormatPoints(frame.Points));
            writer.WriteEndElement();
        }
    }

    private static void WritePages(XmlWriter writer, IReadOnlyList<AcbfPage> pages, string ns)
    {
        foreach (var page in pages)
        {
            writer.WriteStartElement("page", ns);
            writer.WriteStartElement("image", ns);
            writer.WriteAttributeString("href", page.ImageHref);
            writer.WriteEndElement();
            WriteFrames(writer, page.Frames, ns);
            writer.WriteEndElement();
        }
    }

    private static void CopyElement(XmlReader reader, XmlWriter writer, Func<string, string?> mapHref, bool keepOpen = false)
    {
        var empty = reader.IsEmptyElement;
        var isImage = reader.LocalName == "image";
        writer.WriteStartElement(reader.Prefix, reader.LocalName, reader.NamespaceURI);
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                var value = reader.Value;
                if (isImage && reader.LocalName == "href" && mapHref(value.Trim()) is { } mapped)
                {
                    value = mapped;
                }
                writer.WriteAttributeString(reader.Prefix, reader.LocalName, reader.NamespaceURI, value);
            }
            while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
        if (empty && !keepOpen)
        {
            writer.WriteEndElement();
        }
    }
}
