using StripWolf.Server.Application.Pdf;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>Which PDF document information values become book metadata (docs/architecture.md, "PDF metadata")</summary>
public class PdfMetadataFallbackTests
{
    [Theory]
    [InlineData("De Rode Ridder: De Gouden Sporen", "scan_0012.pdf", "De Rode Ridder: De Gouden Sporen")]
    [InlineData("  Le   Lotus bleu ", "lotus.pdf", "Le Lotus bleu")]
    [InlineData("Cairo", "c.pdf", "Cairo")]
    [InlineData("Untitled", "a.pdf", null)]
    [InlineData("untitled document", "a.pdf", null)]
    [InlineData("Unbenannt", "a.pdf", null)]
    [InlineData("Sans titre", "a.pdf", null)]
    [InlineData("Naamloos", "a.pdf", null)]
    [InlineData("Scan 0012", "a.pdf", null)]
    [InlineData("IMG_4711", "a.pdf", null)]
    [InlineData("Document1", "a.pdf", null)]
    [InlineData("DSC01234", "a.pdf", null)]
    [InlineData("Microsoft Word - Album.doc", "a.pdf", null)]
    [InlineData("album 12.pdf", "a.pdf", null)]
    [InlineData(@"C:\Scans\album", "a.pdf", null)]
    [InlineData("Adobe Acrobat 9.0", "a.pdf", null)]
    [InlineData("ABBYY FineReader 15", "a.pdf", null)]
    [InlineData("0012", "a.pdf", null)]
    [InlineData("Thorgal 01", "Thorgal 01.pdf", null)]
    [InlineData("Thorgal 01", "Thorgal 01", null)]
    [InlineData("", "a.pdf", null)]
    [InlineData(null, "a.pdf", null)]
    public void Only_a_real_title_is_used(string? value, string fileName, string? expected) =>
        Assert.Equal(expected, PdfMetadataFallback.Title(value, fileName));

    [Fact]
    public void Authors_are_split_and_accounts_dropped()
    {
        Assert.Equal(["Goscinny", "Uderzo"], PdfMetadataFallback.Authors("Goscinny et Uderzo"));
        Assert.Equal(["Vandersteen, Willy", "Paul Geerts"], PdfMetadataFallback.Authors("Vandersteen, Willy; Paul Geerts"));
        Assert.Equal(["Hergé"], PdfMetadataFallback.Authors("Hergé & Administrator"));
        Assert.Empty(PdfMetadataFallback.Authors("Administrator"));
        Assert.Empty(PdfMetadataFallback.Authors("Microsoft Office User"));
        Assert.Empty(PdfMetadataFallback.Authors("scanner@example.com"));
        Assert.Empty(PdfMetadataFallback.Authors("calibre (6.29.0) [https://calibre-ebook.com]"));
        Assert.Empty(PdfMetadataFallback.Authors(null));
    }

    [Fact]
    public void Keywords_become_tags()
    {
        Assert.Equal(["western", "Lucky Luke", "humor"], PdfMetadataFallback.Tags("western, Lucky Luke; humor,, western"));
        Assert.Empty(PdfMetadataFallback.Tags("1; 2; x"));
    }

    [Fact]
    public void Subject_is_a_summary_unless_it_repeats_the_title()
    {
        Assert.Equal("Tintin travels to China.", PdfMetadataFallback.Summary("Tintin travels to China.", "Le Lotus bleu"));
        Assert.Null(PdfMetadataFallback.Summary("Le Lotus bleu", "Le Lotus bleu"));
        Assert.Null(PdfMetadataFallback.Summary("Scanned document", null));
    }

    [Fact]
    public void Nothing_usable_gives_null()
    {
        Assert.Null(PdfMetadataFallback.From(new PdfMetadata("Untitled", "Administrator", null, null), "scan.pdf"));
        var input = PdfMetadataFallback.From(new PdfMetadata("Le Lotus bleu", "Hergé", "Tintin in China", "adventure"), "scan.pdf")!;
        Assert.Equal("Le Lotus bleu", input.Title);
        Assert.Equal("Tintin in China", input.Summary);
        Assert.Equal([new Author("Hergé", "writer")], input.Authors);
        Assert.Equal(["adventure"], input.Tags);
    }
}
