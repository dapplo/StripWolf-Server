using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace StripWolf.Server.Tests.Shared;

/// <summary>
/// A tiny PDF writer for test fixtures (compiled into the tests and the e2e library generator): image pages that embed JPEGs
/// unchanged (DCTDecode), text pages in a base-14 font, vector pages, an outline, an information dictionary, and broken or hostile
/// variants. Objects are numbered in the order they are added; the cross-reference table is computed from the byte offsets.
/// </summary>
public sealed class TestPdfWriter
{
    private readonly List<byte[]?> _objects = [];

    /// <summary>Reserves an object number (filled later with <see cref="Set"/>)</summary>
    public int Reserve()
    {
        _objects.Add(null);
        return _objects.Count;
    }

    public int Add(string body, byte[]? stream = null)
    {
        var number = Reserve();
        Set(number, body, stream);
        return number;
    }

    public void Set(int number, string body, byte[]? stream = null)
    {
        using var buffer = new MemoryStream();
        Write(buffer, $"{number} 0 obj\n");
        if (stream is null)
        {
            Write(buffer, body + "\nendobj\n");
        }
        else
        {
            Write(buffer, body.TrimEnd().TrimEnd('>').TrimEnd('>') + $" /Length {stream.Length} >>\nstream\n");
            buffer.Write(stream);
            Write(buffer, "\nendstream\nendobj\n");
        }
        _objects[number - 1] = buffer.ToArray();
    }

    /// <summary>The file: header, objects, xref, trailer (<paramref name="trailerExtra"/> e.g. <c>/Info 9 0 R</c>)</summary>
    public byte[] Build(int root, string trailerExtra = "")
    {
        using var output = new MemoryStream();
        Write(output, "%PDF-1.7\n%âãÏÓ\n");
        var offsets = new List<long>();
        foreach (var bytes in _objects)
        {
            offsets.Add(output.Position);
            output.Write(bytes ?? throw new InvalidOperationException("An object was reserved but not set"));
        }
        var xref = output.Position;
        var table = new StringBuilder();
        table.Append(CultureInfo.InvariantCulture, $"xref\n0 {_objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            table.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }
        table.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {_objects.Count + 1} /Root {root} 0 R {trailerExtra} >>\nstartxref\n{xref}\n%%EOF\n");
        Write(output, table.ToString());
        return output.ToArray();
    }

    /// <summary>A PDF literal string with the special characters escaped (ASCII only; others become UTF-16BE hex)</summary>
    public static string Text(string value)
    {
        if (value.Any(c => c > 126))
        {
            return "<FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(value)) + ">";
        }
        return "(" + value.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)") + ")";
    }

    private static void Write(Stream stream, string text) => stream.Write(Encoding.Latin1.GetBytes(text));
}

/// <summary>An outline entry of a generated PDF: title, 0-based page, children</summary>
public sealed record TestOutline(string Title, int Page, IReadOnlyList<TestOutline>? Children = null);

/// <summary>Generated PDFs</summary>
public static class TestPdf
{
    /// <summary>
    /// One page per JPEG, the image covering the page exactly (72 dpi: a 600×900 JPEG makes a 600×900 pt page), so every page can
    /// be passed through; with an optional information dictionary and outline
    /// </summary>
    public static byte[] Images(IReadOnlyList<(byte[] Jpeg, int Width, int Height)> pages, string? title = null, string? author = null,
        IReadOnlyList<TestOutline>? outline = null, string? subject = null, string? keywords = null)
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pagesNode = pdf.Reserve();
        var pageNumbers = new List<int>();
        foreach (var (jpeg, width, height) in pages)
        {
            var image = pdf.Add($"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode >>", jpeg);
            var content = pdf.Add("<< >>", Encoding.ASCII.GetBytes($"q {width} 0 0 {height} 0 0 cm /Im0 Do Q"));
            pageNumbers.Add(pdf.Add($"<< /Type /Page /Parent {pagesNode} 0 R /MediaBox [0 0 {width} {height}] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>"));
        }
        return Finish(pdf, catalog, pagesNode, pageNumbers, title, author, outline, subject, keywords);
    }

    /// <summary>
    /// Scanned pages: each JPEG covers the page; with <paramref name="ocrLayer"/> an invisible text layer (render mode 3, as scanner
    /// software writes it) of 30 lines lies under it; with <paramref name="strips"/> the picture is drawn as that many horizontal strips
    /// (the same JPEG squeezed into each band, enough for the classification); <paramref name="lettering"/> gives page <c>i</c> that
    /// many short lines of visible text over the picture (the balloons of a digital comic, 16 characters a line, scattered), and
    /// <paramref name="runningText"/> that many lines of running text across the page (an afterword over a background picture)
    /// </summary>
    public static byte[] Scans(IReadOnlyList<(byte[] Jpeg, int Width, int Height)> pages, bool ocrLayer, int strips = 1, IReadOnlyList<int>? lettering = null,
        IReadOnlyList<int>? runningText = null)
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pagesNode = pdf.Reserve();
        var font = pdf.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var pageNumbers = new List<int>();
        for (var index = 0; index < pages.Count; index++)
        {
            var (jpeg, width, height) = pages[index];
            var image = pdf.Add($"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode >>", jpeg);
            var content = new StringBuilder();
            var band = height / strips;
            for (var s = 0; s < strips; s++)
            {
                content.Append(CultureInfo.InvariantCulture, $"q {width} 0 0 {band} 0 {s * band} cm /Im0 Do Q\n");
            }
            if (ocrLayer)
            {
                content.Append(CultureInfo.InvariantCulture, $"BT 3 Tr /F1 11 Tf 20 {height - 30} Td 14 TL\n");
                for (var line = 0; line < 30; line++)
                {
                    content.Append("(POW! The hero leaps across the rooftops, speech balloon text read by OCR.) '\n");
                }
                content.Append("ET");
            }
            if (lettering is not null && index < lettering.Count && lettering[index] > 0)
            {
                // balloons: a few short lines each, spread over the page
                for (var line = 0; line < lettering[index]; line++)
                {
                    var x = 20 + line % 3 * (width / 3);
                    var y = height - 40 - line / 3 * 30;
                    content.Append(CultureInfo.InvariantCulture, $"\nBT /F1 9 Tf {x} {y} Td (GET OUT OF HERE!) Tj ET");
                }
            }
            if (runningText is not null && index < runningText.Count && runningText[index] > 0)
            {
                content.Append(CultureInfo.InvariantCulture, $"\nBT /F1 11 Tf 40 {height / 2} Td 14 TL\n");
                for (var line = 0; line < runningText[index]; line++)
                {
                    content.Append("(It was the summer the old studio closed, and nobody in town would say why it happened.) '\n");
                }
                content.Append("ET");
            }
            var stream = pdf.Add("<< >>", Encoding.ASCII.GetBytes(content.ToString()));
            pageNumbers.Add(pdf.Add($"<< /Type /Page /Parent {pagesNode} 0 R /MediaBox [0 0 {width} {height}] /Resources << /XObject << /Im0 {image} 0 R >> /Font << /F1 {font} 0 R >> >> /Contents {stream} 0 R >>"));
        }
        return Finish(pdf, catalog, pagesNode, pageNumbers, null, null, null);
    }

    /// <summary>
    /// Scans fitted to US Letter pages (612×792 pt) with margins, as some scan tools write them: each JPEG is drawn
    /// <paramref name="drawWidth"/>×<paramref name="drawHeight"/> pt, centered (Robin's "Batman vs Punisher": 491×756 on Letter)
    /// </summary>
    public static byte[] FittedScans(IReadOnlyList<(byte[] Jpeg, int Width, int Height)> pages, double drawWidth, double drawHeight)
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pagesNode = pdf.Reserve();
        var pageNumbers = new List<int>();
        foreach (var (jpeg, width, height) in pages)
        {
            var image = pdf.Add($"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode >>", jpeg);
            var content = pdf.Add("<< >>", Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture,
                $"q {drawWidth} 0 0 {drawHeight} {(612 - drawWidth) / 2} {(792 - drawHeight) / 2} cm /Im0 Do Q")));
            pageNumbers.Add(pdf.Add($"<< /Type /Page /Parent {pagesNode} 0 R /MediaBox [0 0 612 792] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>"));
        }
        return Finish(pdf, catalog, pagesNode, pageNumbers, null, null, null);
    }

    /// <summary>Text pages (A4-ish, Helvetica, <paramref name="linesPerPage"/> lines of prose each)</summary>
    public static byte[] Text(int pageCount, int linesPerPage = 40, string? title = null, IReadOnlyList<TestOutline>? outline = null)
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pagesNode = pdf.Reserve();
        var font = pdf.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var pageNumbers = new List<int>();
        for (var p = 0; p < pageCount; p++)
        {
            var content = new StringBuilder("BT /F1 11 Tf 56 780 Td 14 TL\n");
            for (var line = 0; line < linesPerPage; line++)
            {
                content.Append(CultureInfo.InvariantCulture, $"(Page {p + 1}, line {line + 1}: the quick brown fox jumps over the lazy dog again.) '\n");
            }
            content.Append("ET");
            var stream = pdf.Add("<< >>", Encoding.ASCII.GetBytes(content.ToString()));
            pageNumbers.Add(pdf.Add($"<< /Type /Page /Parent {pagesNode} 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {stream} 0 R >>"));
        }
        return Finish(pdf, catalog, pagesNode, pageNumbers, title, null, outline);
    }

    /// <summary>Pages of vector drawing only (filled rectangles and curves, no text, no images): costs real rendering work</summary>
    public static byte[] Vector(int pageCount, int shapesPerPage = 400)
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pagesNode = pdf.Reserve();
        var pageNumbers = new List<int>();
        var random = new Random(42);
        for (var p = 0; p < pageCount; p++)
        {
            var content = new StringBuilder();
            for (var s = 0; s < shapesPerPage; s++)
            {
                var (r, g, b) = (random.NextDouble(), random.NextDouble(), random.NextDouble());
                var (x, y) = (random.Next(0, 560), random.Next(0, 800));
                content.Append(CultureInfo.InvariantCulture, $"{r:0.00} {g:0.00} {b:0.00} rg {x} {y} m {x + 40} {y + 80} {x + 90} {y - 30} {x + 30} {y + 20} c h f\n");
            }
            var stream = pdf.Add("<< >>", Encoding.ASCII.GetBytes(content.ToString()));
            pageNumbers.Add(pdf.Add($"<< /Type /Page /Parent {pagesNode} 0 R /MediaBox [0 0 595 842] /Contents {stream} 0 R >>"));
        }
        return Finish(pdf, catalog, pagesNode, pageNumbers, null, null, null);
    }

    /// <summary>Many pages sharing one content stream (the page tree itself is the cost)</summary>
    public static byte[] ManyPages(int pageCount)
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pagesNode = pdf.Reserve();
        var content = pdf.Add("<< >>", "0 0 1 rg 10 10 100 100 re f"u8.ToArray());
        var pageNumbers = new List<int>();
        for (var p = 0; p < pageCount; p++)
        {
            pageNumbers.Add(pdf.Add($"<< /Type /Page /Parent {pagesNode} 0 R /MediaBox [0 0 200 300] /Contents {content} 0 R >>"));
        }
        return Finish(pdf, catalog, pagesNode, pageNumbers, null, null, null);
    }

    /// <summary>One page with an enormous declared size (MediaBox 14 400 × 14 400 pt, the PDF maximum) and a 1×1 JPEG stretched over it</summary>
    public static byte[] HugePage(byte[] jpeg1x1)
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pagesNode = pdf.Reserve();
        var image = pdf.Add("<< /Type /XObject /Subtype /Image /Width 1 /Height 1 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode >>", jpeg1x1);
        var content = pdf.Add("<< >>", "q 14400 0 0 14400 0 0 cm /Im0 Do Q 1 0 0 rg 0 0 7200 7200 re f"u8.ToArray());
        var page = pdf.Add($"<< /Type /Page /Parent {pagesNode} 0 R /MediaBox [0 0 14400 14400] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>");
        return Finish(pdf, catalog, pagesNode, [page], null, null, null);
    }

    /// <summary>A page whose image declares 60 000 × 60 000 pixels (a decompression bomb: only a few bytes of data)</summary>
    public static byte[] HugeImage()
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pagesNode = pdf.Reserve();
        var image = pdf.Add("<< /Type /XObject /Subtype /Image /Width 60000 /Height 60000 /ColorSpace /DeviceGray /BitsPerComponent 8 >>", new byte[16]);
        var content = pdf.Add("<< >>", "q 500 0 0 700 0 0 cm /Im0 Do Q"u8.ToArray());
        var page = pdf.Add($"<< /Type /Page /Parent {pagesNode} 0 R /MediaBox [0 0 500 700] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>");
        return Finish(pdf, catalog, pagesNode, [page], null, null, null);
    }

    /// <summary>A page that is one uncompressed grey image of the given size (PDFium has to decode it in full)</summary>
    public static byte[] RawGrayImage(int width, int height)
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pagesNode = pdf.Reserve();
        var image = pdf.Add($"<< /Type /XObject /Subtype /Image /Width {width} /Height {height} /ColorSpace /DeviceGray /BitsPerComponent 8 >>", new byte[width * height]);
        var content = pdf.Add("<< >>", Encoding.ASCII.GetBytes($"q {width} 0 0 {height} 0 0 cm /Im0 Do Q"));
        var page = pdf.Add($"<< /Type /Page /Parent {pagesNode} 0 R /MediaBox [0 0 {width} {height}] /Resources << /XObject << /Im0 {image} 0 R >> >> /Contents {content} 0 R >>");
        return Finish(pdf, catalog, pagesNode, [page], null, null, null);
    }

    /// <summary>A PDF whose trailer names a Standard security handler with keys that do not match the empty user password</summary>
    public static byte[] Encrypted()
    {
        var pdf = new TestPdfWriter();
        var catalog = pdf.Reserve();
        var pagesNode = pdf.Reserve();
        var page = pdf.Add($"<< /Type /Page /Parent {pagesNode} 0 R /MediaBox [0 0 200 300] >>");
        pdf.Set(catalog, $"<< /Type /Catalog /Pages {pagesNode} 0 R >>");
        pdf.Set(pagesNode, $"<< /Type /Pages /Kids [{page} 0 R] /Count 1 >>");
        var key = new string('A', 64);
        var encrypt = pdf.Add($"<< /Filter /Standard /V 1 /R 2 /O <{key}> /U <{key}> /P -4 >>");
        return pdf.Build(catalog, $"/Encrypt {encrypt} 0 R /ID [<00112233445566778899AABBCCDDEEFF> <00112233445566778899AABBCCDDEEFF>]");
    }

    private static byte[] Finish(TestPdfWriter pdf, int catalog, int pagesNode, List<int> pages, string? title, string? author, IReadOnlyList<TestOutline>? outline,
        string? subject = null, string? keywords = null)
    {
        var outlineRef = outline is { Count: > 0 } ? $" /Outlines {WriteOutline(pdf, outline, pages)} 0 R /PageMode /UseOutlines" : "";
        pdf.Set(catalog, $"<< /Type /Catalog /Pages {pagesNode} 0 R{outlineRef} >>");
        pdf.Set(pagesNode, $"<< /Type /Pages /Kids [{string.Join(' ', pages.Select(p => p + " 0 R"))}] /Count {pages.Count} >>");
        var info = "";
        if (title is not null || author is not null || subject is not null || keywords is not null)
        {
            var entries = (title is null ? "" : " /Title " + TestPdfWriter.Text(title)) + (author is null ? "" : " /Author " + TestPdfWriter.Text(author))
                + (subject is null ? "" : " /Subject " + TestPdfWriter.Text(subject)) + (keywords is null ? "" : " /Keywords " + TestPdfWriter.Text(keywords));
            info = $"/Info {pdf.Add("<<" + entries + " /Producer (StripWolf tests) >>")} 0 R";
        }
        return pdf.Build(catalog, info);
    }

    private static int WriteOutline(TestPdfWriter pdf, IReadOnlyList<TestOutline> items, List<int> pages)
    {
        var root = pdf.Reserve();
        var (first, last, count) = WriteLevel(pdf, items, root, pages);
        pdf.Set(root, $"<< /Type /Outlines /First {first} 0 R /Last {last} 0 R /Count {count} >>");
        return root;
    }

    private static (int First, int Last, int Count) WriteLevel(TestPdfWriter pdf, IReadOnlyList<TestOutline> items, int parent, List<int> pages)
    {
        var numbers = items.Select(_ => pdf.Reserve()).ToList();
        var total = items.Count;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var body = new StringBuilder($"<< /Title {TestPdfWriter.Text(item.Title)} /Parent {parent} 0 R /Dest [{pages[item.Page]} 0 R /Fit]");
            if (i > 0)
            {
                body.Append(CultureInfo.InvariantCulture, $" /Prev {numbers[i - 1]} 0 R");
            }
            if (i < items.Count - 1)
            {
                body.Append(CultureInfo.InvariantCulture, $" /Next {numbers[i + 1]} 0 R");
            }
            if (item.Children is { Count: > 0 } children)
            {
                var (first, last, count) = WriteLevel(pdf, children, numbers[i], pages);
                body.Append(CultureInfo.InvariantCulture, $" /First {first} 0 R /Last {last} 0 R /Count {count}");
                total += count;
            }
            pdf.Set(numbers[i], body + " >>");
        }
        return (numbers[0], numbers[^1], total);
    }
}

/// <summary>Generated EPUBs (ZIP with mimetype, container.xml, an OPF package and XHTML documents)</summary>
public static class TestEpub
{
    public const string Container = """
        <?xml version="1.0" encoding="UTF-8"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
          <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
        </container>
        """;

    /// <summary>
    /// A comic: one XHTML document per image (<c>&lt;img&gt;</c> or SVG <c>&lt;image&gt;</c>), optionally fixed layout, with
    /// Calibre series metadata
    /// </summary>
    public static byte[] Comic(IReadOnlyList<byte[]> images, bool fixedLayout, string title = "Epub Comic", string? series = null, string? seriesIndex = null,
        bool svg = false, string extension = "jpg", string mediaType = "image/jpeg")
    {
        var manifest = new StringBuilder();
        var spine = new StringBuilder();
        var files = new List<(string Name, byte[] Data)>();
        for (var i = 0; i < images.Count; i++)
        {
            var image = $"images/p{i + 1}.{extension}";
            var page = $"pages/page{i + 1}.xhtml";
            files.Add(("OEBPS/" + image, images[i]));
            var body = svg
                ? $"""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 600 900"><image width="600" height="900" xlink:href="../{image}"/></svg>"""
                : $"""<div><img src="../{image.Replace(" ", "%20", StringComparison.Ordinal)}" alt=""/></div>""";
            files.Add(("OEBPS/" + page, Encoding.UTF8.GetBytes($"""
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE html>
                <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Page {i + 1}</title><style>img {"{"} width: 100% {"}"}</style></head>
                <body>{body}</body></html>
                """)));
            manifest.Append(CultureInfo.InvariantCulture, $"""<item id="img{i}" href="{image}" media-type="{mediaType}"{(i == 0 ? " properties=\"cover-image\"" : "")}/>""").Append('\n');
            manifest.Append(CultureInfo.InvariantCulture, $"""<item id="page{i}" href="{page}" media-type="application/xhtml+xml"{(svg ? " properties=\"svg\"" : "")}/>""").Append('\n');
            spine.Append(CultureInfo.InvariantCulture, $"""<itemref idref="page{i}"/>""").Append('\n');
        }
        var seriesMeta = series is null ? "" : $"""
            <meta name="calibre:series" content="{series}"/>
            <meta name="calibre:series_index" content="{seriesIndex ?? "1"}"/>
            """;
        var opf = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">
                <dc:identifier id="id">urn:uuid:12345678-1234-1234-1234-123456789abc</dc:identifier>
                <dc:title>{title}</dc:title>
                <dc:creator id="c1">Ada Artist</dc:creator>
                <meta refines="#c1" property="role" scheme="marc:relators">ill</meta>
                <dc:creator>Wes Writer</dc:creator>
                <dc:publisher>Epub Press</dc:publisher>
                <dc:language>en</dc:language>
                <dc:date>2021-05-04</dc:date>
                <dc:description>An image comic in an EPUB.</dc:description>
                {(fixedLayout ? "<meta property=\"rendition:layout\">pre-paginated</meta>" : "")}
                {seriesMeta}
              </metadata>
              <manifest>
                <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                {manifest}
              </manifest>
              <spine page-progression-direction="ltr">
                {spine}
              </spine>
            </package>
            """;
        files.Add(("OEBPS/nav.xhtml", Encoding.UTF8.GetBytes("""<?xml version="1.0" encoding="UTF-8"?><html xmlns="http://www.w3.org/1999/xhtml"><head><title>Nav</title></head><body><nav><ol><li><a href="pages/page1.xhtml">Start</a></li></ol></nav></body></html>""")));
        return Zip([("META-INF/container.xml", Encoding.UTF8.GetBytes(Container)), ("OEBPS/content.opf", Encoding.UTF8.GetBytes(opf)), .. files]);
    }

    /// <summary>A novel: chapters of reflowable text (with an entity in a DOCTYPE-less XHTML) and a cover image</summary>
    public static byte[] Novel(int chapters, byte[]? cover = null, string title = "A Text Novel")
    {
        var manifest = new StringBuilder();
        var spine = new StringBuilder();
        var files = new List<(string Name, byte[] Data)>();
        for (var c = 1; c <= chapters; c++)
        {
            var text = string.Concat(Enumerable.Repeat($"<p>Chapter {c}. It was a dark and stormy night; the rain fell in torrents, except at occasional intervals.</p>", 30));
            files.Add(($"OEBPS/ch{c}.xhtml", Encoding.UTF8.GetBytes($"""<?xml version="1.0" encoding="UTF-8"?><html xmlns="http://www.w3.org/1999/xhtml"><head><title>Chapter {c}</title></head><body><h1>Chapter {c}</h1>{text}</body></html>""")));
            manifest.Append(CultureInfo.InvariantCulture, $"""<item id="ch{c}" href="ch{c}.xhtml" media-type="application/xhtml+xml"/>""");
            spine.Append(CultureInfo.InvariantCulture, $"""<itemref idref="ch{c}"/>""");
        }
        var coverMeta = "";
        if (cover is not null)
        {
            files.Add(("OEBPS/cover.jpg", cover));
            manifest.Append("""<item id="cover" href="cover.jpg" media-type="image/jpeg"/>""");
            coverMeta = """<meta name="cover" content="cover"/>""";
        }
        var opf = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="2.0" unique-identifier="id">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:opf="http://www.idpf.org/2007/opf">
                <dc:identifier id="id" opf:scheme="ISBN">978-0-306-40615-7</dc:identifier>
                <dc:title>{title}</dc:title>
                <dc:creator opf:role="aut">Nora Novelist</dc:creator>
                <dc:language>de</dc:language>
                {coverMeta}
              </metadata>
              <manifest>{manifest}</manifest>
              <spine>{spine}</spine>
            </package>
            """;
        return Zip([("META-INF/container.xml", Encoding.UTF8.GetBytes(Container)), ("OEBPS/content.opf", Encoding.UTF8.GetBytes(opf)), .. files]);
    }

    /// <summary>An EPUB ZIP with the uncompressed mimetype entry first, then the given entries (deflated)</summary>
    public static byte[] Zip(IEnumerable<(string Name, byte[] Data)> entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var mimetype = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
            using (var stream = mimetype.Open())
            {
                stream.Write("application/epub+zip"u8);
            }
            foreach (var (name, data) in entries)
            {
                using var stream = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                stream.Write(data);
            }
        }
        return buffer.ToArray();
    }
}
