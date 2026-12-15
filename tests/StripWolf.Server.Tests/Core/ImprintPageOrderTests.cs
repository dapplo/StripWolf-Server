using StripWolf.Server.Application.Ocr;

namespace StripWolf.Server.Tests.Core;

/// <summary>The OCR tries a library's imprint page candidates where its ISBNs were found most often, once it has enough finds</summary>
public sealed class ImprintPageOrderTests
{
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
    public void The_fixed_order_is_kept_until_enough_finds()
    {
        var few = ImprintPageOrder.From([(47, 48, ImprintPageOrder.MinFinds - 1), (48, 48, 500)]);
        Assert.False(few.Learned);
        Assert.Equal(ImprintPages.Candidates(48), few.Candidates(48));
    }

    [Fact]
    public void Learned_pages_come_first_and_no_page_is_dropped()
    {
        // French albums: the last inner page; some on page 3
        var order = ImprintPageOrder.From([(47, 48, 40), (63, 64, 20), (3, 48, 10)]);
        Assert.True(order.Learned);
        Assert.Equal(70, order.Finds);

        var candidates = order.Candidates(48);

        Assert.Equal([47, 3, 2, 4], candidates.Take(4));
        Assert.Equal(ImprintPages.Candidates(48).Order(), candidates.Order());
    }
}
