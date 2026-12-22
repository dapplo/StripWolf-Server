using StripWolf.Server.Tests.Data;
using StripWolf.Formats.Catalogues;

namespace StripWolf.Server.Tests.Core;

/// <summary>The pace of the background title search per catalogue (docs/isbn-lookup.md, "Matching by title")</summary>
public class TitleMatchPaceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Searches_are_spaced_and_refusals_double_the_spacing_up_to_a_limit()
    {
        var clock = new TestClock(Start);
        var options = new StripWolfOptions();
        options.IsbnLookup.TitleMatchIntervalSeconds = 60;
        var pace = new TitleMatchPace(options, clock);

        // never searched: now
        Assert.True(pace.NextAt("DNB", null) <= Start);
        pace.Searched("DNB", CatalogueOutcome.NotFound, null);
        Assert.Equal(Start.AddMinutes(1), pace.NextAt("DNB", null));
        // other catalogues have their own pace
        Assert.True(pace.NextAt("KB", null) <= Start);

        // a refusal with a Retry-After: the block's end plus the doubled spacing
        pace.Searched("DNB", CatalogueOutcome.RateLimited, Start.AddMinutes(10));
        Assert.Equal(TimeSpan.FromMinutes(2), pace.Spacing("DNB"));
        Assert.Equal(Start.AddMinutes(12), pace.NextAt("DNB", null));
        // a block set by anyone else's request (an ISBN lookup) counts too
        Assert.Equal(Start.AddMinutes(32), pace.NextAt("DNB", Start.AddMinutes(30)));

        for (var i = 0; i < 10; i++)
        {
            pace.Searched("DNB", CatalogueOutcome.Failed, null);
        }
        Assert.Equal(TimeSpan.FromMinutes(1 << TitleMatchPace.MaxDoublings), pace.Spacing("DNB"));

        // every answer halves it again
        pace.Searched("DNB", CatalogueOutcome.Found, null);
        Assert.Equal(TimeSpan.FromMinutes(32), pace.Spacing("DNB"));
        Assert.Equal(Start.AddMinutes(32), pace.NextAt("DNB", null));
    }
}
