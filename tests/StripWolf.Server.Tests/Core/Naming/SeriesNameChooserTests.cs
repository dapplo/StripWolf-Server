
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

    [Theory]
    [InlineData("Thorgal (ic)", "Thorgal")]
    [InlineData("Thorgal (ic) 1-12", "Thorgal")]
    [InlineData("Thorgal (ic 1-12)", "Thorgal")]
    [InlineData("Thorgal (IC) 1-12, 15", "Thorgal")]
    [InlineData("Thorgal (ic 1-3+5-7)", "Thorgal")]
    [InlineData("Thorgal 1-38 (c)", "Thorgal")]
    [InlineData("Thorgal (c)", "Thorgal")]
    [InlineData("Thorgal [c]", "Thorgal")]
    [InlineData("Thorgal (1-12)", "Thorgal")]
    [InlineData("Thorgal (i.c.)", "Thorgal")]
    [InlineData("Thorgal (compleet)", "Thorgal")]
    [InlineData("Thorgal (incompleet 1-20)", "Thorgal")]
    [InlineData("Thorgal (complet)", "Thorgal")]
    [InlineData("Thorgal (unvollständig)", "Thorgal")]
    [InlineData("Thorgal (komplett)", "Thorgal")]
    [InlineData("Thorgal.(ic).1-12", "Thorgal")]
    [InlineData("Thorgal(ic)", "Thorgal")]
    [InlineData("Thorgal (ic) - Die Saga", "Thorgal - Die Saga")]
    public void Collection_status_tags_and_their_issue_ranges_are_dropped(string folder, string title)
    {
        Assert.Equal(title, SeriesNameChooser.Choose(folder, []));
    }

    [Theory]
    [InlineData("Batman (2016)")]
    [InlineData("Batman (2016-2020)")]
    [InlineData("Spirou (Carlsen)")]
    [InlineData("Die 1-2-3 Bande")]
    [InlineData("Catwoman (Comic)")]
    [InlineData("100 Bullets")]
    public void Other_brackets_and_numbers_stay(string folder)
    {
        Assert.Equal(folder, SeriesNameChooser.Choose(folder, []));
    }

    [Fact]
    public void A_folder_that_is_only_a_tag_keeps_its_name()
    {
        Assert.Equal("(ic)", SeriesNameChooser.Choose("(ic)", []));
    }

    [Fact]
    public void Without_the_tag_the_books_spelling_matches_the_folder()
    {
        Assert.Equal("Die Schiffbrüchigen von Ythaq", SeriesNameChooser.Choose("die schiffbruechigen von ythaq (ic) 1-12", ["Die Schiffbrüchigen von Ythaq"], NamingRules.For(["de"])));
    }
}
