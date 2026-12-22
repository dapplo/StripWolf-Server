using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using StripWolf.Ocr;

namespace StripWolf.Server.Tests.Core;

/// <summary>
/// OCR of imprint pages (docs/ocr.md): the ISBN rules, the page choice, the text page test and the models on a generated imprint page
/// (Fixtures/imprint.jpg, made by Fixtures/make_imprint.py)
/// </summary>
public class OcrTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Isbn = "9783161484100";

    [Theory]
    [InlineData("ISBN: 978-3-16-148410-0")]
    [InlineData("ISBN 978 3 16 148410 0")]
    [InlineData("ISBN-13: 9783161484100")]
    [InlineData("Printed in Germany · ISBN 978-3-16-148410-0 · www.example.org")]
    [InlineData("I5BN: 978-3-l6-I48410-O")]
    [InlineData("ISBN 3-16-148410-X")]
    [InlineData("ISBN-10 316148410x")]
    [InlineData("978-3-16-148410-0")]
    public void A_labelled_or_thirteen_digit_isbn_is_found(string line)
    {
        var found = IsbnText.Find(["Alle Rechte vorbehalten", line, "www.example.org"]);
        Assert.NotNull(found);
        Assert.Equal(Isbn, found.Isbn);
        Assert.Equal(line, found.Line);
    }

    [Theory]
    // a phone number with a fitting ISBN-10 check digit, without "ISBN"
    [InlineData("Tel. 316148410X")]
    [InlineData("Tel. 3-16-148410-X")]
    // a wrong check digit
    [InlineData("ISBN 978-3-16-148410-1")]
    // not a Bookland prefix
    [InlineData("EAN 4006381333931")]
    // a date and a year
    [InlineData("1. Auflage 06/2016 · Bielefeld 2016")]
    public void Other_numbers_are_not_taken(string line) => Assert.Null(IsbnText.Find(["Some text", line]));

    // the app checks its download against the hashes in the package, the server's build against the ones in its project file
    [Fact]
    public void The_package_names_the_models_the_server_ships()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "ocr");
        foreach (var (file, hash) in new[] { (OcrModels.DetectionFile, OcrModels.DetectionHash), (OcrModels.RecognitionFile, OcrModels.RecognitionHash) })
        {
            using var model = File.OpenRead(Path.Combine(folder, file));
            Assert.Equal(hash, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(model)));
        }
    }

    [Fact]
    public void A_bare_isbn_10_with_hyphens_counts_on_a_back_cover_only()
    {
        // the numbers under a barcode, as OCR read them on a Dutch album (the 13 digits garbled by the bars, a hyphen lost)
        string[] lines = ["EN VANDAAG, 21 APRIL 2069,ZIJN", "7890691693453", "90-6969-3453"];
        Assert.Null(IsbnText.Find(lines));
        Assert.Equal("9789069693453", IsbnText.Find(lines, backCover: true)?.Isbn);
        // without hyphens it may be any number, also on a back cover
        Assert.Null(IsbnText.Find(["Tel. 9069693453"], backCover: true));
        // of two, the first, as everywhere
        Assert.Equal("9789069693453", IsbnText.Find(["90-6969-3453", "3-16-148410-X"], backCover: true)?.Isbn);
    }

    [Fact]
    public void A_carlsen_imprint_from_1999_gives_its_isbn_10_as_isbn_13()
    {
        // a real imprint (Carlsen 1999): a labelled ISBN-10 without a colon, and a print run line of single digits and years
        string[] lines =
        [
            "CARLSEN COMICS", "© Carlsen Verlag GmbH · Hamburg 1999", "1 2 3 4 02 01 00 99", "Aus dem Französischen von Jana Villim",
            "Copyright © 1998 by Guy Delcourt Productions, Paris", "A FEU ET A CENDRES", "Redaktion: Antje Gürtler",
            "Herstellung: Wiebke Düsedau", "Lettering: Michael Möller", "Druck und buchbinderische Verarbeitung:", "Thieme-GO",
            "Alle deutschen Rechte vorbehalten", "ISBN 3-551-74191-3", "Printed in the Netherlands", "http://www.carlsen.de",
        ];
        var found = IsbnText.Find(lines);
        Assert.NotNull(found);
        Assert.Equal("9783551741912", found.Isbn);
        Assert.Equal("ISBN 3-551-74191-3", found.Line);
        Assert.True(found.Labelled);
        // the print run line alone is no ISBN
        Assert.Null(IsbnText.Find(["1 2 3 4 02 01 00 99"]));
        Assert.DoesNotContain(IsbnText.FindAll(lines), i => i.Line == "1 2 3 4 02 01 00 99");
    }

    [Fact]
    public void The_label_may_be_a_box_of_its_own() =>
        Assert.Equal(Isbn, IsbnText.Find(["Printed in Germany", "ISBN:", "3-16-148410-X"])?.Isbn);

    [Fact]
    public void Layouts_of_real_dutch_imprints_are_read()
    {
        // the label as a line of its own, the number with a colon in front (André van Duin 4, Land Productions 1989)
        var own = IsbnText.Find(["André van Duin is een uitgave van uitgeverij Land Productions", "ISBN", ":90-5033-018-5", "NUGI 340"]);
        Assert.Equal(("9789050330183", true), (own?.Isbn, own?.Labelled));
        // "ISBN/CIP" and a full-width colon, after a legal deposit number (Wayne Shelton 1, Dargaud Benelux 2001)
        var cip = IsbnText.Find(["Wettelijk depot : d/2001/0086/198•ISBN/CIP：90-6793-582-4"]);
        Assert.Equal(("9789067935821", true), (cip?.Isbn, cip?.Labelled));
        // the edition run straight into the number (Elsje 10, 2016): the softcover's first
        Assert.Equal("9789088862847", IsbnText.Find(["Alle rechten voorbehouden", "ISBN SOFTCOVER9789088862847", "ISBN HARDCOVER9789088862854"])?.Isbn);
        // "ISBN" run into an ISBN-10
        var glued = IsbnText.Find(["ISBN9050560148"]);
        Assert.Equal(("9789050560146", true), (glued?.Isbn, glued?.Labelled));
        // ten digits run into another word, or with words between the label line and the number, are no ISBN
        Assert.Null(IsbnText.Find(["Bestelnummer9050560148"]));
        Assert.Null(IsbnText.Find(["ISBN", "Tel. 9050560148"]));
    }

    [Fact]
    public void A_digital_album_gets_the_isbn_of_its_print_edition()
    {
        // Splitter's PDF albums (Bellatrix 1, last page): the PDF's ISBN first, the print edition's below
        string[] lines =
        [
            "Herstellung: Horst Gotta", "ISBN (PDF): 978-3-98721-658-9", "ISBN der Printausgabe: 978-3-98721-372-4",
            "Weitere Infos und den Newsletter zu unserem Verlagsprogramm unter:",
        ];
        var all = IsbnText.FindAll(lines);
        Assert.Equal([(true, true), (true, false)], all.Select(found => (found.Labelled, found.Digital)));
        Assert.Equal("9783987213724", IsbnText.Find(lines)?.Isbn);
        // the other way round, and other spellings of a digital edition
        Assert.Equal(Isbn, IsbnText.Find(["Print-ISBN: 978-3-16-148410-0", "E-Book-ISBN: 978-0-306-40615-7"])?.Isbn);
        Assert.Equal(Isbn, IsbnText.Find(["eISBN 978-0-306-40615-7", "ISBN (Hardcover): 978-3-16-148410-0"])?.Isbn);
        Assert.Equal(Isbn, IsbnText.Find(["ISBN EPUB: 978-0-306-40615-7 · ISBN 978-3-16-148410-0"])?.Isbn);
        // without any label: the print one
        Assert.Equal("9783987213724", IsbnText.Find(["PDF: 978-3-98721-658-9", "Printausgabe: 978-3-98721-372-4"])?.Isbn);
        // only a digital edition's: taken
        Assert.Equal(Isbn, IsbnText.Find(["Digitalausgabe", "ISBN (PDF): 978-3-16-148410-0"])?.Isbn);
        // "online" elsewhere in the line is no edition
        Assert.False(IsbnText.FindAll(["Mehr online unter www.example.org · ISBN 978-3-16-148410-0"]).Single().Digital);
    }

    [Fact]
    public void Ranked_gives_every_different_isbn_in_the_order_of_choice()
    {
        string[] lines = ["ISBN (PDF): 978-3-98721-658-9", "ISBN der Printausgabe: 978-3-98721-372-4", "978-3-98721-372-4"];
        Assert.Equal(["9783987213724", "9783987216589"], IsbnText.Ranked(lines).Select(found => found.Isbn));
        Assert.Empty(IsbnText.Ranked(["Tel. 316148410X"]));
    }

    [Theory]
    [InlineData("ISBN (PDF): 978-3-16-148410-0")]
    [InlineData("ISBN der Printausgabe: 978-3-16-148410-0")]
    [InlineData("ISBN Softcover: 3-16-148410-X")]
    public void A_label_may_name_the_edition(string line) => Assert.True(IsbnText.Find([line])?.Labelled);

    [Fact]
    public void A_labelled_isbn_wins_over_a_bare_one_and_of_bare_ones_the_first()
    {
        Assert.Equal(Isbn, IsbnText.Find(["Hardcover ISBN 978-3-16-148410-0", "Softcover ISBN 978-0-306-40615-7"])?.Isbn);
        Assert.Equal("9780306406157", IsbnText.Find(["Original edition 978-3-16-148410-0", "ISBN 978-0-306-40615-7"])?.Isbn);
        // the number alone counts: of different bare ones the first, a digital edition's last
        Assert.Equal(Isbn, IsbnText.Find(["978-3-16-148410-0", "978-0-306-40615-7"])?.Isbn);
        Assert.Equal("9780306406157", IsbnText.Find(["PDF 978-3-16-148410-0", "Print 978-0-306-40615-7"])?.Isbn);
        Assert.Equal(Isbn, IsbnText.Find(["978-3-16-148410-0", "again 9783161484100"])?.Isbn);
    }

    [Fact]
    public void Candidates_are_the_front_pages_then_the_last_inner_pages()
    {
        Assert.Empty(ImprintPages.Candidates(2));
        Assert.Equal([2], ImprintPages.Candidates(3));
        Assert.Equal([2, 3, 4, 5, 6, 7, 8, 9], ImprintPages.Candidates(10));
        Assert.Equal([2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 15, 14], ImprintPages.Candidates(16));
        Assert.Equal([2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 47, 46, 45], ImprintPages.Candidates(48));
    }

    [Fact]
    public void A_page_of_text_is_told_from_panels_and_blank_pages()
    {
        Assert.True(TextPage.Measure(Load(ImprintFixture(), TextPage.MinLongEdge)).IsText);
        // dark paper with light text works the same way
        var dark = Load(ImprintFixture(), TextPage.MinLongEdge);
        for (var i = 0; i < dark.Width * dark.Height; i++)
        {
            dark.Pixels[i] = (byte)(255 - dark.Pixels[i]);
        }
        Assert.True(TextPage.IsText(dark));
        Assert.False(TextPage.IsText(Panels(400, 560)));
        Assert.False(TextPage.IsText(new LuminanceImage(Enumerable.Repeat((byte)250, 400 * 560).ToArray(), 400, 560)));
    }

    [Fact]
    public void A_page_of_text_with_one_picture_beside_it_is_read()
    {
        // a photo above the text, like the authors on Robin's Aglaya 2 imprint page: the picture alone is left out
        var page = Load(ImprintFixture(), TextPage.MinLongEdge);
        Assert.True(TextPage.Measure(page).IsText);
        var photo = Photo(page, 0.15, 0.30);
        var measure = TextPage.Measure(photo);
        Assert.True(measure.IsText, measure.ToString());
        Assert.InRange(measure.Picture, 0.05, 0.25);
        // a picture over more than half the page, or two pictures, are no imprint page
        Assert.False(TextPage.IsText(Photo(page, 0.10, 0.75)));
        Assert.False(TextPage.IsText(Photo(Photo(page, 0.05, 0.20), 0.60, 0.75)));
        // panels with gutters are no solid picture
        Assert.False(TextPage.IsText(Panels(400, 560)));
    }

    /// <summary>A copy of <paramref name="page"/> with a grey photo across the middle 80 % of its width, from one height to another</summary>
    private static LuminanceImage Photo(LuminanceImage page, double from, double to)
    {
        var pixels = page.Pixels.ToArray();
        var random = new Random(11);
        int top = (int)(page.Height * from), bottom = (int)(page.Height * to), left = page.Width / 10, right = page.Width - left;
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                pixels[y * page.Width + x] = (byte)(40 + (x / 9 + y / 13) % 7 * 20 + random.Next(25));
            }
        }
        return new LuminanceImage(pixels, page.Width, page.Height);
    }

    [Fact]
    public void Reduce_halves_while_the_long_edge_stays_long_enough()
    {
        var page = new LuminanceImage(Enumerable.Range(0, 1000 * 1400).Select(i => (byte)(i % 2 * 200)).ToArray(), 1000, 1400);
        var reduced = ImprintPages.Reduce(page, 400);
        Assert.Equal((500, 700), (reduced.Width, reduced.Height));
        Assert.Equal(100, reduced.Pixels[0]);
        Assert.Same(page.Pixels, ImprintPages.Reduce(page, 1000).Pixels);
    }

    [Fact]
    public void The_models_read_the_isbn_of_an_imprint_page()
    {
        var models = Path.Combine(AppContext.BaseDirectory, "ocr");
        using var reader = new PageTextReader(Path.Combine(models, "PP-OCRv6_det_small_int8.onnx"), Path.Combine(models, "PP-OCRv6_rec_tiny.onnx"), 1);
        var lines = reader.Read(Load(ImprintFixture(), 1600), out var times, Ct);
        Assert.True(lines.Count >= 10, string.Join(" | ", lines.Select(line => line.Text)));
        Assert.Contains(lines, line => line.Text == "Printed in Germany");
        // top to bottom
        Assert.Equal(lines.OrderBy(line => line.Box.Top).Select(line => line.Text), lines.Select(line => line.Text));
        var found = IsbnText.Find(lines.Select(line => line.Text));
        Assert.Equal(Isbn, found?.Isbn);
        Assert.True(found!.Labelled);
        Assert.Equal(lines.Count, times.Lines);
        Assert.DoesNotContain(reader.Read(Panels(800, 1120), out _, Ct), line => IsbnText.Find([line.Text]) is not null);
    }

    [Fact]
    public void The_models_read_the_numbers_under_a_barcode_on_a_back_cover()
    {
        // Fixtures/small-barcode.png (a real album's barcode label) on a page of the scan's size with a light background
        using var label = Image.Load<L8>(CoreTestFiles.Fixture("small-barcode.png"));
        var pixels = new byte[1517 * 1600];
        for (var y = 0; y < 1600; y++)
        {
            for (var x = 0; x < 1517; x++)
            {
                pixels[y * 1517 + x] = (byte)(150 + 60 * Math.Sin(x / 180.0) * Math.Cos(y / 230.0) + 40.0 * x / 1517);
            }
        }
        for (var y = 0; y < label.Height; y++)
        {
            for (var x = 0; x < label.Width; x++)
            {
                pixels[(1436 + y) * 1517 + 124 + x] = label[x, y].PackedValue;
            }
        }
        var models = Path.Combine(AppContext.BaseDirectory, "ocr");
        using var reader = new PageTextReader(Path.Combine(models, "PP-OCRv6_det_small_int8.onnx"), Path.Combine(models, "PP-OCRv6_rec_tiny.onnx"), 1);

        var lines = reader.Read(new LuminanceImage(pixels, 1517, 1600), out _, Ct);

        Assert.True(IsbnText.Find(lines.Select(line => line.Text), backCover: true)?.Isbn == "9789069693453",
            string.Join(" | ", lines.Select(line => line.Text)));
    }

    /// <summary>
    /// Robin's real UPC boxes (Fixtures/front-cover-upc.png, sideways, and indicia-upc.png) on a page: <paramref name="scale"/> 1 as
    /// the 1024 px screenshots they were cut from, 2 about the size of a 3,000 px scan (the OCR reads pages up to 3,199 px as they are)
    /// </summary>
    [Theory]
    [InlineData("front-cover-upc.png", 30, 1230, 2, "0759606042029", "00111")]
    [InlineData("indicia-upc.png", 700, 1380, 1, "0709853074021", "00421")]
    [InlineData("indicia-upc.png", 700, 1380, 2, "0709853074021", "00421")]
    public void The_digits_under_a_upc_and_its_add_on_are_read_and_completed_from_the_series(string fixture, int left, int top, int scale, string upc,
        string addOn)
    {
        var page = Enlarge(OnPage(fixture, 1024, 1575, left, top), scale);
        var models = Path.Combine(AppContext.BaseDirectory, "ocr");
        using var reader = new PageTextReader(Path.Combine(models, "PP-OCRv6_det_small_int8.onnx"), Path.Combine(models, "PP-OCRv6_rec_tiny.onnx"), 1);

        var lines = IssueCodeZoom.Read(reader, ImprintPages.Reduce(page, ImprintSearch.LongEdge), Ct).ConvertAll(line => line.Text);

        var report = string.Join(" | ", lines);
        // the add-on is read (the front cover's sideways), but the small digits outside the bars are not: no code by itself, and no wrong one
        Assert.True(lines.Any(line => IssueCodeText.AddOnOf(line) == addOn), report);
        Assert.True(IssueCodeText.Find(lines)?.Code is null || IssueCodeText.Find(lines)!.Code == upc, report);
        // another issue of the series in the library completes the ten digits under the bars
        var known = new KnownUpcs([upc, "0761941200019", "9783161484100"]);
        Assert.True(IssueCodeText.Find(lines, known.Complete)?.Stored == upc + " " + addOn, report);
    }

    [Fact]
    public void The_number_at_a_barcode_is_read_from_close_up()
    {
        var models = Path.Combine(AppContext.BaseDirectory, "ocr");
        using var reader = new PageTextReader(Path.Combine(models, "PP-OCRv6_det_small_int8.onnx"), Path.Combine(models, "PP-OCRv6_rec_tiny.onnx"), 1);

        // Echo 03's broken barcode (sideways, no add-on), at its place on the cover and elsewhere, and a small ISBN barcode at 1.7 px per module
        foreach (var (left, top) in new[] { (8, 1524), (305, 907) })
        {
            var upc = BarcodeCloseUp.Read(reader, OnPage("broken-upc.png", 1280, 2006, left, top), Ct);
            Assert.Equal("0893171002030", IssueCodeText.Find([.. upc!.Select(line => line.Text)])?.Stored);
        }
        var isbn = BarcodeCloseUp.Read(reader, OnPage("small-barcode.png", 1517, 1600, 124, 1436), Ct);
        Assert.Equal("9789069693453", IsbnText.Find(isbn!.Select(line => line.Text), backCover: true)?.Isbn);
        // no barcode, no close-up
        Assert.Null(BarcodeCloseUp.Read(reader, Panels(800, 1120), Ct));
    }

    [Fact]
    public void A_number_read_at_one_size_only_does_not_count()
    {
        var page = OnPage("small-barcode.png", 1517, 1600, 124, 1436);
        Assert.NotNull(BarcodeCloseUp.Read(new Readings("9789069693453", "9789069693453"), page, Ct));
        Assert.Null(BarcodeCloseUp.Read(new Readings("9789069693453", "9783161484100", "no number"), page, Ct));
        // the groups under the bars are one number, the lost 9 in front is put back
        TextLine Group(int left, string text) => new(new TextBox(left, 100, left + 90, 130, 1), text, 1);
        Assert.Equal(["9789069 693453"], BarcodeCloseUp.Rows([Group(200, "693453"), Group(100, "789069")]).Select(line => line.Text));
    }

    /// <summary>A reader that gives one line per page read, the last one again and again</summary>
    private sealed class Readings(params string[] lines) : ITextReader
    {
        private int _next;

        public List<TextLine> Read(LuminanceImage page, out PageTextTimes times, CancellationToken cancellationToken = default)
        {
            times = default;
            return [new TextLine(new TextBox(10, 10, 200, 40, 1), lines[Math.Min(_next++, lines.Length - 1)], 1)];
        }

        public void Dispose()
        {
        }
    }

    [Fact]
    public void Sideways_lines_are_read_turned()
    {
        // the sideways box at its own size: "DIRECT EDITION" runs bottom to top, the add-on with its quiet zone mark too
        var page = OnPage("front-cover-upc.png", 400, 400, 30, 30);
        var models = Path.Combine(AppContext.BaseDirectory, "ocr");
        using var reader = new PageTextReader(Path.Combine(models, "PP-OCRv6_det_small_int8.onnx"), Path.Combine(models, "PP-OCRv6_rec_tiny.onnx"), 1);

        var lines = reader.Read(page, out _, Ct).ConvertAll(line => line.Text);

        Assert.Contains("DIRECT EDITION", lines);
        Assert.Contains(lines, line => IssueCodeText.AddOnOf(line) == "00111");
    }

    /// <summary>The page enlarged <paramref name="factor"/> times (bilinear)</summary>
    internal static LuminanceImage Enlarge(LuminanceImage page, int factor)
    {
        if (factor == 1)
        {
            return page;
        }
        int width = page.Width * factor, height = page.Height * factor;
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                double sx = Math.Clamp((x + 0.5) / factor - 0.5, 0, page.Width - 1), sy = Math.Clamp((y + 0.5) / factor - 0.5, 0, page.Height - 1);
                int x0 = (int)sx, y0 = (int)sy, x1 = Math.Min(x0 + 1, page.Width - 1), y1 = Math.Min(y0 + 1, page.Height - 1);
                double fx = sx - x0, fy = sy - y0;
                var a = page.Pixels[y0 * page.Width + x0] * (1 - fx) + page.Pixels[y0 * page.Width + x1] * fx;
                var b = page.Pixels[y1 * page.Width + x0] * (1 - fx) + page.Pixels[y1 * page.Width + x1] * fx;
                pixels[y * width + x] = (byte)(a * (1 - fy) + b * fy);
            }
        }
        return new LuminanceImage(pixels, width, height);
    }

    /// <summary>A fixture (a label cut from a page) on a page of the given size with a light, uneven background</summary>
    internal static LuminanceImage OnPage(string fixture, int width, int height, int left, int top)
    {
        using var label = Image.Load<L8>(CoreTestFiles.Fixture(fixture));
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                pixels[y * width + x] = (byte)(150 + 60 * Math.Sin(x / 180.0) * Math.Cos(y / 230.0) + 40.0 * x / width);
            }
        }
        for (var y = 0; y < label.Height; y++)
        {
            for (var x = 0; x < label.Width; x++)
            {
                pixels[(top + y) * width + left + x] = label[x, y].PackedValue;
            }
        }
        return new LuminanceImage(pixels, width, height);
    }

    [Fact]
    public void A_long_box_is_read_in_overlapping_pieces()
    {
        var shortBox = new TextBox(10, 20, 10 + PageTextReader.MaxLineRatio * 20, 40, 1);
        Assert.Equal([shortBox], PageTextReader.Pieces(shortBox));
        // a line of small print across a spread, and a thin box running down a cover (read sideways)
        foreach (var box in new[] { new TextBox(5, 100, 3195, 120, 1), new TextBox(40, 10, 60, 3180, 1) })
        {
            var wide = box.Width > box.Height;
            var side = wide ? box.Height : box.Width;
            var pieces = PageTextReader.Pieces(box);
            Assert.True(pieces.Count > 1);
            Assert.All(pieces, piece => Assert.Equal(PageTextReader.MaxLineRatio * side, wide ? piece.Width : piece.Height));
            Assert.All(pieces, piece => Assert.Equal(wide ? (box.Top, box.Bottom) : (box.Left, box.Right), wide ? (piece.Top, piece.Bottom) : (piece.Left, piece.Right)));
            // from the start of the box to its end, each overlapping the one before by at least PieceOverlap line heights
            Assert.Equal(wide ? box.Left : box.Top, wide ? pieces[0].Left : pieces[0].Top);
            Assert.Equal(wide ? box.Right : box.Bottom, wide ? pieces[^1].Right : pieces[^1].Bottom);
            for (var i = 1; i < pieces.Count; i++)
            {
                var overlap = wide ? pieces[i - 1].Right - pieces[i].Left : pieces[i - 1].Bottom - pieces[i].Top;
                Assert.InRange(overlap, PageTextReader.PieceOverlap * side, PageTextReader.MaxLineRatio * side - 1);
            }
        }
    }

    [Fact]
    public void A_batch_of_lines_stays_within_its_width()
    {
        Assert.Equal([PageTextReader.BatchSize, 2], PageTextReader.Batches(Enumerable.Repeat(320, PageTextReader.BatchSize + 2).ToArray()));
        int[] widths = [320, 500, 3000, 3000, 3000, 5000, 9000];
        var batches = PageTextReader.Batches(widths);
        Assert.Equal([2, 2, 1, 1, 1], batches);
        var start = 0;
        foreach (var count in batches)
        {
            // padded to its widest line: within the budget, or one line alone
            Assert.True(count == 1 || count * widths[start + count - 1] <= PageTextReader.MaxBatchWidth);
            start += count;
        }
        Assert.Empty(PageTextReader.Batches([]));
    }

    [Fact]
    public void The_isbn_on_a_line_longer_than_one_piece_is_read()
    {
        var models = Path.Combine(AppContext.BaseDirectory, "ocr");
        using var reader = new PageTextReader(Path.Combine(models, "PP-OCRv6_det_small_int8.onnx"), Path.Combine(models, "PP-OCRv6_rec_tiny.onnx"), 1);
        var imprint = Load(ImprintFixture(), 1600);
        var isbnLine = reader.Read(imprint, out _, Ct).Single(line => IsbnText.Find([line.Text]) is not null).Box;
        // the imprint on the left of a page four times as wide, its ISBN line one box reaching to the right edge
        var width = imprint.Width * 4;
        var pixels = new byte[width * imprint.Height];
        Array.Fill(pixels, (byte)246);
        for (var y = 0; y < imprint.Height; y++)
        {
            imprint.Pixels.AsSpan(y * imprint.Width, imprint.Width).CopyTo(pixels.AsSpan(y * width));
        }
        var page = new LuminanceImage(pixels, width, imprint.Height);
        var box = isbnLine with { Right = width };
        Assert.True(box.Width > PageTextReader.MaxLineRatio * box.Height);
        var lines = reader.Recognize(page, [box], Ct);
        Assert.Equal(Isbn, IsbnText.Find(lines.Select(line => line.Text))?.Isbn);
    }

    [Fact]
    public void A_missing_model_is_an_invalid_data_error() =>
        Assert.Throws<InvalidDataException>(() => new PageTextReader(Path.Combine(AppContext.BaseDirectory, "ocr", "missing.onnx"),
            Path.Combine(AppContext.BaseDirectory, "ocr", "PP-OCRv6_rec_tiny.onnx"), 1));

    /// <summary>The generated imprint page (Fixtures/imprint.jpg)</summary>
    internal static string ImprintFixture() => CoreTestFiles.Fixture("imprint.jpg");

    /// <summary>A page reduced by halves like ImageService.ReadLuminanceAsync</summary>
    internal static LuminanceImage Load(string path, int minLongEdge)
    {
        using var image = Image.Load<L8>(path);
        var pixels = new byte[image.Width * image.Height];
        image.CopyPixelDataTo(pixels);
        return ImprintPages.Reduce(new LuminanceImage(pixels, image.Width, image.Height), minLongEdge);
    }

    /// <summary>Panels: framed rectangles full of grey shapes</summary>
    internal static LuminanceImage Panels(int width, int height)
    {
        var random = new Random(7);
        var pixels = Enumerable.Repeat((byte)250, width * height).ToArray();
        for (var panel = 0; panel < 4; panel++)
        {
            int left = 20 + panel % 2 * width / 2, top = 20 + panel / 2 * height / 2, right = left + width / 2 - 40, bottom = top + height / 2 - 40;
            for (var y = top; y < bottom; y++)
            {
                for (var x = left; x < right; x++)
                {
                    var border = x - left < 4 || right - x <= 4 || y - top < 4 || bottom - y <= 4;
                    pixels[y * width + x] = border ? (byte)0 : (byte)(((x / 23) * 37 + (y / 31) * 53 + random.Next(30)) % 200);
                }
            }
        }
        return new LuminanceImage(pixels, width, height);
    }
}
