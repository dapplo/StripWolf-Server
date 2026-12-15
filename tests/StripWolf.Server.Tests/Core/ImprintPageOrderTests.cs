using StripWolf.Server.Application.Ocr;

namespace StripWolf.Server.Tests.Core;

/// <summary>The OCR tries a library's pages where its ISBNs were found most often, once it has enough finds</summary>
public sealed class ImprintPageOrderTests
{
    private static List<(int, bool)> Fixed(int pageCount) => [.. ImprintPages.Candidates(pageCount).Select(page => (page, false)), (pageCount, true)];

    [Fact]
    public void Pages_are_counted_from_the_front_or_from_the_back()
    {
        Assert.Equal(new ImprintSlot(false, 4), ImprintSlot.Of(4, 48));
        Assert.Equal(new ImprintSlot(true, 1), ImprintSlot.Of(47, 48));
        Assert.Equal(new ImprintSlot(true, 0), ImprintSlot.Of(48, 48));
        Assert.True(ImprintSlot.Of(48, 48).IsBackCover);
        // a short book: its inner pages are front pages
        Assert.Equal(new ImprintSlot(false, 9), ImprintSlot.Of(9, 10));
    }

    [Fact]
    public void The_fixed_order_with_the_back_cover_last_is_kept_until_enough_finds()
    {
        var few = ImprintPageOrder.From([(47, 48, ImprintPageOrder.MinFinds - 1)]);
        Assert.False(few.Learned);
        Assert.Equal(Fixed(48), few.Plan(48));
        Assert.Equal([(2, true)], ImprintPageOrder.Default.Plan(2));
    }

    [Fact]
    public void Learned_pages_come_first_and_no_page_is_dropped()
    {
        // French albums: the last inner page; some on page 3
        var order = ImprintPageOrder.From([(47, 48, 40), (63, 64, 20), (3, 48, 10)]);
        Assert.True(order.Learned);
        Assert.Equal(70, order.Finds);

        var plan = order.Plan(48);

        Assert.Equal([(47, false), (3, false), (2, false), (4, false)], plan.Take(4));
        Assert.Equal(Fixed(48).Order(), plan.Order());
        Assert.Equal((48, true), plan[^1]);
    }

    [Fact]
    public void The_back_cover_moves_up_when_it_is_where_the_isbns_are()
    {
        var order = ImprintPageOrder.From([(48, 48, 60), (4, 48, 20)]);

        Assert.Equal([(48, true), (4, false), (2, false)], order.Plan(48).Take(3));
    }
}
