using StripWolf.Server.Application.RemoteSync;
using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Server;

/// <summary>Recognizing a remote book that is here in another file (docs/imports.md, "The same comic in another file")</summary>
public sealed class LocalBookNamesTests
{
    private static readonly HashSet<string> SameLanguage = [];

    private static LocalBookName Local(string series, string file, string title = "", string library = "L") => new(file, library, series, series, file, title, false);

    private static RemoteBook Remote(string series, string file, string title = "") => new("r", "s", "R", series, null, file, 1, "", "", false, title);

    [Theory]
    // the same file name with another ending; Komga gives the file name as the title
    [InlineData("Bosliefje", "Bosliefje - 01 - Julien.cbz", "Bosliefje", "Bosliefje - 01 - Julien.cbr", true)]
    // spelling, accents, scanner remarks, collection status tags
    [InlineData("Carthago", "Carthago - 01 - De Laguna Van Fortuna.cbz", "Carthago (ic) 1-3", "Carthago - 01 - De Lagune Van Fortuna.cbr", true)]
    [InlineData("Alex", "Alex - 26 - De Iberier.cbz", "Alex", "Alex - 26 - De Iberi\u00ebr.cbr", true)]
    [InlineData("Artemis Fowl", "Artemis Fowl - 02 - The Arctische Incident.cbz", "Artemis Fowl", "Artemis Fowl - 02 - Het Arctische Incident.cbr", true)]
    [InlineData("Agatha Christie", "Agatha Christie - 02 - De Geheime Tegenstander.cbz", "Agatha Christie", "Agatha Christie - 02 - Beresford -- De Geheime Tegenstander.cbr", true)]
    // titles that say only the number
    [InlineData("Appleseed", "Appleseed - 01 - Deel 1.cbz", "Appleseed", "Appleseed - 01 - Appleseed 01.cbr", true)]
    [InlineData("Terug Naar Aldebaran", "Terug Naar Aldebaran - 01 - 1e Episode.cbz", "Terug Naar Aldebaran", "Terug Naar Aldebaran - 01 - Episode 1.cbr", true)]
    [InlineData("Bellatrix", "Bellatrix - 02 - 2e Episode.cbz", "Bellatrix", "Bellatrix 02 - Episode 2.cbr", true)]
    [InlineData("Terug Naar Aldebaran", "Terug Naar Aldebaran - 03 - 3e Episode.cbz", "Terug Naar Aldebaran", "Terug Naar Aldebaran - 02 - Episode 2.cbr", false)]
    // "and" as a word or a sign, in the title and in the series
    [InlineData("Image Special", "Image Special - 17 - Sam En Twitch Deel 1.cbz", "Image Special", "Image Special - 17 - Sam & Twitch Deel 1.cbr", true)]
    [InlineData("Image Special", "Image Special - 17 - Sam En Twitch Deel 1.cbz", "Image Special", "Image Special - 17 - Sam & Twitch Deel 2.cbr", false)]
    [InlineData("Dickens En Dickens", "Dickens En Dickens - 01 - Dickens En Dickens.cbz", "Dickens & Dickens", "Dickens & Dickens - 01 - Dickens & Dickens.cbr", true)]
    // other spaces
    [InlineData("Humo Presenteert", "Humo Presenteert - 07 - Spider-Man -- Big Time Deel 2.cbz", "Humo Presenteert", "Humo Presenteert - 07 - Spiderman - Big Time Deel 2.cbr", true)]
    [InlineData("Een Nacht In Rome", "Een Nacht In Rome - A01 - Achter De Schermen Van Een Nacht In Rome.cbz", "Een Nacht In Rome", "Een Nacht In Rome - A01 - Achter De Schermen VanEen Nacht In Rome.cbr", true)]
    [InlineData("Saga", "Saga - 01 - Boek Van Vuur 1 1.cbz", "Saga", "Saga - 01 - Boek Van Vuur 11.cbr", false)]
    // another number, another title (another language, another cycle)
    [InlineData("Bosliefje", "Bosliefje - 02 - Julien.cbz", "Bosliefje", "Bosliefje - 01 - Julien.cbr", false)]
    [InlineData("Azimut", "Azimut - 01 - Avonturiers Van De Verloren Tijd.cbz", "Azimut", "Azimut 01 Jaeger der verlorenen Zeit.cbr", false)]
    [InlineData("Alex", "Alex - A26 - De Reizen Van Alex - De Azteken.cbz", "Alex", "Alex - A26 - De Reizen Van Alex De Gladiatoren.cbr", false)]
    [InlineData("Saga", "Saga - 01 - Boek II.cbz", "Saga", "Saga - 01 - Boek III.cbr", false)]
    // a title on one side only does not tell the language
    [InlineData("Azimut", "Azimut 01.cbz", "Azimut", "Azimut 01 Jaeger der verlorenen Zeit.cbr", false)]
    // no titles: the series of the file names and the years count
    [InlineData("Secret Six", "Secret Six v3 006 (2009).cbz", "Secret Six v3", "Secret Six v3 006 (2009) (digital).cbr", true)]
    [InlineData("Assassin's Creed", "Assassin's Creed 001.cbz", "Assassin's Creed", "Assassin's Creed - Locus 001 (2016).cbr", false)]
    [InlineData("Batman", "Batman 001 (2011).cbz", "Batman", "Batman 001 (2016).cbr", false)]
    // another series
    [InlineData("Apache", "01.cbz", "Bosliefje", "01.cbr", false)]
    public void Series_number_and_title_decide(string remoteSeries, string remoteFile, string localSeries, string localFile, bool same)
    {
        LocalBookName[] books = [Local(localSeries, localFile)];
        var remote = Remote(remoteSeries, remoteFile, Path.GetFileNameWithoutExtension(remoteFile));
        Assert.Equal(same, new LocalBookNames(books).Find(remote, SameLanguage) is not null);
        if (same)
        {
            // what the import reads from the database holds it
            Assert.True(LocalBookNames.Candidates([remote])(books[0]));
        }
    }

    [Fact]
    public void A_title_from_a_catalogue_does_not_hide_the_same_file_name()
    {
        var names = new LocalBookNames([Local("Secret Six v3", "Secret Six v3 006 (2009).cbr", "Depths, Part One")]);
        Assert.NotNull(names.Find(Remote("Secret Six v3", "Secret Six v3 006 (2009).cbz", "Secret Six v3 006 (2009)"), SameLanguage));
    }

    [Fact]
    public void Without_a_title_a_library_in_another_language_does_not_match()
    {
        Library[] libraries = [new() { Id = "de", Name = "Deutsch" }, new() { Id = "nl", Name = "Nederlands" }, new() { Id = "x", Name = "Comics" }];
        var other = RemoteSyncMatching.InOtherLanguage("Nederlandse Strips", libraries);
        Assert.Equal(["de"], other);
        Assert.Empty(RemoteSyncMatching.InOtherLanguage("Comics", libraries));
        var remote = Remote("Bloodline", "Bloodline - 01 - Deel 1.cbz");
        Assert.Null(new LocalBookNames([Local("Bloodline", "Bloodline - 01.cbr", library: "de")]).Find(remote, other));
        Assert.NotNull(new LocalBookNames([Local("Bloodline", "Bloodline - 01.cbr", library: "nl")]).Find(remote, other));
        Assert.Null(new LocalBookNames([Local("Bloodline", "Bloodline - 01 - Episode 1.cbr", library: "de")]).Find(Remote("Bloodline", "Bloodline - 01 - 1e Episode.cbz"), other));
        // a title is of one language: it matches anywhere
        Assert.NotNull(new LocalBookNames([Local("Bloodline", "Bloodline - 02 - De Klopjacht.cbr", library: "de")]).Find(Remote("Bloodline", "Bloodline - 02 - De Klopjacht.cbz"), other));
    }

    [Fact]
    public void One_shots_match_by_their_name()
    {
        var names = new LocalBookNames([Local("x", "De Kronieken van Panchrysia.cbr") with { Oneshot = true }]);
        Assert.NotNull(names.Find(Remote("y", "De kronieken van Panchrysia (2014).cbz") with { Oneshot = true }, SameLanguage));
        Assert.Null(names.Find(Remote("y", "De kronieken van Conan (2014).cbz") with { Oneshot = true }, SameLanguage));
    }
}
