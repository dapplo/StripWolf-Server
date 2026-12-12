using System.Text;
using System.Xml;

namespace StripWolf.Server.Files.Metadata;

/// <summary>
/// Copies an ACBF document with its image hrefs changed: for a CBZ made from a book whose pages get new names (<c>0001.jpg</c> ...),
/// so the copy's pages, frames and text layers still point at the right images (docs/acbf.md). Comments and processing instructions
/// are dropped; the input is read with the same untrusted-input settings as <see cref="AcbfParser"/>.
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

    private static void CopyElement(XmlReader reader, XmlWriter writer, Func<string, string?> mapHref)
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
        if (empty)
        {
            writer.WriteEndElement();
        }
    }
}
