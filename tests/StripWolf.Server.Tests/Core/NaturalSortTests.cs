using StripWolf.Server.Domain.Sorting;

namespace StripWolf.Server.Tests.Core;

public class NaturalSortTests
{
    [Fact]
    public void Numbers_compare_by_value_and_case_is_ignored()
    {
        var names = new List<string> { "page10.jpg", "Page2.jpg", "page1.jpg", "page3-4.jpg", "page003b.jpg", "cover.jpg" };
        names.Sort(NaturalComparer.Instance);

        // After the equal number 3, '-' sorts before 'b'
        Assert.Equal(["cover.jpg", "page1.jpg", "Page2.jpg", "page3-4.jpg", "page003b.jpg", "page10.jpg"], names);
    }

    [Fact]
    public void Huge_numbers_do_not_overflow()
    {
        var names = new List<string> { "a99999999999999999999999.jpg", "a100000000000000000000000.jpg", "a2.jpg" };
        names.Sort(NaturalComparer.Instance);

        Assert.Equal(["a2.jpg", "a99999999999999999999999.jpg", "a100000000000000000000000.jpg"], names);
    }

    [Fact]
    public void Order_is_total_and_deterministic()
    {
        Assert.NotEqual(0, NaturalComparer.Instance.Compare("Page1", "page1"));
        Assert.NotEqual(0, NaturalComparer.Instance.Compare("page01", "page1"));
        Assert.True(NaturalComparer.Instance.Compare("page1", "page01") < 0);
        Assert.Equal(0, NaturalComparer.Instance.Compare("same", "same"));
        Assert.True(NaturalComparer.Instance.Compare(null, "a") < 0);
    }

    [Fact]
    public void Paths_sort_folder_by_folder()
    {
        var names = new List<string> { "ch10/p1.jpg", "ch2/p10.jpg", "ch2/p1.jpg", "ch2\\p2.png", "cover.jpg" };
        names.Sort(NaturalPathComparer.Instance);

        Assert.Equal(["ch2/p1.jpg", "ch2\\p2.png", "ch2/p10.jpg", "ch10/p1.jpg", "cover.jpg"], names);
    }

    [Fact]
    public void Series_names_sort_naturally()
    {
        var names = new List<string> { "Asterix 10", "asterix 9", "Asterix 100", "Batman" };
        names.Sort(NaturalComparer.Instance);

        Assert.Equal(["asterix 9", "Asterix 10", "Asterix 100", "Batman"], names);
    }
}
