using System.Globalization;
using System.Text;
using System.Xml;

namespace StripWolf.Formats.Metadata;

/// <summary>
/// Writes a <see cref="ComicInfo"/> as ComicInfo.xml (schema v2.1 element order; empty values are left out). Used for the CBZ the
/// server makes from a PDF or EPUB. Text is written through <see cref="XmlWriter"/>, so any value is escaped; characters XML cannot
/// hold are dropped.
/// </summary>
public static class ComicInfoWriter
{
    /// <summary>
    /// The elements of <c>ComicInfo</c> in the order of schema v2.1 (with <c>PageProgressionDirection</c>, which the parser also reads,
    /// where <see cref="Write"/> puts it): <see cref="ComicInfoRewriter.SetElements"/> inserts a new element at its place in this order.
    /// </summary>
    public static IReadOnlyList<string> ElementOrder { get; } =
    [
        "Title", "Series", "Number", "Count", "Volume", "AlternateSeries", "AlternateNumber", "AlternateCount", "Summary", "Notes", "Year",
        "Month", "Day", "Writer", "Penciller", "Inker", "Colorist", "Letterer", "CoverArtist", "Editor", "Translator", "Publisher", "Imprint",
        "Genre", "Tags", "Web", "PageCount", "LanguageISO", "Format", "BlackAndWhite", "Manga", "PageProgressionDirection", "Characters",
        "Teams", "Locations", "ScanInformation", "StoryArc", "StoryArcNumber", "SeriesGroup", "AgeRating", "Pages", "CommunityRating",
        "MainCharacterOrTeam", "Review", "GTIN",
    ];

    public static byte[] Write(ComicInfo info)
    {
        using var buffer = new MemoryStream();
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, CheckCharacters = false };
        using (var writer = XmlWriter.Create(buffer, settings))
        {
            writer.WriteStartDocument();
            writer.WriteStartElement("ComicInfo");
            writer.WriteAttributeString("xmlns", "xsi", null, "http://www.w3.org/2001/XMLSchema-instance");
            writer.WriteAttributeString("xmlns", "xsd", null, "http://www.w3.org/2001/XMLSchema");
            void Element(string name, string? value)
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    writer.WriteElementString(name, Clean(value));
                }
            }
            void Number(string name, int? value)
            {
                if (value is { } number)
                {
                    writer.WriteElementString(name, number.ToString(CultureInfo.InvariantCulture));
                }
            }
            Element("Title", info.Title);
            Element("Series", info.Series);
            Element("Number", info.Number);
            Number("Count", info.Count);
            Number("Volume", info.Volume);
            Element("AlternateSeries", info.AlternateSeries);
            Element("AlternateNumber", info.AlternateNumber);
            Number("AlternateCount", info.AlternateCount);
            Element("Summary", info.Summary);
            Element("Notes", info.Notes);
            Number("Year", info.Year);
            Number("Month", info.Month);
            Number("Day", info.Day);
            Element("Writer", info.Writer);
            Element("Penciller", info.Penciller);
            Element("Inker", info.Inker);
            Element("Colorist", info.Colorist);
            Element("Letterer", info.Letterer);
            Element("CoverArtist", info.CoverArtist);
            Element("Editor", info.Editor);
            Element("Translator", info.Translator);
            Element("Publisher", info.Publisher);
            Element("Imprint", info.Imprint);
            Element("Genre", info.Genre);
            Element("Tags", info.Tags);
            Element("Web", info.Web);
            Number("PageCount", info.PageCount);
            Element("LanguageISO", info.LanguageISO);
            Element("Format", info.Format);
            if (info.BlackAndWhite is { } blackAndWhite)
            {
                writer.WriteElementString("BlackAndWhite", blackAndWhite.ToString());
            }
            if (info.Manga is { } manga)
            {
                writer.WriteElementString("Manga", manga.ToString());
            }
            // Not in the ComicInfo schema, but read by the parser (and by the StripWolf app, which also writes it): kept so a
            // ComicInfo read and written again does not lose it
            Element("PageProgressionDirection", info.PageProgressionDirection);
            Element("Characters", info.Characters);
            Element("Teams", info.Teams);
            Element("Locations", info.Locations);
            Element("ScanInformation", info.ScanInformation);
            Element("StoryArc", info.StoryArc);
            Element("StoryArcNumber", info.StoryArcNumber);
            Element("SeriesGroup", info.SeriesGroup);
            Element("AgeRating", info.AgeRating);
            if (info.Pages.Count > 0)
            {
                writer.WriteStartElement("Pages");
                foreach (var page in info.Pages)
                {
                    writer.WriteStartElement("Page");
                    if (page.Image is { } image)
                    {
                        writer.WriteAttributeString("Image", image.ToString(CultureInfo.InvariantCulture));
                    }
                    if (!string.IsNullOrWhiteSpace(page.Type))
                    {
                        writer.WriteAttributeString("Type", Clean(page.Type));
                    }
                    if (page.DoublePage)
                    {
                        writer.WriteAttributeString("DoublePage", "true");
                    }
                    if (page.ImageSize is { } size)
                    {
                        writer.WriteAttributeString("ImageSize", size.ToString(CultureInfo.InvariantCulture));
                    }
                    if (!string.IsNullOrWhiteSpace(page.Bookmark))
                    {
                        writer.WriteAttributeString("Bookmark", Clean(page.Bookmark));
                    }
                    if (!string.IsNullOrWhiteSpace(page.Key))
                    {
                        writer.WriteAttributeString("Key", Clean(page.Key));
                    }
                    if (page.ImageWidth is { } width)
                    {
                        writer.WriteAttributeString("ImageWidth", width.ToString(CultureInfo.InvariantCulture));
                    }
                    if (page.ImageHeight is { } height)
                    {
                        writer.WriteAttributeString("ImageHeight", height.ToString(CultureInfo.InvariantCulture));
                    }
                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
            }
            if (info.CommunityRating is { } rating)
            {
                writer.WriteElementString("CommunityRating", rating.ToString(CultureInfo.InvariantCulture));
            }
            Element("MainCharacterOrTeam", info.MainCharacterOrTeam);
            Element("Review", info.Review);
            Element("GTIN", info.GTIN);
            writer.WriteEndElement();
            writer.WriteEndDocument();
        }
        return buffer.ToArray();
    }

    internal static string Clean(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value.Trim())
        {
            if (XmlConvert.IsXmlChar(c) || char.IsSurrogate(c))
            {
                builder.Append(c);
            }
        }
        return builder.ToString();
    }
}
