using System.Globalization;
using System.Text;
using System.Xml;

namespace StripWolf.Formats.Metadata;

/// <summary>A page's type and double-page flag to put into a ComicInfo.xml (<see cref="ComicInfoRewriter.SetPageTypes"/>).</summary>
/// <param name="Type">ComicInfo page types separated by spaces (<see cref="ComicPageTypes"/>); null or empty for none.</param>
/// <param name="DoublePage">A double page spread.</param>
public readonly record struct ComicInfoPageType(string? Type, bool DoublePage);

/// <summary>
/// Changes the page types of a ComicInfo.xml without touching the rest: every element, attribute and text is copied as it is
/// (comments and processing instructions are dropped; written as UTF-8). Read with the same untrusted-input settings as
/// <see cref="ComicInfoParser"/>.
/// </summary>
public static class ComicInfoRewriter
{
    /// <summary>
    /// Sets <c>Type</c> and <c>DoublePage</c> of the <c>Page</c> elements whose <c>Image</c> (0-based index into the naturally sorted
    /// images) is a key of <paramref name="types"/>, keeping their other attributes (<c>Bookmark</c>, <c>Key</c>, sizes); pages it has
    /// no <c>Page</c> for get one, at the end of <c>Pages</c> (added before the end of the document when there is none). Null when the
    /// input is no ComicInfo document or the result exceeds <paramref name="maxBytes"/>.
    /// </summary>
    public static byte[]? SetPageTypes(ReadOnlySpan<byte> source, IReadOnlyDictionary<int, ComicInfoPageType> types, int maxBytes = ComicInfoLimits.DefaultMaxBytes)
    {
        ArgumentNullException.ThrowIfNull(types);
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024,
                MaxCharactersInDocument = (long)maxBytes * 2,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                IgnoreWhitespace = true,
            };
            using var output = new MemoryStream();
            using (var reader = XmlReader.Create(new StringReader(ComicInfoParser.Decode(source)), settings))
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, CloseOutput = false }))
            {
                reader.MoveToContent();
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "ComicInfo")
                {
                    return null;
                }
                var done = new HashSet<int>();
                var pagesSeen = false;
                writer.WriteStartDocument();
                while (!reader.EOF)
                {
                    if (output.Length > maxBytes)
                    {
                        return null;
                    }
                    switch (reader.NodeType)
                    {
                        case XmlNodeType.Element when reader.Depth == 2 && reader.LocalName == "Page":
                            CopyPage(reader, writer, types, done);
                            break;
                        case XmlNodeType.Element when reader.Depth == 1 && reader.LocalName == "Pages":
                            pagesSeen = true;
                            var empty = reader.IsEmptyElement;
                            CopyStart(reader, writer);
                            if (empty)
                            {
                                WriteMissing(writer, types, done);
                                writer.WriteFullEndElement();
                            }
                            break;
                        case XmlNodeType.Element:
                            var isEmpty = reader.IsEmptyElement;
                            CopyStart(reader, writer);
                            if (isEmpty)
                            {
                                writer.WriteEndElement();
                            }
                            break;
                        case XmlNodeType.EndElement when reader.Depth == 1 && reader.LocalName == "Pages":
                            WriteMissing(writer, types, done);
                            writer.WriteFullEndElement();
                            break;
                        case XmlNodeType.EndElement when reader.Depth == 0:
                            if (!pagesSeen && types.Count > 0)
                            {
                                writer.WriteStartElement("Pages", reader.NamespaceURI);
                                WriteMissing(writer, types, done);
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

    private static void CopyStart(XmlReader reader, XmlWriter writer)
    {
        writer.WriteStartElement(reader.Prefix, reader.LocalName, reader.NamespaceURI);
        writer.WriteAttributes(reader, defattr: false);
        reader.MoveToElement();
    }

    private static void CopyPage(XmlReader reader, XmlWriter writer, IReadOnlyDictionary<int, ComicInfoPageType> types, HashSet<int> done)
    {
        var empty = reader.IsEmptyElement;
        var image = int.TryParse(reader.GetAttribute("Image"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ? index : (int?)null;
        var change = image is { } i && types.TryGetValue(i, out var type) && done.Add(i) ? type : (ComicInfoPageType?)null;
        writer.WriteStartElement(reader.Prefix, reader.LocalName, reader.NamespaceURI);
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (change is not null && reader.LocalName is "Type" or "DoublePage")
                {
                    continue;
                }
                writer.WriteAttributeString(reader.Prefix, reader.LocalName, reader.NamespaceURI, reader.Value);
            }
            while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
        if (change is { } value)
        {
            WriteType(writer, value);
        }
        if (empty)
        {
            writer.WriteEndElement();
        }
    }

    private static void WriteMissing(XmlWriter writer, IReadOnlyDictionary<int, ComicInfoPageType> types, HashSet<int> done)
    {
        foreach (var (image, type) in types.OrderBy(pair => pair.Key))
        {
            if (!done.Add(image) || (string.IsNullOrWhiteSpace(type.Type) && !type.DoublePage))
            {
                continue;
            }
            writer.WriteStartElement("Page");
            writer.WriteAttributeString("Image", image.ToString(CultureInfo.InvariantCulture));
            WriteType(writer, type);
            writer.WriteEndElement();
        }
    }

    private static void WriteType(XmlWriter writer, ComicInfoPageType type)
    {
        if (!string.IsNullOrWhiteSpace(type.Type))
        {
            writer.WriteAttributeString("Type", type.Type.Trim());
        }
        if (type.DoublePage)
        {
            writer.WriteAttributeString("DoublePage", "true");
        }
    }
}
