namespace StripWolf.Server.Domain;

/// <summary>
/// The publisher that applies to a book: its own, unless a person edited only the series' (an edit wins over what a file or a
/// catalogue said); without one of its own the series'. The search uses the same rule (<c>BookPublisherSql</c>).
/// </summary>
public static class BookPublisher
{
    /// <summary>The publisher ("" when neither has one) and whether it was edited</summary>
    public static (string Publisher, bool Locked) Of(BookMetadata book, SeriesMetadata? series)
    {
        var own = book.Publisher.Length > 0 && (book.PublisherLock || series is not { PublisherLock: true, Publisher.Length: > 0 });
        return own || series is null ? (book.Publisher, book.PublisherLock) : (series.Publisher, series.PublisherLock);
    }
}
