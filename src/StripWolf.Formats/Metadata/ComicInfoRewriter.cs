using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace StripWolf.Formats.Metadata;

/// <summary>A page's type and double-page flag to put into a ComicInfo.xml (<see cref="ComicInfoRewriter.SetPageTypes"/>).</summary>
/// <param name="Type">ComicInfo page types separated by spaces (<see cref="ComicPageTypes"/>); null or empty for none.</param>
/// <param name="DoublePage">A double page spread.</param>
public readonly record struct ComicInfoPageType(string? Type, bool DoublePage);

/// <summary>A top-level element to set in a ComicInfo.xml (<see cref="ComicInfoRewriter.SetElements"/>).</summary>
/// <param name="Name">The element's name, one of <see cref="ComicInfoWriter.ElementOrder"/> except <c>Pages</c>.</param>
/// <param name="Value">The new text; null or white space removes the element.</param>
public readonly record struct ComicInfoElement(string Name, string? Value);

/// <summary>
/// Changes the page types or single values of a ComicInfo.xml without touching the rest: every element, attribute and text is copied as it is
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
            var settings = ReaderSettings(maxBytes);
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

    /// <summary>
    /// Sets or removes top-level elements of a ComicInfo.xml (<paramref name="elements"/>, applied in order), keeping every other element,
    /// attribute and text as it is: an element that is there gets the new text in its place (its first occurrence; repeated ones are
    /// removed), a new one goes where <see cref="ComicInfoWriter.ElementOrder"/> puts it among the elements there (at the end when no
    /// later one is there). An empty <paramref name="source"/> starts a new document. Null when the input is no ComicInfo document, an
    /// element name is not one of <see cref="ComicInfoWriter.ElementOrder"/> (or is <c>Pages</c>), or the result exceeds
    /// <paramref name="maxBytes"/>.
    /// </summary>
    public static byte[]? SetElements(ReadOnlySpan<byte> source, IReadOnlyList<ComicInfoElement> elements, int maxBytes = ComicInfoLimits.DefaultMaxBytes)
    {
        ArgumentNullException.ThrowIfNull(elements);
        try
        {
            XDocument document;
            if (source.IsEmpty)
            {
                document = new XDocument(new XElement("ComicInfo",
                    new XAttribute(XNamespace.Xmlns + "xsi", "http://www.w3.org/2001/XMLSchema-instance"),
                    new XAttribute(XNamespace.Xmlns + "xsd", "http://www.w3.org/2001/XMLSchema")));
            }
            else
            {
                using var reader = XmlReader.Create(new StringReader(ComicInfoParser.Decode(source)), ReaderSettings(maxBytes));
                document = XDocument.Load(reader);
            }
            var root = document.Root;
            if (root is null || root.Name.LocalName != "ComicInfo")
            {
                return null;
            }
            foreach (var element in elements)
            {
                var order = IndexOf(element.Name);
                if (order < 0 || element.Name == "Pages")
                {
                    return null;
                }
                var name = root.Name.Namespace + element.Name;
                var existing = root.Elements(name).ToList();
                foreach (var repeated in existing.Skip(1))
                {
                    repeated.Remove();
                }
                if (string.IsNullOrWhiteSpace(element.Value))
                {
                    existing.FirstOrDefault()?.Remove();
                    continue;
                }
                var value = ComicInfoWriter.Clean(element.Value);
                if (existing.Count > 0)
                {
                    existing[0].RemoveAll();
                    existing[0].Value = value;
                    continue;
                }
                var created = new XElement(name, value);
                var before = root.Elements().FirstOrDefault(child => IndexOf(child.Name.LocalName) > order);
                if (before is null)
                {
                    root.Add(created);
                }
                else
                {
                    before.AddBeforeSelf(created);
                }
            }
            using var output = new MemoryStream();
            using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, CloseOutput = false }))
            {
                document.Declaration = null;
                document.Save(writer);
            }
            return output.Length > maxBytes ? null : output.ToArray();
        }
        catch (Exception exception) when (exception is XmlException or InvalidOperationException or ArgumentException or DecoderFallbackException)
        {
            return null;
        }
    }

    private static int IndexOf(string name)
    {
        var order = ComicInfoWriter.ElementOrder;
        for (var i = 0; i < order.Count; i++)
        {
            if (order[i] == name)
            {
                return i;
            }
        }
        return -1;
    }

    private static XmlReaderSettings ReaderSettings(int maxBytes) => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024,
        MaxCharactersInDocument = (long)maxBytes * 2,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
    };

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
