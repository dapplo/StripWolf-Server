using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.Tests.Core;

/// <summary>Names as the catalogues of a real collection wrote them</summary>
public class CreatorNamesTests
{
    [Theory]
    [InlineData("... Franquin", "Franquin")]
    [InlineData("Franquin ... (Andr\u00e9)", "Franquin")]
    [InlineData("Adam Kubert [10434]", "Adam Kubert")]
    [InlineData("Bruno (Strips) Marchand", "Bruno Marchand")]
    [InlineData("Hermann (is Hermann Huppen is Hermann Huppen.)", "Hermann")]
    [InlineData("Re\u0301gis Loisel", "R\u00e9gis Loisel")]
    [InlineData("J.G. Jones", "J.G. Jones")]
    [InlineData("L\u00e9o", "L\u00e9o")]
    [InlineData("(anonymous)", "(anonymous)")]
    [InlineData("Studio (open", "Studio (open")]
    [InlineData("...", "...")]
    public void Catalogue_notes_are_no_part_of_a_name(string written, string expected) => Assert.Equal(expected, CreatorNames.Clean(written));

    [Fact]
    public void A_first_name_the_catalogue_does_not_know_is_left_out() => Assert.Equal("Franquin", BookRecords.DisplayName("Franquin, ..."));
}
