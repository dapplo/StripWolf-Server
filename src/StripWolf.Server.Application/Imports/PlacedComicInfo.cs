using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace StripWolf.Server.Application.Imports;

/// <summary>What an import knows about a file it places, written into the CBZ's ComicInfo.xml where that has nothing yet</summary>
public sealed record ComicInfoGaps(string? Series, string? Number, string? Title, string? Gtin, int PageCount);

/// <summary>
/// Fills the gaps of a placed CBZ's ComicInfo.xml (docs/imports.md): the series, number, title and ISBN the import found, and the
/// page count, go into the elements that are missing or empty; an element that has a value is never changed, and every other element
/// (pages, panel data, unknown ones) is kept as it is. A ComicInfo.xml that cannot be read is left alone, so is a file that is no ZIP.
/// </summary>
public static class PlacedComicInfo
{
    /// <summary>The largest ComicInfo.xml that is read (larger ones are left as they are)</summary>
    public const int MaxComicInfoBytes = 1024 * 1024;

    /// <summary>The ComicInfo schema's element order (v2.1, plus the elements the parser reads), so a new element lands in its place</summary>
    private static readonly string[] Order =
    [
        "Title", "Series", "Number", "Count", "Volume", "AlternateSeries", "AlternateNumber", "AlternateCount", "Summary", "Notes", "Year", "Month",
        "Day", "Writer", "Penciller", "Inker", "Colorist", "Letterer", "CoverArtist", "Editor", "Translator", "Publisher", "Imprint", "Genre", "Tags",
        "Web", "PageCount", "LanguageISO", "Format", "BlackAndWhite", "Manga", "Characters", "Teams", "Locations", "ScanInformation", "StoryArc",
        "StoryArcNumber", "SeriesGroup", "AgeRating", "Pages", "CommunityRating", "MainCharacterOrTeam", "Review", "GTIN",
    ];

    /// <summary>
    /// The ComicInfo.xml with <paramref name="gaps"/> filled in, or null when nothing is missing or the document cannot be read
    /// (<paramref name="existing"/> null: the file has none, a new one is made)
    /// </summary>
    public static byte[]? Fill(byte[]? existing, ComicInfoGaps gaps)
    {
        XDocument document;
        if (existing is null)
        {
            document = new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("ComicInfo",
                new XAttribute(XNamespace.Xmlns + "xsi", "http://www.w3.org/2001/XMLSchema-instance"),
                new XAttribute(XNamespace.Xmlns + "xsd", "http://www.w3.org/2001/XMLSchema")));
        }
        else
        {
            try
            {
                using var reader = XmlReader.Create(new MemoryStream(existing), new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = MaxComicInfoBytes * 2L,
                });
                document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            }
            catch (XmlException)
            {
                return null;
            }
        }
        if (document.Root is not { } root || root.Name.LocalName != "ComicInfo")
        {
            return null;
        }
        var changed = false;
        void Set(string name, string? value)
        {
            value = value?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                return;
            }
            var namespaced = root.Name.Namespace + name;
            if (root.Element(namespaced) is { } element)
            {
                if (!element.HasElements && string.IsNullOrWhiteSpace(element.Value))
                {
                    element.Value = Clean(value);
                    changed = true;
                }
                return;
            }
            var index = Array.IndexOf(Order, name);
            var before = root.Elements().FirstOrDefault(other => Array.IndexOf(Order, other.Name.LocalName) > index);
            var added = new XElement(namespaced, Clean(value));
            if (before is not null)
            {
                before.AddBeforeSelf(added);
            }
            else
            {
                root.Add(added);
            }
            changed = true;
        }
        Set("Title", gaps.Title);
        Set("Series", gaps.Series);
        Set("Number", gaps.Number);
        Set("PageCount", gaps.PageCount > 0 ? gaps.PageCount.ToString(CultureInfo.InvariantCulture) : null);
        Set("GTIN", gaps.Gtin);
        if (!changed)
        {
            return null;
        }
        using var buffer = new MemoryStream();
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = existing is null, CheckCharacters = false };
        using (var writer = XmlWriter.Create(buffer, settings))
        {
            document.Save(writer);
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// Copies the CBZ <paramref name="source"/> to <paramref name="destination"/> with its ComicInfo.xml gaps filled; false (and nothing
    /// written) when there is nothing to fill or the file cannot be rewritten, so the caller copies it as it is. Every other entry is
    /// copied in its order and with its time; image pages are stored (they do not shrink), other entries deflated. At most
    /// <paramref name="maxBytes"/> are written (a ZIP bomb stops there).
    /// </summary>
    public static async Task<bool> WriteFilledAsync(string source, string destination, ComicInfoGaps gaps, long maxBytes, CancellationToken cancellationToken)
    {
        byte[]? filled;
        string? comicInfoName = null;
        using (var zip = OpenZip(source))
        {
            if (zip is null)
            {
                return false;
            }
            var entry = zip.Entries.FirstOrDefault(candidate => string.Equals(candidate.FullName, "ComicInfo.xml", StringComparison.OrdinalIgnoreCase))
                ?? zip.Entries.FirstOrDefault(candidate => string.Equals(Path.GetFileName(candidate.FullName), "ComicInfo.xml", StringComparison.OrdinalIgnoreCase));
            byte[]? existing = null;
            if (entry is not null)
            {
                if (entry.Length > MaxComicInfoBytes)
                {
                    return false;
                }
                try
                {
                    existing = new byte[entry.Length];
                    await using var input = await entry.OpenAsync(cancellationToken);
                    await input.ReadExactlyAsync(existing, cancellationToken);
                }
                catch (Exception exception) when (exception is InvalidDataException or IOException)
                {
                    return false;
                }
                comicInfoName = entry.FullName;
            }
            filled = Fill(existing, gaps);
            if (filled is null)
            {
                return false;
            }
            var created = false;
            try
            {
                await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
                created = true;
                using (var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var written = 0L;
                    foreach (var from in zip.Entries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (comicInfoName is not null && from.FullName == comicInfoName)
                        {
                            continue;
                        }
                        var level = IsImage(from.FullName) ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
                        var to = target.CreateEntry(from.FullName, level);
                        to.LastWriteTime = from.LastWriteTime;
                        if (from.FullName.EndsWith('/'))
                        {
                            continue;
                        }
                        await using var input = await from.OpenAsync(cancellationToken);
                        await using var copy = await to.OpenAsync(cancellationToken);
                        var chunk = new byte[81920];
                        int read;
                        while ((read = await input.ReadAsync(chunk, cancellationToken)) > 0)
                        {
                            written += read;
                            if (written > maxBytes)
                            {
                                throw new InvalidDataException("The archive unpacks to more than it may");
                            }
                            await copy.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
                        }
                    }
                    var info = target.CreateEntry(comicInfoName ?? "ComicInfo.xml", CompressionLevel.Optimal);
                    info.LastWriteTime = DateTimeOffset.UtcNow;
                    await using var xml = await info.OpenAsync(cancellationToken);
                    await xml.WriteAsync(filled, cancellationToken);
                }
                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
                return true;
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException)
            {
                if (created)
                {
                    File.Delete(destination);
                }
                return false;
            }
        }
    }

    private static ZipArchive? OpenZip(string path)
    {
        try
        {
            return ZipFile.OpenRead(path);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            return null;
        }
    }

    private static bool IsImage(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".avif" or ".jxl" or ".bmp" or ".heic" or ".heif";

    /// <summary>Characters XML cannot hold are dropped</summary>
    private static string Clean(string value) => new([.. value.Where(XmlConvert.IsXmlChar)]);
}
