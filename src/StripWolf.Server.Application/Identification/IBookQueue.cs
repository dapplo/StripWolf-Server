namespace StripWolf.Server.Application.Identification;

/// <summary>
/// The books a search (<see cref="BookSearchRunner"/>) still has to take, in the order it takes them; several workers take from it
/// at the same time, so every member is thread-safe
/// </summary>
public interface IBookQueue
{
    /// <summary>The books not taken yet</summary>
    int Count { get; }

    /// <summary>The next book, null when all are taken</summary>
    string? Take();

    /// <summary>The book <paramref name="places"/> places after the next one (0 is the next one) as the order stands now, null when there is none</summary>
    string? Peek(int places);
}

/// <summary>Books taken in the order of a list</summary>
public sealed class BookList(IReadOnlyList<string> books) : IBookQueue
{
    private int _next;

    public int Count => Math.Max(0, books.Count - Volatile.Read(ref _next));

    public string? Take()
    {
        var index = Interlocked.Increment(ref _next) - 1;
        return index < books.Count ? books[index] : null;
    }

    public string? Peek(int places)
    {
        var index = (long)Volatile.Read(ref _next) + places;
        return places >= 0 && index < books.Count ? books[(int)index] : null;
    }
}
