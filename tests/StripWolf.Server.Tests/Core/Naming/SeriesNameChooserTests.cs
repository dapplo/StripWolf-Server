using StripWolf.Server.Domain.Naming;

namespace StripWolf.Server.Tests.Core.Naming;

public class SeriesNameChooserTests
{
    [Fact]
    public void Robins_Ythaq_folder_gets_the_nicest_spelling_of_its_books()
    {
        var series = BookNameParserTests.Ythaq.Select(name => BookNameParser.Parse(name).Series);

        Assert.Equal("Die Schiffbrüchigen von Ythaq", SeriesNameChooser.Choose("Comic  die.schiffbruechigen.von.ythaq", series));
        Assert.Equal("Die Schiffbrüchigen von Ythaq", SeriesNameChooser.Choose("Comic  die.schiffbruechigen.von.ythaq", series, NamingRules.For(["de"])));
    }

    [Fact]
    public void Umlauts_match_their_spelled_out_form_only_with_German_rules()
    {
        var series = new[] { "Die Schiffbrüchigen von Ythaq", "die schiffbruechigen von ythaq" };

        // English rules fold ü to u, so only the lower-case spelling matches the folder
        Assert.Equal("Die schiffbruechigen von ythaq", SeriesNameChooser.Choose("die.schiffbruechigen.von.ythaq", series, NamingRules.For(["en"])));
    }

    [Fact]
    public void A_folder_without_matching_books_is_made_readable()
    {
        Assert.Equal("Die schiffbruechigen von ythaq", SeriesNameChooser.Choose("die.schiffbruechigen.von.ythaq", [null, "Something else"]));
        Assert.Equal("Spirou und Fantasio", SeriesNameChooser.Choose("Spirou_und_Fantasio", []));
    }

    [Fact]
    public void A_short_word_of_the_folder_does_not_replace_it()
    {
        Assert.Equal("Asterix und Obelix Sammelband", SeriesNameChooser.Choose("Asterix und Obelix Sammelband", ["Asterix"]));
    }

    [Fact]
    public void The_folders_own_spelling_counts_when_it_is_nicer()
    {
        Assert.Equal("Die Schiffbrüchigen von Ythaq", SeriesNameChooser.Choose("Die Schiffbrüchigen von Ythaq", ["die schiffbruechigen von ythaq"]));
    }
}
