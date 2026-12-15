using StripWolf.Server.Client.Logic;

namespace StripWolf.Server.Tests.Client;

public class SelectionTests
{
    private static Selection New(params string[] order) => new() { Order = () => order };

    [Fact]
    public void Ticking_starts_selection_mode_and_exit_ends_it()
    {
        var selection = New("a", "b", "c");
        var changes = 0;
        selection.Changed += () => changes++;
        Assert.False(selection.Active);

        selection.Toggle("b");
        Assert.True(selection.Active);
        Assert.Equal(["b"], selection.Ids);
        selection.Toggle("b");
        Assert.True(selection.Active);
        Assert.Equal(0, selection.Count);

        selection.Exit();
        Assert.False(selection.Active);
        Assert.Equal(3, changes);
        selection.Exit();
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Shift_selects_the_range_from_the_last_ticked_item_both_ways()
    {
        var selection = New("a", "b", "c", "d", "e");
        selection.Toggle("b");
        selection.SelectRange("d");
        Assert.Equal(["b", "c", "d"], selection.Ids);

        selection.Clear();
        selection.Toggle("e");
        selection.SelectRange("c");
        Assert.Equal(["e", "c", "d"], selection.Ids);
        Assert.Equal("c", selection.Anchor);

        // without a start it is a plain tick
        var fresh = New("a", "b");
        fresh.SelectRange("b");
        Assert.Equal(["b"], fresh.Ids);
    }

    [Fact]
    public void Select_all_adds_and_chunks_keep_requests_small()
    {
        var selection = New();
        selection.Toggle("x");
        selection.SelectAll(Enumerable.Range(0, 1200).Select(i => "id" + i).Append("x"));
        Assert.Equal(1201, selection.Count);
        Assert.Equal([500, 500, 201], selection.Chunks().Select(chunk => chunk.Count));
        Assert.Equal("x", selection.Ids[0]);
    }

    [Fact]
    public void The_bulk_edit_form_sends_only_what_was_filled_in()
    {
        var form = new BulkEditForm();
        Assert.Null(form.ForSeries(["S"], out var error));
        Assert.Null(error);

        form.AddTags = ["Kids", " fantasy", "", "kids"];
        form.Status = "ENDED";
        var series = form.ForSeries(["S"], out _)!;
        Assert.Equal(["kids", "fantasy"], series.AddTags!);
        Assert.Equal(StripWolf.Server.Contracts.Komga.SeriesStatus.Ended, series.Status);
        Assert.Null(series.Publisher);

        form.AgeRating = "abc";
        Assert.Null(form.ForSeries(["S"], out error));
        Assert.Equal("ageRating", error);

        var books = new BulkEditForm { NumberShift = "-1,5", AddAuthorName = " Jane ", AddAuthorRole = "Inker" }.ForBooks(["B"], out _)!;
        Assert.Equal(-1.5f, books.NumberShift);
        Assert.Equal(("Jane", "inker"), (books.AddAuthors![0].Name, books.AddAuthors[0].Role));
        Assert.Null(new BulkEditForm { NumberShift = "0" }.ForBooks(["B"], out _));
    }
}
