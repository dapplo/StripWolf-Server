using System.Text;
using System.Xml;

namespace StripWolf.Formats.Metadata;

/// <summary>
/// Writes a minimal ACBF 1.1 document that holds pages and their frames (panels), for guided reading: the first page is the cover
/// page (<c>book-info/coverpage</c>), the others form the <c>body</c>. The metadata ACBF requires (an author, a genre) gets
/// placeholders (<see cref="PlaceholderAuthor"/>, <see cref="PlaceholderGenre"/>; a reader recognizes such a document by
/// <see cref="AcbfDocument.IsPanelDocument"/>); titles of pages are not written. Book metadata belongs in ComicInfo.xml (docs/acbf.md).
/// </summary>
public static class AcbfWriter
{
    /// <summary>The nickname of the author the document gets because ACBF requires one.</summary>
    public const string PlaceholderAuthor = "Unknown";

    /// <summary>The genre the document gets because ACBF requires one.</summary>
    public const string PlaceholderGenre = "other";

    /// <summary>The namespace of ACBF 1.1.</summary>
    public const string Namespace11 = "http://www.acbf.info/xml/acbf/1.1";

    /// <summary>Writes the pages (the first one is the cover) and their frames as UTF-8 to <paramref name="stream"/>.</summary>
    /// <param name="stream">The stream to write to; left open.</param>
    /// <param name="pages">The pages, cover first; at least one.</param>
    /// <param name="title">The book title, written as <c>book-title</c> when given.</param>
    public static void Write(Stream stream, IReadOnlyList<AcbfPage> pages, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0)
        {
            throw new ArgumentException("An ACBF document needs at least a cover page", nameof(pages));
        }

        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false), CloseOutput = false };
        using var writer = XmlWriter.Create(stream, settings);
        writer.WriteStartDocument();
        writer.WriteStartElement("ACBF", Namespace11);
        writer.WriteStartElement("meta-data", Namespace11);
        writer.WriteStartElement("book-info", Namespace11);
        writer.WriteStartElement("author", Namespace11);
        writer.WriteElementString("nickname", Namespace11, PlaceholderAuthor);
        writer.WriteEndElement();
        if (!string.IsNullOrWhiteSpace(title))
        {
            writer.WriteElementString("book-title", Namespace11, title);
        }
        writer.WriteElementString("genre", Namespace11, PlaceholderGenre);
        writer.WriteStartElement("coverpage", Namespace11);
        WritePageContent(writer, pages[0]);
        writer.WriteEndElement(); // coverpage
        writer.WriteEndElement(); // book-info
        writer.WriteStartElement("document-info", Namespace11);
        writer.WriteStartElement("author", Namespace11);
        writer.WriteElementString("nickname", Namespace11, "StripWolf");
        writer.WriteEndElement();
        writer.WriteEndElement(); // document-info
        writer.WriteEndElement(); // meta-data

        writer.WriteStartElement("body", Namespace11);
        for (var i = 1; i < pages.Count; i++)
        {
            writer.WriteStartElement("page", Namespace11);
            WritePageContent(writer, pages[i]);
            writer.WriteEndElement();
        }
        writer.WriteEndElement(); // body
        writer.WriteEndElement(); // ACBF
        writer.WriteEndDocument();
    }

    private static void WritePageContent(XmlWriter writer, AcbfPage page)
    {
        writer.WriteStartElement("image", Namespace11);
        writer.WriteAttributeString("href", page.ImageHref);
        writer.WriteEndElement();
        foreach (var frame in page.Frames)
        {
            writer.WriteStartElement("frame", Namespace11);
            writer.WriteAttributeString("points", AcbfFrames.FormatPoints(frame.Points));
            writer.WriteEndElement();
        }
    }
}
