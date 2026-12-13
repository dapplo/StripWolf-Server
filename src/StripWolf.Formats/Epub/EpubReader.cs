using System.IO.Compression;
using System.Text;
using System.Xml;
using StripWolf.Formats.Metadata;

namespace StripWolf.Formats.Epub;

/// <summary>The EPUB structure is missing or invalid</summary>
public sealed class EpubException(string message, Exception? innerException = null) : IOException(message, innerException);

/// <summary>
/// A small EPUB reader for comics: <c>META-INF/container.xml</c> → OPF package (metadata, manifest, spine) → per spine document,
/// whether it is one image with (almost) no text. No HTML engine, no CSS, nothing rendered.
/// <para>
/// Untrusted input: entry names are only looked up in the ZIP directory (resolved as relative URLs with <c>..</c> clamped at the
/// package root, never as file-system paths); container.xml and the OPF refuse DTDs (no entity expansion); XHTML documents ignore
/// their DTD (an undeclared entity makes the document count as text); every XML read is size-bounded, as are the entry count, the
/// manifest, the spine and the text values.
/// </para>
/// </summary>
public static class EpubReader
{
    private const string OpfNamespace = "http://www.idpf.org/2007/opf";
    private const string DcNamespace = "http://purl.org/dc/elements/1.1/";
    private const string XlinkNamespace = "http://www.w3.org/1999/xlink";
    private const int MaxContainerBytes = 64 * 1024;
    private const int MaxOpfBytes = 2 * 1024 * 1024;
    private const int MaxDocumentBytes = 1024 * 1024;
    private const int MaxManifestItems = 20_000;
    private const int MaxSpineItems = 5_000;
    private const int MaxText = 500;

    /// <summary>A spine document with more visible characters than this is text, even when it shows an image</summary>
    private const int ImagePageMaxText = 40;

    /// <summary>Default for the most entries an EPUB may have.</summary>
    public const int DefaultMaxEntries = 20_000;

    /// <summary>Default for the longest entry name that is looked at (longer names are ignored).</summary>
    public const int DefaultMaxEntryNameLength = 1_024;

    /// <summary>Reads an EPUB file</summary>
    /// <exception cref="EpubException">No container, no OPF, no spine, or more than <paramref name="maxEntries"/> entries.</exception>
    /// <exception cref="InvalidDataException">Not a ZIP.</exception>
    public static EpubPackage Read(string path, int maxEntries = DefaultMaxEntries, int maxEntryNameLength = DefaultMaxEntryNameLength,
        CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
        return Read(stream, maxEntries, maxEntryNameLength, cancellationToken);
    }

    /// <summary>Reads an EPUB from a seekable stream, which is left open</summary>
    /// <exception cref="EpubException">No container, no OPF, no spine, or more than <paramref name="maxEntries"/> entries.</exception>
    /// <exception cref="InvalidDataException">Not a ZIP.</exception>
    public static EpubPackage Read(Stream stream, int maxEntries = DefaultMaxEntries, int maxEntryNameLength = DefaultMaxEntryNameLength,
        CancellationToken cancellationToken = default)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        return Read(zip, maxEntries, maxEntryNameLength, cancellationToken);
    }

    /// <summary>Reads an opened EPUB ZIP</summary>
    /// <exception cref="EpubException">No container, no OPF, no spine, or more than <paramref name="maxEntries"/> entries.</exception>
    public static EpubPackage Read(ZipArchive zip, int maxEntries = DefaultMaxEntries, int maxEntryNameLength = DefaultMaxEntryNameLength,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(zip);
        if (zip.Entries.Count > maxEntries)
        {
            throw new EpubException($"The EPUB has more than {maxEntries} entries");
        }
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        var folded = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.Length <= maxEntryNameLength && !entry.FullName.EndsWith('/'))
            {
                entries.TryAdd(entry.FullName, entry);
                folded.TryAdd(entry.FullName, entry);
            }
        }
        ZipArchiveEntry? Find(string? name) =>
            name is null ? null : entries.GetValueOrDefault(name) ?? folded.GetValueOrDefault(name);

        var container = Find("META-INF/container.xml") ?? throw new EpubException("The EPUB has no META-INF/container.xml");
        var opfPath = ReadRootFile(container) ?? throw new EpubException("The container names no package document");
        var opfEntry = Find(opfPath) ?? throw new EpubException("The package document is missing");
        var package = ReadPackage(opfEntry, opfPath);

        // Pages: one image per spine document (or the spine item is an image itself)
        var pages = new List<string>();
        int imageDocuments = 0, looked = 0;
        foreach (var idref in package.Spine.Take(MaxSpineItems))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!package.Manifest.TryGetValue(idref, out var item))
            {
                continue;
            }
            looked++;
            if (item.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                if (Find(item.Path) is { } image)
                {
                    imageDocuments++;
                    pages.Add(image.FullName);
                }
                continue;
            }
            if (!IsXhtml(item.MediaType) || Find(item.Path) is not { } document)
            {
                continue;
            }
            var (images, text) = InspectDocument(document);
            if (images.Count == 1 && text <= ImagePageMaxText && Resolve(item.Path, images[0]) is { } target && Find(target) is { } imageEntry)
            {
                imageDocuments++;
                pages.Add(imageEntry.FullName);
            }
        }
        if (looked == 0)
        {
            throw new EpubException("The EPUB spine is empty");
        }

        var comic = imageDocuments > 0 && (package.FixedLayout ? imageDocuments * 2 >= looked : imageDocuments >= looked * 0.8);
        var cover = Find(package.CoverPath)?.FullName ?? (comic ? pages.FirstOrDefault() : null);
        return new EpubPackage
        {
            IsComic = comic,
            FixedLayout = package.FixedLayout,
            PageEntries = comic ? pages : [],
            CoverEntry = cover,
            Metadata = package.Metadata,
            SpineDocuments = looked,
        };
    }

    /// <summary>
    /// The EPUB metadata as a ComicInfo (title, number, summary, date, authors by role, publisher, language, series, ISBN, tags),
    /// so the scanner applies it with the same rules and locks as a ComicInfo.xml (Komga's <c>EpubMetadataProvider</c> maps the same
    /// fields)
    /// </summary>
    public static ComicInfo ToComicInfo(EpubMetadata metadata)
    {
        var info = new ComicInfo
        {
            Title = metadata.Title,
            Series = metadata.Series,
            Number = metadata.SeriesIndex,
            Summary = metadata.Description,
            Publisher = metadata.Publisher,
            LanguageISO = metadata.Language,
            GTIN = metadata.Isbn,
            Tags = metadata.Subjects.Count == 0 ? null : string.Join(", ", metadata.Subjects),
            Manga = metadata.RightToLeft ? Manga.YesAndRightToLeft : null,
        };
        if (metadata.Date is { Length: >= 4 } date && int.TryParse(date.AsSpan(0, 4), out var year))
        {
            info.Year = year;
            if (date.Length >= 7 && int.TryParse(date.AsSpan(5, 2), out var month))
            {
                info.Month = month;
                if (date.Length >= 10 && int.TryParse(date.AsSpan(8, 2), out var day))
                {
                    info.Day = day;
                }
            }
        }
        string? Join(params string[] roles)
        {
            var names = metadata.Creators.Where(creator => roles.Contains(creator.Role ?? "aut", StringComparer.OrdinalIgnoreCase)).Select(creator => creator.Name).ToList();
            return names.Count == 0 ? null : string.Join(", ", names);
        }
        // Komga's relator mapping: aut → writer, art/ill → penciller, clr → colorist, cov → cover, edt → editor, trl → translator
        info.Writer = Join("aut");
        info.Penciller = Join("art", "ill");
        info.Colorist = Join("clr");
        info.CoverArtist = Join("cov");
        info.Editor = Join("edt");
        info.Translator = Join("trl");
        return info;
    }

    /// <summary>
    /// Resolves a relative URL from a document at <paramref name="basePath"/> to a ZIP entry name: fragment and query dropped,
    /// percent-decoded, <c>.</c> and <c>..</c> applied; null for absolute URLs (schemes, leading '/') and paths that leave the root
    /// </summary>
    public static string? Resolve(string basePath, string href)
    {
        var cut = href.IndexOfAny(['#', '?']);
        if (cut >= 0)
        {
            href = href[..cut];
        }
        href = href.Trim();
        if (href.Length == 0 || href.Length > 2048 || href.StartsWith('/') || href.Contains(':', StringComparison.Ordinal) || href.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            href = Uri.UnescapeDataString(href);
        }
        catch (UriFormatException)
        {
            return null;
        }
        if (href.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }
        var slash = basePath.LastIndexOf('/');
        var segments = new List<string>(slash < 0 ? [] : basePath[..slash].Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var segment in href.Split('/'))
        {
            switch (segment)
            {
                case "" or ".":
                    continue;
                case "..":
                    if (segments.Count == 0)
                    {
                        return null;
                    }
                    segments.RemoveAt(segments.Count - 1);
                    break;
                default:
                    segments.Add(segment);
                    break;
            }
        }
        return segments.Count == 0 ? null : string.Join('/', segments);
    }

    private sealed record ManifestItem(string Path, string MediaType, string Properties);

    private sealed record Package(Dictionary<string, ManifestItem> Manifest, List<string> Spine, bool FixedLayout, string? CoverPath, EpubMetadata Metadata);

    private static XmlReaderSettings StrictSettings(long maxCharacters) => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = maxCharacters,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    private static string? ReadRootFile(ZipArchiveEntry container)
    {
        using var reader = OpenXml(container, MaxContainerBytes, StrictSettings(MaxContainerBytes));
        try
        {
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "rootfile")
                {
                    var type = reader.GetAttribute("media-type");
                    var path = reader.GetAttribute("full-path");
                    if (!string.IsNullOrWhiteSpace(path) && (type is null || type == "application/oebps-package+xml"))
                    {
                        return Resolve("", path);
                    }
                }
            }
        }
        catch (XmlException exception)
        {
            throw new EpubException("container.xml is invalid: " + exception.Message, exception);
        }
        return null;
    }

    private static Package ReadPackage(ZipArchiveEntry entry, string opfPath)
    {
        var manifest = new Dictionary<string, ManifestItem>(StringComparer.Ordinal);
        var spine = new List<string>();
        var creators = new List<(string? Id, string Name, string? Role)>();
        var refinedRoles = new Dictionary<string, string>(StringComparer.Ordinal);
        var collections = new Dictionary<string, (string Name, string? Type, string? Position)>(StringComparer.Ordinal);
        var subjects = new List<string>();
        string? title = null, publisher = null, language = null, date = null, description = null, isbn = null, bareIsbn = null;
        string? calibreSeries = null, calibreIndex = null, coverId = null;
        var fixedLayout = false;
        var rightToLeft = false;

        using var reader = OpenXml(entry, MaxOpfBytes, StrictSettings(MaxOpfBytes * 2L));
        try
        {
            // ReadElementContentAsString leaves the reader on the node after the end tag: that node is the next one to look at,
            // not one to skip (metadata written without whitespace between elements would otherwise lose every second element)
            var positioned = false;
            while (positioned || reader.Read())
            {
                positioned = false;
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }
                var ns = reader.NamespaceURI;
                var name = reader.LocalName;
                if (ns == DcNamespace)
                {
                    var id = reader.GetAttribute("id");
                    var role = reader.GetAttribute("role", OpfNamespace) ?? reader.GetAttribute("role");
                    var scheme = reader.GetAttribute("scheme", OpfNamespace) ?? reader.GetAttribute("scheme");
                    var value = Text(reader.ReadElementContentAsString());
                    positioned = true;
                    if (value is null)
                    {
                        continue;
                    }
                    switch (name)
                    {
                        case "title": title ??= value; break;
                        case "creator" when creators.Count < 50: creators.Add((id, value, role)); break;
                        case "publisher": publisher ??= value; break;
                        case "language": language ??= value; break;
                        case "date": date ??= value; break;
                        case "description": description ??= Text(StripTags(value)); break;
                        case "subject" when subjects.Count < 50: subjects.Add(value); break;
                        case "identifier":
                            if (string.Equals(scheme, "ISBN", StringComparison.OrdinalIgnoreCase))
                            {
                                isbn ??= value;
                            }
                            else if (value.StartsWith("urn:isbn:", StringComparison.OrdinalIgnoreCase))
                            {
                                isbn ??= value["urn:isbn:".Length..];
                            }
                            else if (scheme is null && IsBareIsbn13(value))
                            {
                                // Publishers often write the ISBN as a plain identifier; used only when none is marked as one
                                bareIsbn ??= value;
                            }
                            break;
                    }
                    continue;
                }
                if (ns != OpfNamespace)
                {
                    continue;
                }
                switch (name)
                {
                    case "meta":
                    {
                        var metaName = reader.GetAttribute("name");
                        var property = reader.GetAttribute("property");
                        var refines = reader.GetAttribute("refines")?.TrimStart('#');
                        if (metaName is not null)
                        {
                            var content = Text(reader.GetAttribute("content") ?? "");
                            switch (metaName)
                            {
                                case "calibre:series": calibreSeries ??= content; break;
                                case "calibre:series_index": calibreIndex ??= content; break;
                                case "cover": coverId ??= content; break;
                            }
                            break;
                        }
                        var id = reader.GetAttribute("id");
                        string? value = null;
                        if (!reader.IsEmptyElement)
                        {
                            value = Text(reader.ReadElementContentAsString());
                            positioned = true;
                        }
                        if (value is null || property is null)
                        {
                            break;
                        }
                        switch (property)
                        {
                            case "rendition:layout":
                                fixedLayout |= value == "pre-paginated";
                                break;
                            case "role" when refines is not null:
                                refinedRoles.TryAdd(refines, value);
                                break;
                            case "belongs-to-collection" when id is not null && collections.Count < 50:
                                collections.TryAdd(id, (value, null, null));
                                break;
                            case "collection-type" when refines is not null && collections.TryGetValue(refines, out var c):
                                collections[refines] = c with { Type = value };
                                break;
                            case "group-position" when refines is not null && collections.TryGetValue(refines, out var g):
                                collections[refines] = g with { Position = value };
                                break;
                        }
                        break;
                    }
                    case "item" when manifest.Count < MaxManifestItems:
                    {
                        var id = reader.GetAttribute("id");
                        var href = reader.GetAttribute("href");
                        if (id is not null && href is not null && Resolve(opfPath, href) is { } path)
                        {
                            manifest.TryAdd(id, new ManifestItem(path, reader.GetAttribute("media-type") ?? "", reader.GetAttribute("properties") ?? ""));
                        }
                        break;
                    }
                    case "spine":
                        rightToLeft = reader.GetAttribute("page-progression-direction") == "rtl";
                        break;
                    case "itemref" when spine.Count < MaxSpineItems:
                        if (reader.GetAttribute("idref") is { } idref)
                        {
                            spine.Add(idref);
                        }
                        break;
                }
            }
        }
        catch (XmlException exception)
        {
            throw new EpubException("The package document is invalid: " + exception.Message, exception);
        }

        var coverPath = manifest.Values.FirstOrDefault(item => item.Properties.Split(' ').Contains("cover-image"))?.Path
            ?? (coverId is not null && manifest.TryGetValue(coverId, out var coverItem) && coverItem.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? coverItem.Path : null);
        var collection = collections.Values.FirstOrDefault(c => c.Type is null or "series");
        var metadata = new EpubMetadata
        {
            Title = title,
            Creators = creators.Select(c => new EpubCreator(c.Name, c.Role ?? (c.Id is not null && refinedRoles.TryGetValue(c.Id, out var r) ? r : null))).ToList(),
            Publisher = publisher,
            Language = language,
            Date = date,
            Description = description,
            Isbn = isbn ?? bareIsbn,
            Subjects = subjects,
            Series = calibreSeries ?? (collection.Name is { Length: > 0 } ? collection.Name : null),
            SeriesIndex = calibreSeries is not null ? calibreIndex : collection.Position,
            RightToLeft = rightToLeft,
        };
        if (spine.Count == 0)
        {
            throw new EpubException("The EPUB has no spine");
        }
        return new Package(manifest, spine, fixedLayout, coverPath, metadata);
    }

    /// <summary>The image references (<c>img@src</c>, SVG <c>image@href</c>) of an XHTML document and its visible text length</summary>
    private static (List<string> Images, int Text) InspectDocument(ZipArchiveEntry entry)
    {
        var images = new List<string>();
        var text = 0;
        if (entry.Length > MaxDocumentBytes)
        {
            return (images, int.MaxValue);
        }
        var settings = new XmlReaderSettings
        {
            // XHTML often starts with <!DOCTYPE html>: the DTD is skipped, entities are never expanded
            DtdProcessing = DtdProcessing.Ignore,
            XmlResolver = null,
            MaxCharactersInDocument = MaxDocumentBytes * 2L,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
        };
        try
        {
            using var reader = OpenXml(entry, MaxDocumentBytes, settings);
            var skipDepth = -1;
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        var name = reader.LocalName;
                        if (skipDepth < 0 && name is "head" or "script" or "style" && !reader.IsEmptyElement)
                        {
                            skipDepth = reader.Depth;
                        }
                        else if (name == "img" && reader.GetAttribute("src") is { } src && images.Count < 8)
                        {
                            images.Add(src);
                        }
                        else if (name == "image" && (reader.GetAttribute("href", XlinkNamespace) ?? reader.GetAttribute("href")) is { } href && images.Count < 8)
                        {
                            images.Add(href);
                        }
                        break;
                    case XmlNodeType.EndElement when skipDepth == reader.Depth:
                        skipDepth = -1;
                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA when skipDepth < 0:
                        foreach (var c in reader.Value)
                        {
                            if (!char.IsWhiteSpace(c))
                            {
                                text++;
                            }
                        }
                        break;
                }
                if (text > 10_000)
                {
                    break;
                }
            }
        }
        catch (XmlException)
        {
            // undeclared entities (&nbsp;), malformed markup: not a clean image page
            return (images, int.MaxValue);
        }
        return (images.Distinct(StringComparer.Ordinal).ToList(), text);
    }

    private static XmlReader OpenXml(ZipArchiveEntry entry, int maxBytes, XmlReaderSettings settings)
    {
        if (entry.Length > maxBytes)
        {
            throw new EpubException($"{entry.Name} is larger than {maxBytes} bytes");
        }
        using var stream = entry.Open();
        var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new EpubException($"{entry.Name} is larger than {maxBytes} bytes");
            }
            buffer.Write(chunk, 0, read);
        }
        buffer.Position = 0;
        return XmlReader.Create(buffer, settings);
    }

    /// <summary>An identifier that is nothing but an ISBN-13 (978/979, hyphens allowed, right check digit)</summary>
    private static bool IsBareIsbn13(string value)
    {
        Span<char> digits = stackalloc char[13];
        var count = 0;
        foreach (var c in value)
        {
            if (c == '-')
            {
                continue;
            }
            if (!char.IsAsciiDigit(c) || count == 13)
            {
                return false;
            }
            digits[count++] = c;
        }
        if (count != 13 || digits[0] != '9' || digits[1] != '7' || (digits[2] != '8' && digits[2] != '9'))
        {
            return false;
        }
        var sum = 0;
        for (var i = 0; i < 12; i++)
        {
            sum += (digits[i] - '0') * (i % 2 == 0 ? 1 : 3);
        }
        return digits[12] - '0' == (10 - sum % 10) % 10;
    }

    private static bool IsXhtml(string mediaType) => mediaType is "application/xhtml+xml" or "text/html" or "image/svg+xml";

    private static string? Text(string value) => value.Length == 0 ? null : CleanText(value.Length > MaxText * 4 ? value[..(MaxText * 4)] : value);

    /// <summary>Trimmed, control and format characters replaced by spaces, at most 500 characters; null when empty</summary>
    private static string? CleanText(string value)
    {
        var builder = new StringBuilder(Math.Min(value.Length, 500));
        foreach (var c in value)
        {
            if (builder.Length >= 500)
            {
                break;
            }
            builder.Append(char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format ? ' ' : c);
        }
        var text = builder.ToString().Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>Descriptions are often HTML: drop the tags (the client never renders it as markup)</summary>
    private static string StripTags(string value)
    {
        var builder = new StringBuilder(value.Length);
        var inTag = false;
        foreach (var c in value)
        {
            if (c == '<')
            {
                inTag = true;
            }
            else if (c == '>')
            {
                inTag = false;
                builder.Append(' ');
            }
            else if (!inTag)
            {
                builder.Append(c);
            }
        }
        return string.Join(' ', builder.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
