using StripWolf.Server.Domain;

namespace StripWolf.Server.Tests.Core;

/// <summary>The arithmetic of the bulk edits (Domain/Books/BulkEdits.cs)</summary>
public class BulkEditTests
{
    [Fact]
    public void Values_are_added_and_removed_one_by_one_in_lower_case()
    {
        Assert.Equal(["keep", "new"], BulkValues.Apply(["old", "keep"], [" New ", "KEEP"], ["Old"]));
        Assert.Null(BulkValues.Apply(["a", "b"], ["A"], ["c"]));
        Assert.Null(BulkValues.Apply(["a"], null, [" "]));
    }

    [Theory]
    [InlineData("3", 2f, "5")]
    [InlineData("1.5", 1f, "2.5")]
    [InlineData("10", -0.5f, "9.5")]
    [InlineData("3a", 1f, "3a")]
    [InlineData("", 1f, "")]
    public void Numbers_shift_when_they_are_plain_numbers(string number, float shift, string expected) =>
        Assert.Equal(expected, BookBulkEdit.ShiftNumber(number, shift));

    [Fact]
    public void A_series_that_has_every_value_gets_no_patch()
    {
        var current = new SeriesMetadata { Tags = ["kids"], Status = "ENDED", Publisher = "Dupuis" };
        Assert.Null(new SeriesBulkEdit(["S"], AddTags: ["Kids"], Status: SeriesStatus.Ended, Publisher: " Dupuis ").PatchFor(current));

        var patch = new SeriesBulkEdit(["S"], AddTags: ["new"], AgeRating: 12).PatchFor(current)!;
        Assert.Equal(["kids", "new"], patch.Tags.Value!);
        Assert.True(patch.TagsLock);
        Assert.Equal(12, patch.AgeRating.Value);
        Assert.True(patch.AgeRatingLock);
        Assert.Null(patch.Status);
        Assert.False(patch.Genres.IsSet);
    }

    [Fact]
    public void Book_authors_are_added_once_and_removed_by_name_and_role()
    {
        var current = new BookMetadata { Authors = [new Author("Hergé", "writer"), new Author("Unknown", "writer")], Number = "7", NumberSort = 7 };
        var patch = new BookBulkEdit(["B"], AddAuthors: [new Author("hergé", "Writer"), new Author("Bob", "Inker")], RemoveAuthors: [new Author("unknown", "WRITER")])
            .PatchFor(current)!;
        Assert.Equal([("Hergé", "writer"), ("Bob", "inker")], patch.Authors.Value!.Select(a => (a.Name!, a.Role!)));
        Assert.Null(patch.Number);

        var shifted = new BookBulkEdit(["B"], NumberShift: 2).PatchFor(current)!;
        Assert.Equal(("9", 9f), (shifted.Number, shifted.NumberSort!.Value));
        Assert.True(new BookBulkEdit(["B"], NumberShift: 0).IsEmpty);
        Assert.Null(new BookBulkEdit(["B"], AddAuthors: [new Author("Hergé", "writer")]).PatchFor(current));
    }
}
