using System.IO.Compression;
using System.Text;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Server.Tests.Shared;

// Generates the E2E library: dotnet run -- <root> <kidsRoot> <fixturesDir>
// Files for the upload step go to upload-src next to <root> (never inside a library); PDFs and EPUBs for the document steps
// go to docs next to <root> (a library of their own), solid RAR/7z archives to solid next to <root>
var root = args[0];
var kids = args[1];
var fixtures = args[2];
Directory.CreateDirectory(root);
Directory.CreateDirectory(kids);

string[] Font5x7 = [
    "01110,10001,10011,10101,11001,10001,01110", // 0
    "00100,01100,00100,00100,00100,00100,01110",
    "01110,10001,00001,00010,00100,01000,11111",
    "11110,00001,00001,01110,00001,00001,11110",
    "00010,00110,01010,10010,11111,00010,00010",
    "11111,10000,11110,00001,00001,10001,01110",
    "00110,01000,10000,11110,10001,10001,01110",
    "11111,00001,00010,00100,01000,01000,01000",
    "01110,10001,10001,01110,10001,10001,01110",
    "01110,10001,10001,01111,00001,00010,01100", // 9
];

void DrawNumber(Image<Rgb24> image, string digits, int x, int y, int scale, Rgb24 color)
{
    foreach (var ch in digits)
    {
        if (ch is >= '0' and <= '9')
        {
            var rows = Font5x7[ch - '0'].Split(',');
            for (var r = 0; r < 7; r++)
                for (var c = 0; c < 5; c++)
                    if (rows[r][c] == '1')
                        for (var dy = 0; dy < scale; dy++)
                            for (var dx = 0; dx < scale; dx++)
                            {
                                var px = x + c * scale + dx; var py = y + r * scale + dy;
                                if (px < image.Width && py < image.Height) image[px, py] = color;
                            }
        }
        x += 6 * scale;
    }
}

byte[] Page(int series, int book, int page, bool spread)
{
    var width = spread ? 1600 : 800;
    var height = 1200;
    var hue = (series * 67 + book * 23 + page * 11) % 360;
    var background = new Rgb24((byte)(120 + hue % 100), (byte)(80 + (hue * 3) % 120), (byte)(90 + (hue * 7) % 140));
    using var image = new Image<Rgb24>(width, height);
    for (var yy = 0; yy < height; yy++) for (var xx = 0; xx < width; xx++) image[xx, yy] = background;
    // frame and panels
    var ink = new Rgb24(20, 20, 30);
    for (var x = 0; x < width; x++) { for (var t = 0; t < 8; t++) { image[x, t] = ink; image[x, height - 1 - t] = ink; } }
    for (var y = 0; y < height; y++) { for (var t = 0; t < 8; t++) { image[t, y] = ink; image[width - 1 - t, y] = ink; } }
    for (var x = 0; x < width; x++) for (var t = 0; t < 4; t++) image[x, height / 2 + t] = ink;
    DrawNumber(image, page.ToString("00"), 60, 80, 40, ink);
    DrawNumber(image, $"{series}{book:00}", 60, height / 2 + 60, 18, new Rgb24(250, 250, 250));
    using var stream = new MemoryStream();
    image.SaveAsJpeg(stream, new JpegEncoder { Quality = 70 });
    return stream.ToArray();
}

void WriteCbz(string path, string comicInfo, int series, int book, int pages, Func<int, bool> spread)
{
    using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
    var info = zip.CreateEntry("ComicInfo.xml");
    using (var writer = new StreamWriter(info.Open(), new UTF8Encoding(false))) writer.Write(comicInfo);
    for (var p = 1; p <= pages; p++)
    {
        var entry = zip.CreateEntry($"page {p}.jpg", CompressionLevel.NoCompression);
        using var s = entry.Open();
        s.Write(Page(series, book, p, spread(p)));
    }
}

string Info(string series, int number, string title, string summary, string writer, string genre, string publisher, int year,
    string? manga = null, string? arc = null, int? arcNumber = null, string? group = null, string language = "en", int? count = null, string extra = "") => $"""
    <?xml version="1.0" encoding="utf-8"?>
    <ComicInfo xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
      <Title>{title}</Title>
      <Series>{series}</Series>
      <Number>{number}</Number>
      {(count is null ? "" : $"<Count>{count}</Count>")}
      <Summary>{summary}</Summary>
      <Year>{year}</Year>
      <Month>{(number % 12) + 1}</Month>
      <Writer>{writer}</Writer>
      <Penciller>Petra Pen</Penciller>
      <Publisher>{publisher}</Publisher>
      <Genre>{genre}</Genre>
      <LanguageISO>{language}</LanguageISO>
      {(manga is null ? "" : $"<Manga>{manga}</Manga>")}
      {(arc is null ? "" : $"<StoryArc>{arc}</StoryArc><StoryArcNumber>{arcNumber}</StoryArcNumber>")}
      {(group is null ? "" : $"<SeriesGroup>{group}</SeriesGroup>")}
      {extra}
    </ComicInfo>
    """;

// Quiet Harbor 002 (18 pages, page 10 landscape): every other ComicInfo element and a <Pages> list with types, a declared double
// page (6, portrait), a Deleted page (7), an advertisement (4), bookmarks (2, 3, 12) and a FrontCover that is not the first image (2)
const string HarborExtra = """
      <Imprint>Nordlicht Noir</Imprint>
      <Format>Trade Paperback</Format>
      <Notes>Tagged for the end-to-end run.</Notes>
      <ScanInformation>Generated, 800x1200</ScanInformation>
      <CommunityRating>4.5</CommunityRating>
      <BlackAndWhite>No</BlackAndWhite>
      <Characters>Ada Harbor, Old Fisher</Characters>
      <Teams>Harbor Watch</Teams>
      <Locations>Nordhafen, Lighthouse Point</Locations>
      <MainCharacterOrTeam>Ada Harbor</MainCharacterOrTeam>
      <Review>A quiet, moving story.</Review>
      <PageCount>18</PageCount>
      <Pages>
        <Page Image="0" Type="InnerCover" />
        <Page Image="1" Type="FrontCover" Bookmark="Cover" />
        <Page Image="2" Type="Story" Bookmark="Chapter One: The Storm" />
        <Page Image="3" Type="Advertisement" />
        <Page Image="5" Type="Story" DoublePage="True" />
        <Page Image="6" Type="Deleted" />
        <Page Image="11" Type="Story" Bookmark="Chapter Two: Calm Water" />
        <Page Image="15" Type="Letters Editorial" />
        <Page Image="17" Type="BackCover" />
        <Page Image="99" Type="Story" Bookmark="out of range, ignored" />
      </Pages>
    """;

var plan = new[]
{
    (Folder: "The Long Voyage of the Starship Wolfhound - Collected Edition", Books: 5, Pages: 14, Manga: (string?)null, Arc: true, Group: true, Lang: "en", Writer: "Ada Long-Name", Genre: "Science Fiction, Adventure", Publisher: "Wolf Press", Year: 2019),
    (Folder: "Moonlit Blade", Books: 4, Pages: 16, Manga: "YesAndRightToLeft", Arc: false, Group: false, Lang: "ja", Writer: "Hiro Tanaka", Genre: "Action, Fantasy", Publisher: "Kaze Comics", Year: 2021),
    (Folder: "Paper Kites", Books: 6, Pages: 12, Manga: (string?)null, Arc: true, Group: false, Lang: "en", Writer: "Mia Paper", Genre: "Slice of Life", Publisher: "Wolf Press", Year: 2022),
    (Folder: "Quiet Harbor", Books: 4, Pages: 20, Manga: (string?)null, Arc: false, Group: true, Lang: "de", Writer: "Jonas Hafen", Genre: "Drama", Publisher: "Nordlicht", Year: 2018),
};
for (var s = 0; s < plan.Length; s++)
{
    var p = plan[s];
    var dir = Path.Combine(root, p.Folder);
    Directory.CreateDirectory(dir);
    for (var b = 1; b <= p.Books; b++)
    {
        var title = b == 3 && s == 0 ? "An Extraordinarily Long Chapter Title That Keeps Going To Test Wrapping" : $"Chapter {b}";
        var info = Info(p.Folder == "Moonlit Blade" ? "Moonlit Blade" : p.Folder, b, title,
            $"Summary of {p.Folder} #{b}: our heroes face trial number {b}.", p.Writer, p.Genre, p.Publisher, p.Year + b / 3,
            p.Manga, p.Arc ? "The Grand Crossover" : null, p.Arc ? s * 10 + b : null, p.Group ? "Wolf Universe" : null, p.Lang, p.Books,
            s == 3 && b == 2 ? HarborExtra : "");
        // landscape spreads in Paper Kites (pages 5 and 9) and Quiet Harbor (page 10)
        Func<int, bool> spread = s == 2 ? (n => n is 5 or 9) : s == 3 ? (n => n == 10) : (_ => false);
        WriteCbz(Path.Combine(dir, $"{p.Folder} {b:000}.cbz"), info, s + 1, b, p.Pages - (b % 3), spread);
    }
}
// RAR fixture (no ComicInfo) and an unsupported PDF
Directory.CreateDirectory(Path.Combine(root, "Fixture Comics"));
File.Copy(Path.Combine(fixtures, "comic.cbr"), Path.Combine(root, "Fixture Comics", "Fixture 01.cbr"), true);
File.Copy(Path.Combine(fixtures, "comic.cb7"), Path.Combine(root, "Fixture Comics", "Fixture 02.cb7"), true);
File.WriteAllText(Path.Combine(root, "Manual.pdf"), "%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj\n2 0 obj<</Type/Pages/Count 0/Kids[]>>endobj\ntrailer<</Root 1 0 R>>\n%%EOF\n");

// second library for the restricted user
var kidsDir = Path.Combine(kids, "Little Wolf");
Directory.CreateDirectory(kidsDir);
for (var b = 1; b <= 2; b++)
{
    WriteCbz(Path.Combine(kidsDir, $"Little Wolf {b:00}.cbz"),
        Info("Little Wolf", b, $"Little Wolf {b}", "A story for kids.", "Kim Kid", "Kids", "Tiny Press", 2023), 9, b, 8, _ => false);
}
// local artwork: a series poster next to the books (Komga's importLocalArtwork, on by default)
File.WriteAllBytes(Path.Combine(kidsDir, "cover.jpg"), Page(9, 0, 0, false));
// files the upload step sends through the browser: a ~30 MB comic (noise pages do not compress), a small replacement,
// a text file the client refuses by name and a "comic" the server refuses by content
var uploadSource = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar))!, "upload-src");
Directory.CreateDirectory(uploadSource);
var random = new Random(42);
byte[] NoisePage(int page)
{
    using var image = new Image<Rgb24>(1000, 1500);
    var row = new byte[image.Width * 3];
    for (var y = 0; y < image.Height; y++)
    {
        random.NextBytes(row);
        for (var x = 0; x < image.Width; x++) image[x, y] = new Rgb24(row[x * 3], row[x * 3 + 1], row[x * 3 + 2]);
    }
    DrawNumber(image, page.ToString("00"), 60, 80, 40, new Rgb24(250, 250, 250));
    using var stream = new MemoryStream();
    image.SaveAsJpeg(stream, new JpegEncoder { Quality = 90 });
    return stream.ToArray();
}
var bigPath = Path.Combine(uploadSource, "Big Upload 01.cbz");
using (var zip = ZipFile.Open(bigPath, ZipArchiveMode.Create))
{
    long written = 0;
    for (var p = 1; written < 30L * 1024 * 1024; p++)
    {
        var bytes = NoisePage(p);
        var entry = zip.CreateEntry($"page {p:000}.jpg", CompressionLevel.NoCompression);
        using (var s = entry.Open()) s.Write(bytes);
        written += bytes.Length;
    }
}
WriteCbz(Path.Combine(uploadSource, "replacement.cbz"), Info("Replacement", 1, "Replacement", "A replacement file.", "Rita Re", "Drama", "Upload Press", 2024), 7, 1, 4, _ => false);
File.WriteAllText(Path.Combine(uploadSource, "notes.txt"), "Not a comic.\n");
File.WriteAllText(Path.Combine(uploadSource, "not-a-comic.cbz"), "<html><body>Not a comic either</body></html>\n");

// the document library: a comic PDF (JPEG pages, an outline), a text PDF, a comic EPUB (fixed layout) and a text EPUB
var docs = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar))!, "docs");
Directory.CreateDirectory(Path.Combine(docs, "Paper Planes"));
Directory.CreateDirectory(Path.Combine(docs, "Reading"));
File.WriteAllBytes(Path.Combine(docs, "Paper Planes", "Paper Planes 01.pdf"), TestPdf.Images(
    [.. Enumerable.Range(1, 8).Select(p => (Page(5, 1, p, false), 800, 1200))], "Paper Planes: Take-off", "Pia Pilot",
    [new TestOutline("Take-off", 0), new TestOutline("Clouds", 3), new TestOutline("Landing", 6)]));
File.WriteAllBytes(Path.Combine(docs, "Paper Planes", "Paper Planes 02.epub"), TestEpub.Comic(
    [.. Enumerable.Range(1, 6).Select(p => Page(5, 2, p, false))], fixedLayout: true, title: "Paper Planes: Crosswind", series: "Paper Planes", seriesIndex: "2"));
File.WriteAllBytes(Path.Combine(docs, "Reading", "Field Guide.pdf"), TestPdf.Text(6, title: "Field Guide"));
File.WriteAllBytes(Path.Combine(docs, "Reading", "Night Train.epub"), TestEpub.Novel(4, Page(6, 1, 1, false), "Night Train"));

// the "Check all again" library: a PDF of drawings the server cannot classify (needs a look) and two text PDFs
var recheck = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar))!, "recheck");
Directory.CreateDirectory(Path.Combine(recheck, "Odd Shapes"));
Directory.CreateDirectory(Path.Combine(recheck, "Notes"));
File.WriteAllBytes(Path.Combine(recheck, "Odd Shapes", "Odd Shapes 01.pdf"), TestPdf.Vector(3, 40));
File.WriteAllBytes(Path.Combine(recheck, "Notes", "Field Notes.pdf"), TestPdf.Text(3, title: "Field Notes"));
File.WriteAllBytes(Path.Combine(recheck, "Notes", "Travel Log.pdf"), TestPdf.Text(2, title: "Travel Log"));

// the "why it needs a look" library: a digital comic whose balloons are lettered as text over the art (a comic) and its
// extras with running text printed over pictures (needs a look)
var lettered = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar))!, "lettered", "Night Shift");
Directory.CreateDirectory(lettered);
File.WriteAllBytes(Path.Combine(lettered, "Night Shift 01.pdf"), TestPdf.Scans(
    [.. Enumerable.Range(1, 6).Select(p => (Page(7, 1, p, false), 800, 1200))], ocrLayer: false, lettering: [3, 12, 20, 9, 24, 6]));
File.WriteAllBytes(Path.Combine(lettered, "Night Shift Extras.pdf"), TestPdf.Scans(
    [.. Enumerable.Range(1, 6).Select(p => (Page(7, 2, p, false), 800, 1200))], ocrLayer: false, lettering: [3, 0, 0, 0, 0, 0], runningText: [0, 0, 8, 0, 12, 0]));

// the solid archive library: a solid 7z (CB7) and a solid RAR 5 (CBR), converted to CBZ after the scan
var solid = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar))!, "solid");
Directory.CreateDirectory(Path.Combine(solid, "Solid Saga"));
File.Copy(Path.Combine(fixtures, "comic_solid.cb7"), Path.Combine(solid, "Solid Saga", "Solid Saga 01.cb7"), true);
File.Copy(Path.Combine(fixtures, "comic_solid.cbr"), Path.Combine(solid, "Solid Saga", "Solid Saga 02.cbr"), true);
// the barcode library: a book whose last page carries an ISBN barcode (and no GTIN), an identical copy of it, a different file
// with that ISBN in its ComicInfo (GTIN) and a book without any barcode
var barcodes = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar))!, "barcodes", "Back Covers");
Directory.CreateDirectory(barcodes);
const string BarcodeIsbn = "9783551712349";
void WriteBackCovers(string path, int book, string? gtin, string? barcode)
{
    using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
    var info = zip.CreateEntry("ComicInfo.xml");
    using (var writer = new StreamWriter(info.Open(), new UTF8Encoding(false)))
    {
        writer.Write(Info("Back Covers", book, $"Back Covers {book}", "A book with a barcode on its back cover.", "Bea Barcode", "Adventure",
            "Wolf Press", 2020, extra: gtin is null ? "" : $"<GTIN>{gtin}</GTIN>"));
    }
    for (var p = 1; p <= 4; p++)
    {
        var entry = zip.CreateEntry($"page {p}.jpg", CompressionLevel.NoCompression);
        using var s = entry.Open();
        s.Write(Page(8, book, p, false));
    }
    // the back cover: 1200 x 1800 with 3-pixel bars (a 200 dpi scan)
    var back = zip.CreateEntry("page 5.jpg", CompressionLevel.NoCompression);
    using (var s = back.Open())
    {
        s.Write(TestBarcodes.BackCover(barcode, 1200, 1800, 3, seed: book));
    }
}
WriteBackCovers(Path.Combine(barcodes, "Back Covers 001.cbz"), 1, null, BarcodeIsbn);
File.Copy(Path.Combine(barcodes, "Back Covers 001.cbz"), Path.Combine(barcodes, "Back Covers 001 (copy).cbz"), true);
WriteBackCovers(Path.Combine(barcodes, "Back Covers 002.cbz"), 2, "978-3-551-71234-9", null);
WriteBackCovers(Path.Combine(barcodes, "Back Covers 003.cbz"), 3, null, null);
// the OCR library: a book whose fourth page is an imprint page with its ISBN (the fixture imprint.jpg) and no barcode, and a book
// without an imprint page
var imprints = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar))!, "imprints", "Harbor Tales");
Directory.CreateDirectory(imprints);
void WriteImprints(string path, int book, bool imprint)
{
    using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
    var info = zip.CreateEntry("ComicInfo.xml");
    using (var writer = new StreamWriter(info.Open(), new UTF8Encoding(false)))
    {
        writer.Write(Info("Harbor Tales", book, $"Harbor Tales {book}", "A book with an imprint page.", "Ida Imprint", "Adventure", "Wolf Press", 2019));
    }
    for (var p = 1; p <= 8; p++)
    {
        var entry = zip.CreateEntry($"page {p}.jpg", CompressionLevel.NoCompression);
        using var s = entry.Open();
        s.Write(imprint && p == 4 ? File.ReadAllBytes(Path.Combine(fixtures, "imprint.jpg")) : Page(9, book, p, false));
    }
}
WriteImprints(Path.Combine(imprints, "Harbor Tales 001.cbz"), 1, true);
WriteImprints(Path.Combine(imprints, "Harbor Tales 002.cbz"), 2, false);
// the panels library: a CBZ with an ACBF document whose frames are the panels of pages 1 (two) and 3 (one slanted); page 2 has none
var panelBooks = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar))!, "panels", "Panel Patrol");
Directory.CreateDirectory(panelBooks);
using (var zip = ZipFile.Open(Path.Combine(panelBooks, "Panel Patrol 01.cbz"), ZipArchiveMode.Create))
{
    for (var p = 1; p <= 3; p++)
    {
        var entry = zip.CreateEntry($"p{p}.jpg", CompressionLevel.NoCompression);
        using var s = entry.Open();
        s.Write(Page(10, 1, p, false));
    }
    var acbf = zip.CreateEntry("Panel Patrol 01.acbf");
    using var writer = new StreamWriter(acbf.Open(), new UTF8Encoding(false));
    writer.Write("""
        <?xml version="1.0" encoding="UTF-8"?>
        <ACBF xmlns="http://www.acbf.info/xml/acbf/1.1">
          <meta-data>
            <book-info><book-title>Panel Patrol</book-title><sequence title="Panel Patrol">1</sequence>
              <coverpage><image href="p1.jpg"/><frame points="0,0 800,0 800,600 0,600"/><frame points="0,600 800,600 800,1200 0,1200"/></coverpage>
            </book-info>
          </meta-data>
          <body>
            <page><image href="p2.jpg"/></page>
            <page><image href="p3.jpg"/><frame points="100,200 700,100 700,900 100,1000"/></page>
          </body>
        </ACBF>
        """);
}
Console.WriteLine("ok");
