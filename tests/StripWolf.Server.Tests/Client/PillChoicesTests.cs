using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

public sealed class PillChoicesTests
{
    private static readonly string[] Known = ["adventure", "humor", "science fiction", "fantasy", "Historical"];

    [Fact]
    public void With_nothing_typed_every_value_in_use_that_is_not_picked_is_offered()
    {
        var matches = PillChoices.Matches(Known, ["humor"], "");

        Assert.Equal(["adventure", "fantasy", "Historical", "science fiction"], matches);
    }

    [Fact]
    public void Values_starting_with_the_typed_text_come_before_values_containing_it()
    {
        var matches = PillChoices.Matches(["fantasy", "science fiction", "fiction", "non-fiction"], [], "FIC");

        Assert.Equal(["fiction", "non-fiction", "science fiction"], matches);
    }

    [Fact]
    public void A_picked_value_is_not_offered_again_whatever_its_case()
    {
        Assert.DoesNotContain("Historical", PillChoices.Matches(Known, ["historical"], "hist"));
    }

    [Fact]
    public void Long_lists_are_cut_so_typing_narrows_them()
    {
        var known = Enumerable.Range(0, 500).Select(i => $"tag {i:000}").ToList();

        Assert.Equal(PillChoices.MaxShown, PillChoices.Matches(known, [], "").Count);
        Assert.Equal(["tag 123"], PillChoices.Matches(known, [], "123"));
    }

    [Theory]
    [InlineData("signed edition", "signed edition")]
    [InlineData("  new one ", "new one")]
    [InlineData("HUMOR", null)] // in use: picked from the list instead
    [InlineData("fantasy", null)] // already picked
    [InlineData("   ", null)]
    public void Only_text_that_is_neither_in_use_nor_picked_is_offered_as_new(string typed, string? expected)
    {
        Assert.Equal(expected, PillChoices.NewValue(Known, ["fantasy"], typed));
    }

    [Theory]
    [InlineData("historical", "Historical")] // keeps the spelling already in use
    [InlineData("noir", "noir")]
    [InlineData("Fantasy", null)]
    [InlineData("", null)]
    public void Confirming_typed_text_picks_the_known_spelling(string typed, string? expected)
    {
        Assert.Equal(expected, PillChoices.Resolve(Known, ["fantasy"], typed));
    }

    [Fact]
    public void A_comma_confirms_what_was_typed_before_it()
    {
        var (done, rest) = PillChoices.SplitTyped("humor, kids ,, sci");

        Assert.Equal(["humor", "kids"], done);
        Assert.Equal("sci", rest);
        var (none, plain) = PillChoices.SplitTyped("plain");
        Assert.Empty(none);
        Assert.Equal("plain", plain);
    }

    [Fact]
    public void A_bulk_edit_pill_stays_one_value_even_with_commas_or_semicolons()
    {
        var edit = new BulkEditForm { AddTags = ["kids;family", "signed, numbered"], RemoveGenres = ["sci-fi, space"] }.ForSeries(["S"], out _)!;

        Assert.Equal(["kids;family", "signed, numbered"], edit.AddTags!);
        Assert.Equal(["sci-fi, space"], edit.RemoveGenres!);
    }
}
