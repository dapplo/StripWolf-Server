using StripWolf.Server.Application.Identification;

namespace StripWolf.Server.Tests.Core;

public class EvidenceOrderTests
{
    private static List<PendingBook> Series(string series, int books, bool code = false) =>
        [.. Enumerable.Range(1, books).Select(number => new PendingBook($"{series}{number}", series, code))];

    private static List<string> TakeAll(EvidenceOrder order)
    {
        var taken = new List<string>();
        while (order.Take() is { } book)
        {
            taken.Add(book);
        }
        return taken;
    }

    [Fact]
    public void Series_with_a_code_come_first_then_three_books_of_every_other_series_then_the_rest()
    {
        var order = new EvidenceOrder([.. Series("a", 6), .. Series("b", 2, code: true), .. Series("c", 1), .. Series("d", 5)]);

        Assert.Equal(14, order.Count);
        Assert.Equal(["b1", "b2", "a1", "a4", "a6", "c1", "d1", "d3", "d5", "a2", "a3", "a5", "d2", "d4"], TakeAll(order));
        Assert.Equal(0, order.Count);
        Assert.Null(order.Take());
    }

    [Fact]
    public void A_find_moves_the_other_books_of_its_series_to_the_front()
    {
        var order = new EvidenceOrder([.. Series("a", 6), .. Series("d", 5)]);

        Assert.Equal("a1", order.Take());
        Assert.Equal("a4", order.Take());
        order.Found("a4");
        // a1 and a4 are taken; a6 no longer waits as a probe, the others no longer at the end
        Assert.Equal("a2", order.Peek(0));
        Assert.Equal("d1", order.Peek(4));
        Assert.Equal(["a2", "a3", "a5", "a6", "d1", "d3", "d5", "d2", "d4"], TakeAll(order));
    }

    [Fact]
    public void A_find_in_a_series_with_a_code_or_in_an_unknown_book_changes_nothing()
    {
        var order = new EvidenceOrder([.. Series("a", 4), .. Series("b", 2, code: true)]);

        order.Found("b1");
        order.Found("other");
        order.Found("a1");
        order.Found("a1");

        Assert.Equal(["b1", "b2", "a1", "a2", "a3", "a4"], TakeAll(order));
    }

    [Fact]
    public void Peek_shows_the_books_in_the_order_they_are_taken()
    {
        var books = new List<PendingBook>([.. Series("a", 5), .. Series("b", 3, code: true)]);
        var order = new EvidenceOrder(books);
        order.Take();
        order.Found("b1");

        var peeked = Enumerable.Range(0, 9).Select(order.Peek).ToList();

        Assert.Null(order.Peek(-1));
        Assert.Equal([.. TakeAll(order), null, null], peeked);
    }

    [Theory]
    [InlineData(0, new int[0])]
    [InlineData(1, new[] { 0 })]
    [InlineData(2, new[] { 0, 1 })]
    [InlineData(3, new[] { 0, 1, 2 })]
    [InlineData(10, new[] { 0, 5, 9 })]
    public void The_first_the_middle_and_the_last_book_of_a_series_are_read_first(int count, int[] expected) =>
        Assert.Equal(expected, EvidenceOrder.ProbeIndexes(count));

    [Fact]
    public void A_list_is_taken_in_its_order()
    {
        var list = new BookList(["1", "2", "3"]);

        Assert.Equal("2", list.Peek(1));
        Assert.Equal("1", list.Take());
        Assert.Equal(2, list.Count);
        Assert.Equal("3", list.Peek(1));
        Assert.Null(list.Peek(2));
        Assert.Equal("2", list.Take());
        Assert.Equal("3", list.Take());
        Assert.Null(list.Take());
        Assert.Null(list.Take());
        Assert.Equal(0, list.Count);
    }
}
