using StripWolf.Server.Domain.Metadata;
using StripWolf.Server.Tests.Shared;

namespace StripWolf.Server.Tests.Core;

/// <summary>The duplicate keys of barcode numbers that are not ISBNs (<see cref="Gtin.DuplicateKey"/>)</summary>
public class GtinTests
{
    private static readonly string Ean = TestBarcodes.WithCheckDigit("871234567890"); // Dutch EAN-13 of one album
    private static readonly string Upc = TestBarcodes.WithCheckDigit("075960608936")[1..]; // UPC-A of a US comic series

    [Fact]
    public void An_ean_13_is_its_own_key_written_with_or_without_separators()
    {
        Assert.Equal(Ean, Gtin.DuplicateKey(Ean));
        Assert.Equal(Ean, Gtin.DuplicateKey($" {Ean[..1]}-{Ean[1..7]} {Ean[7..]} "));
        Assert.Equal(Ean, Gtin.DuplicateKey("0" + Ean)); // GTIN-14 with a leading 0
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("n/a")]
    [InlineData("12345")]
    [InlineData("8712345678901")] // wrong check digit
    public void Anything_but_a_valid_gtin_has_no_key(string? code) => Assert.Null(Gtin.DuplicateKey(code));

    [Fact]
    public void Isbns_periodicals_and_internal_codes_have_no_key()
    {
        Assert.Null(Gtin.DuplicateKey(TestBarcodes.WithCheckDigit("978355171234"))); // ISBN: the ISBN groups have it
        Assert.Null(Gtin.DuplicateKey(TestBarcodes.WithCheckDigit("979100000001")));
        Assert.Null(Gtin.DuplicateKey(TestBarcodes.WithCheckDigit("977123456700"))); // ISSN of a magazine
        Assert.Null(Gtin.DuplicateKey(TestBarcodes.WithCheckDigit("419123456789"))); // German press code
        Assert.Null(Gtin.DuplicateKey(Upc)); // the UPC of a US series, the same on every issue
        Assert.Null(Gtin.DuplicateKey(TestBarcodes.WithCheckDigit("200000012345"))); // in-store code
        Assert.Null(Gtin.DuplicateKey("1" + Ean)); // GTIN-14 of a trade unit
    }

    [Fact]
    public void An_add_on_names_the_issue_so_periodical_codes_count_with_it()
    {
        var issn = TestBarcodes.WithCheckDigit("977123456700");
        Assert.Equal(issn + "+07", Gtin.DuplicateKey(issn + "07"));
        Assert.Equal("0" + Upc + "+00111", Gtin.DuplicateKey(Upc + "00111"));
        Assert.Equal(Ean + "+00111", Gtin.DuplicateKey(Ean + " 00111"));
        // a book's add-on is its price: still an ISBN
        Assert.Null(Gtin.DuplicateKey(TestBarcodes.WithCheckDigit("978355171234") + "51999"));
    }

    [Fact]
    public void Ean_8_keeps_its_eight_digits()
    {
        Assert.Equal("96385074", Gtin.DuplicateKey("96385074"));
        Assert.Null(Gtin.DuplicateKey("96385075"));
        Assert.Null(Gtin.DuplicateKey("20000004")); // in-store code
    }

    [Theory]
    [InlineData("9789024556986", "ISBN", null)]
    [InlineData("9771234567890", "ISSN", null)]
    [InlineData("0759606095582", "UPC", null)]
    [InlineData("1234567890128", "UPC", null)]
    [InlineData("2001234567893", "IN_STORE", null)]
    [InlineData("9812345678901", "COUPON", null)]
    [InlineData("8712345678906", "EAN", "NL")]
    [InlineData("5412345678908", "EAN", "BE")]
    [InlineData("3412345678901", "EAN", "FR")]
    [InlineData("4012345678901", "EAN", "DE")]
    [InlineData("6912345678901", "EAN", null)]
    public void The_first_digits_say_what_kind_of_code_it_is(string ean13, string kind, string? country)
    {
        Assert.Equal(kind, Gtin.Kind(ean13));
        Assert.Equal(country, Gtin.Country(ean13));
    }
}
