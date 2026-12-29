using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// What the user still wants to read and which series they set aside (docs/stripwolf-api.md, "Want to read and set aside"). Pages load
/// the marks with what they show; a mark can also end on the server, by reading.
/// </summary>
public sealed class MyMarks(ApiClient api)
{
    private IReadOnlyList<ReadingMarkDto> _marks = [];

    public async Task LoadAsync(CancellationToken cancellationToken = default) => _marks = await api.ReadingMarksAsync(cancellationToken);

    /// <summary>Takes the marks a page got with what it shows: only those on its book and series</summary>
    public void Show(IReadOnlyList<ReadingMarkDto> marks) => _marks = marks;

    public bool WantsBook(string bookId) => _marks.Any(mark => mark.BookId == bookId);

    public bool WantsSeries(string seriesId) => _marks.Any(mark => mark.SeriesId == seriesId && mark.Mark == ReadingMarks.WantToRead);

    public bool IsSetAside(string seriesId) => _marks.Any(mark => mark.SeriesId == seriesId && mark.Mark == ReadingMarks.SetAside);

    /// <summary>Puts books or series on the "want to read" list, or takes them off it</summary>
    public Task WantAsync(IReadOnlyList<string> ids, bool books, bool want) =>
        ChangeAsync([.. ids.Select(id => new ReadingMarkBatchItemDto(ReadingMarks.WantToRead, want, books ? null : id, books ? id : null))]);

    /// <summary>Leaves a series out of "Keep reading" and "Up next", or takes it back</summary>
    public Task SetAsideAsync(string seriesId, bool aside) => ChangeAsync([new ReadingMarkBatchItemDto(ReadingMarks.SetAside, aside, seriesId)]);

    private async Task ChangeAsync(IReadOnlyList<ReadingMarkBatchItemDto> items)
    {
        foreach (var chunk in items.Chunk(ReadingMarks.BatchMaxItems))
        {
            await api.ChangeReadingMarksAsync(chunk);
        }
        await LoadAsync();
    }
}
