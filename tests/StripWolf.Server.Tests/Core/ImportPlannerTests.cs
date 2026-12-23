using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>When an imported file is placed by itself, and where (docs/imports.md, "When the server is sure")</summary>
public class ImportPlannerTests
{
    private static readonly NamingRules Rules = NamingRules.For(["de", "en"]);

    private static readonly ImportSeriesCandidate Thorgal = new("s1", "Thorgal (ic) 1-12", "Thorgal", "Thorgal (ic) 1-12");
    private static readonly ImportSeriesCandidate Asterix = new("s2", "Asterix", "Asterix", "Franco-Belgian/Asterix");

    private static ImportPlan Plan(IReadOnlyList<ImportClue> clues, string original = "file", params string[] taken) =>
        ImportPlanner.Plan(clues, new ImportSeriesIndex([Thorgal, Asterix], Rules), id => id == Thorgal.Id ? taken.ToHashSet() : new HashSet<string>(), original);

    [Fact]
    public void A_file_name_that_names_one_existing_series_is_sure()
    {
        var plan = Plan([new ImportClue(ImportSources.FileName, "Thorgal", "13", "Die Kinder der Sterne")], "Thorgal 13 - Die Kinder der Sterne");

        Assert.True(plan.Sure);
        Assert.Equal("s1", plan.Target!.SeriesId);
        // the series' folder, status tags and all
        Assert.Equal("Thorgal (ic) 1-12", plan.Target.Folder);
        Assert.Equal("Thorgal 13 - Die Kinder der Sterne", plan.Target.FileName);
    }

    [Fact]
    public void A_series_in_a_sub_folder_keeps_its_folder()
    {
        var plan = Plan([new ImportClue(ImportSources.ComicInfo, "Asterix", "5", "Tour de France")]);

        Assert.True(plan.Sure);
        Assert.Equal("Franco-Belgian/Asterix", plan.Target!.Folder);
        Assert.Equal("Asterix 05 - Tour de France", plan.Target.FileName);
    }

    [Fact]
    public void A_number_the_series_has_waits()
    {
        var plan = Plan([new ImportClue(ImportSources.FileName, "Thorgal", "012", null)], "thorgal_12", "12");

        Assert.False(plan.Sure);
        Assert.Equal(ImportReasons.NumberTaken, plan.Reason);
        Assert.Equal("s1", plan.Target!.SeriesId);
    }

    [Fact]
    public void Without_a_number_it_waits()
    {
        var plan = Plan([new ImportClue(ImportSources.FileName, "Asterix", null, null), new ImportClue(ImportSources.Folder, "Asterix")]);

        Assert.False(plan.Sure);
        Assert.Equal(ImportReasons.NoNumber, plan.Reason);
    }

    [Fact]
    public void A_new_series_needs_two_sources_that_agree()
    {
        var one = Plan([new ImportClue(ImportSources.FileName, "Saga", "1", null)], "Saga_v01");
        Assert.False(one.Sure);
        Assert.Equal(ImportReasons.OneSource, one.Reason);
        Assert.Null(one.Target!.SeriesId);
        Assert.Equal("Saga", one.Target.Folder);

        var two = Plan([new ImportClue(ImportSources.FileName, "saga", "1", null), new ImportClue(ImportSources.Folder, "Saga")], "saga_v01");
        Assert.True(two.Sure);
        // the better source's spelling (the folder's beats the file name's)
        Assert.Equal("Saga", two.Target!.Series);
        Assert.Equal("Saga 01", two.Target.FileName);
    }

    [Fact]
    public void Names_that_point_at_two_series_wait()
    {
        var plan = Plan([new ImportClue(ImportSources.ComicInfo, "Asterix", "3", null), new ImportClue(ImportSources.FileName, "Thorgal", "3", null)]);

        Assert.False(plan.Sure);
        Assert.Equal(ImportReasons.SeveralSeries, plan.Reason);
        // both, so the import can name them and look for the number in each
        Assert.Equal(["s1", "s2"], plan.Matched.Select(series => series.Id).Order());
    }

    [Theory]
    [InlineData("Legendariers, De", "De Legendariërs")]
    [InlineData("De Legendariërs", "Legendariers, De")]
    [InlineData("Legendariers, De (ic) 1-9", "de legendariers")]
    [InlineData("Geheim, Het", "Het Geheim")]
    [InlineData("Boys, The", "The Boys")]
    [InlineData("Schlümpfe, Die", "Die Schlümpfe")]
    [InlineData("Autre Monde, L'", "L'Autre Monde")]
    public void An_article_in_front_or_at_the_end_is_the_same_name(string folder, string named)
    {
        var series = new ImportSeriesCandidate("s", folder, folder, folder);
        // as on the NAS: the folder says one, the file name and the catalogue the other
        var plan = ImportPlanner.Plan([
            new ImportClue(ImportSources.Folder, folder),
            new ImportClue(ImportSources.FileName, named, "21", null),
            new ImportClue(ImportSources.Catalogue, named, "21", null),
        ], new ImportSeriesIndex([series], NamingRules.For(["nl"])), _ => new HashSet<string>(), "file");

        Assert.True(plan.Sure, plan.Reason);
        Assert.Equal("s", plan.Target!.SeriesId);
    }

    [Theory]
    [InlineData("Legendariers", "De Legendariers")] // without any article it may be another series
    [InlineData("Het Geheim", "De Geheim")]
    [InlineData("Legendariers De", "De Legendariers")] // only after a comma
    [InlineData("Lobbes, Dela", "Dela Lobbes")]
    public void Other_names_stay_different(string one, string other) =>
        Assert.NotEqual(ImportPlanner.Key(one, Rules), ImportPlanner.Key(other, Rules));

    [Fact]
    public void A_catalogue_and_the_file_agree_on_a_new_series()
    {
        var plan = Plan([
            new ImportClue(ImportSources.Catalogue, "Die Schiffbrüchigen von Ythaq", "1", "Terra incognita", "9783868690010", "DNB"),
            new ImportClue(ImportSources.FileName, "die schiffbruechigen von ythaq", "01", "terra incognita"),
        ], "die.schiffbruechigen.von.ythaq.01--terra.incognita");

        Assert.True(plan.Sure);
        Assert.Equal("Die Schiffbrüchigen von Ythaq", plan.Target!.Series);
        Assert.Equal("1", plan.Target.Number);
        Assert.Equal("Die Schiffbrüchigen von Ythaq 01 - Terra incognita", plan.Target.FileName);
    }

    [Fact]
    public void Nothing_named_waits_without_a_proposal()
    {
        var plan = Plan([new ImportClue(ImportSources.FileName, null, "4", null)]);

        Assert.False(plan.Sure);
        Assert.Equal(ImportReasons.NoSeries, plan.Reason);
        Assert.Null(plan.Target);
    }

    [Theory]
    [InlineData("007", "7")]
    [InlineData(" 12,5 ", "12.5")]
    [InlineData("12.0", "12")]
    [InlineData("0", "0")]
    [InlineData("3A", "3a")]
    [InlineData("", null)]
    public void Numbers_are_compared_normalized(string number, string? expected) =>
        Assert.Equal(expected, ImportPlanner.NormalizeNumber(number));

    [Theory]
    [InlineData("Saga", "1", null, "x", "Saga 01")]
    [InlineData("Saga", "12", "Title", "x", "Saga 12 - Title")]
    [InlineData("Saga", "1.5", null, "x", "Saga 01.5")]
    [InlineData("Saga", null, "Title", "x", "Saga - Title")]
    [InlineData("Saga", null, null, "original", "original")]
    public void File_names_follow_the_series_naming(string series, string? number, string? title, string original, string expected) =>
        Assert.Equal(expected, ImportPlanner.FileName(series, number, title, original, Rules));

    [Fact]
    public void New_folders_are_safe_names() =>
        Assert.Equal("AC DC Live", ImportPlanner.NewFolder("AC/DC: Live"));
}
