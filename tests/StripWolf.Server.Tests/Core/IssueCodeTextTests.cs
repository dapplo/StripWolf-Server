namespace StripWolf.Server.Tests.Core;

/// <summary>Barcode numbers (UPCs with their add-on) in recognized text (<see cref="IssueCodeText"/>, docs/ocr.md, "Finding UPCs")</summary>
public class IssueCodeTextTests
{
    [Theory]
    [InlineData("7 59606 04202 9")]
    [InlineData("759606042029")]
    [InlineData("0 759606 042029")]
    [InlineData("7-59606-O42O2-9")]
    [InlineData("7 59606\"04202 9")]
    public void A_upc_with_a_valid_check_digit_is_found_with_the_add_on_near_it(string line)
    {
        var found = IssueCodeText.Find(["DIRECT EDITION", "00111>", line, "Marvel"]);
        Assert.Equal(("0759606042029", "00111"), (found?.Code, found?.AddOn));
        Assert.Equal("0759606042029 00111", found!.Stored);
        // the same key as a barcode read by the barcode search: a UPC the lookup asks Metron about
        Assert.True(IssueCodes.IsUpc(Gtin.DuplicateKey(found.Stored)));
    }

    [Fact]
    public void The_add_on_may_follow_on_the_same_line()
    {
        Assert.Equal("0759606042029 00111", IssueCodeText.Find(["7 59606 04202 9 00111"])?.Stored);
        // a European periodical: an EAN-13 that is no ISBN
        Assert.Equal("4196281805000 00112", IssueCodeText.Find(["4 196281 805000", "00112"])?.Stored);
    }

    [Fact]
    public void Without_an_add_on_one_code_is_taken_and_different_ones_are_not()
    {
        var found = IssueCodeText.Find(["7 59606 04202 9"]);
        Assert.Equal(("0759606042029", null), (found?.Code, found?.AddOn));
        Assert.Null(IssueCodeText.Find(["759606042029", "070985307401"]));
        // with an add-on near one of them, that one
        Assert.Equal("0070985307401 00421", IssueCodeText.Find(["759606042029", "a", "b", "c", "070985307401", "00421"])?.Stored);
    }

    [Theory]
    [InlineData("7 59606 04202 8")] // wrong check digit
    [InlineData("978-3-16-148410-0")] // an ISBN is the ISBN search's
    [InlineData("Tel. 0049 89 1234567")]
    [InlineData("5960604202")] // ten digits, nothing to complete them from
    public void Other_numbers_are_not_taken(string line) => Assert.Null(IssueCodeText.Find([line, "00111"]));

    [Fact]
    public void An_add_on_is_taken_only_a_few_lines_away()
    {
        Assert.Null(IssueCodeText.Find(["7 59606 04202 9", "a", "b", "c", "00111"])?.AddOn);
        Assert.Equal("00111", IssueCodeText.Find(["00111", "a", "b", "7 59606 04202 9"])?.AddOn);
        Assert.Null(IssueCodeText.AddOnOf("001112"));
        Assert.Equal("00111", IssueCodeText.AddOnOf(" 0O1I1 > "));
    }

    [Fact]
    public void Ten_digits_under_the_bars_are_completed_from_a_known_series_code_only_with_an_add_on()
    {
        var known = new KnownUpcs(["0759606042029"]);
        Assert.Equal("0759606042029 00121", IssueCodeText.Find(["00121", "59606 04202"], known.Complete)?.Stored);
        // a misread digit outside the bars around them
        Assert.Equal("0759606042029 00121", IssueCodeText.Find(["00121", "159606-042029"], known.Complete)?.Stored);
        Assert.Null(IssueCodeText.Find(["59606 04202"], known.Complete));
        Assert.Null(IssueCodeText.Find(["00121", "59606 04203"], known.Complete));
    }

    [Fact]
    public void Two_known_codes_with_the_same_ten_digits_complete_nothing()
    {
        var known = new KnownUpcs(["0759606042029", "0059606042020", "0759606042029", "9783161484100"]);
        Assert.Null(known.Complete("5960604202"));
        Assert.Equal(0, known.Count);
        Assert.Equal("5960604202", IssueCodeText.MiddleDigits("0759606042029"));
        Assert.Null(IssueCodeText.MiddleDigits("4196281805000"));
    }
}
