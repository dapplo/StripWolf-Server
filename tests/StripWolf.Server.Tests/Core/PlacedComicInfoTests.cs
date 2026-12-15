using System.Text;
using StripWolf.Server.Application.Imports;

namespace StripWolf.Server.Tests.Core;

/// <summary>Only the gaps of a placed CBZ's ComicInfo.xml are filled; values, unknown elements and broken documents are left alone</summary>
public sealed class PlacedComicInfoTests
{
    private static readonly ComicInfoGaps Gaps = new("Saga", "3", "The Return", "9781234567897", 12);

    private static string? Fill(string? xml) =>
        PlacedComicInfo.Fill(xml is null ? null : Encoding.UTF8.GetBytes(xml), Gaps) is { } bytes ? Encoding.UTF8.GetString(bytes) : null;

    [Fact]
    public void A_new_document_gets_every_value_in_schema_order()
    {
        var xml = Fill(null)!;
        var order = new[] { "<Title>The Return</Title>", "<Series>Saga</Series>", "<Number>3</Number>", "<PageCount>12</PageCount>", "<GTIN>9781234567897</GTIN>" };
        Assert.All(order, element => Assert.Contains(element, xml, StringComparison.Ordinal));
        Assert.Equal(order, order.OrderBy(element => xml.IndexOf(element, StringComparison.Ordinal)));
    }

    [Fact]
    public void Values_and_unknown_elements_are_kept_and_empty_ones_filled()
    {
        var xml = Fill("<ComicInfo><Series>Other</Series><Number> </Number><Custom>x</Custom><GTIN>978000</GTIN></ComicInfo>")!;
        Assert.Contains("<Series>Other</Series>", xml, StringComparison.Ordinal);
        Assert.Contains("<Number>3</Number>", xml, StringComparison.Ordinal);
        Assert.Contains("<Custom>x</Custom>", xml, StringComparison.Ordinal);
        Assert.Contains("<GTIN>978000</GTIN>", xml, StringComparison.Ordinal);
        Assert.True(xml.IndexOf("<Title>", StringComparison.Ordinal) < xml.IndexOf("<Series>", StringComparison.Ordinal));
    }

    [Fact]
    public void Nothing_missing_or_an_unreadable_document_changes_nothing()
    {
        Assert.Null(Fill("<ComicInfo><Title>a</Title><Series>b</Series><Number>1</Number><PageCount>2</PageCount><GTIN>3</GTIN></ComicInfo>"));
        Assert.Null(Fill("<ComicInfo><Title>broken"));
        Assert.Null(Fill("<!DOCTYPE x [<!ENTITY e \"boom\">]><ComicInfo><Title>&e;</Title></ComicInfo>"));
        Assert.Null(Fill("<Other />"));
    }
}
