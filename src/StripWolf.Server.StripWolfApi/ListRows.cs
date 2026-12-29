using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// The compact form of the series and book lists: every list <c>x</c> has a <c>x/rows</c> beside it that finds the same items with the
/// same parameters, but answers with only what a card shows and counts the total only when the caller wants it (docs/stripwolf-api.md,
/// "List rows")
/// </summary>
public static class ListRows
{
    /// <summary>The paging parameters of a rows request: those of the full list, plus <c>total=false</c> to leave the counting out</summary>
    public static PageRequest Paging(HttpContext context, bool withSort = true) =>
        Http.Paging(context, withSort) with { WithTotal = Http.Flag(context, "total") != false };

    public static RowPageDto<BookRowDto> ToRows(this ResultPage<Book> page) => ToRows(page, ToRow);

    public static RowPageDto<LibrarySeriesRowDto> ToRows(this ResultPage<Series> page) => ToRows(page, ToRow);

    public static RowPageDto<WantToReadRowDto> ToRows(this ResultPage<WantToReadEntry> page) =>
        ToRows(page, entry => new WantToReadRowDto(entry.Book is { } book ? ToRow(book) : null, entry.Series is { } series ? ToRow(series) : null, entry.Added));

    private static RowPageDto<TRow> ToRows<T, TRow>(ResultPage<T> page, Func<T, TRow> map) => new([.. page.Content.Select(map)], page.HasMore, page.Total);

    private static BookRowDto ToRow(Book book) => new(book.Id, book.SeriesId, book.SeriesTitle, book.Metadata.Number, book.Metadata.Title,
        book.Media.PagesCount, book.ReadProgress?.Page, book.ReadProgress?.Completed == true, book.ThumbnailId);

    private static LibrarySeriesRowDto ToRow(Series series) => new(series.Id, series.Metadata.Title, series.Metadata.TitleSort,
        series.BooksCount, series.BooksReadCount, series.BooksInProgressCount, series.LastModified, series.ThumbnailId, series.Oneshot);
}
