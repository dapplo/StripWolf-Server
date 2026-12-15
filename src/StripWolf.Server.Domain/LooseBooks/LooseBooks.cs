namespace StripWolf.Server.Domain;

/// <summary>
/// A loose book: a book file in a library's root or one-shots folder, which the scanner makes a one-shot (docs/loose-books.md), with
/// what the server knows about it to find the series it may belong to
/// </summary>
/// <param name="SeriesId">Its one-shot series</param>
/// <param name="ComicInfoSeries">The series its ComicInfo.xml names</param>
/// <param name="Number">Its number from ComicInfo or an edit, null when only the file name gives one</param>
/// <param name="Isbn">Its ISBN, empty when unknown</param>
public sealed record LooseBook(string BookId, string SeriesId, string LibraryId, string Url, string Name, string FileHash, string? ComicInfoSeries,
    string? Number, string? Title, string Isbn);

/// <summary>A book of a series (not a one-shot) that is the same book as a loose book: the same file (hash) or the same ISBN</summary>
/// <param name="Reason"><see cref="ImportReasons.SameFile"/> or <see cref="ImportReasons.SameIsbn"/></param>
public sealed record LooseBookTwin(string BookId, string Name, string SeriesId, string SeriesTitle, string Reason);

/// <summary>A loose book with the series it may join (<see cref="ImportPlanner"/>) and the book of a series that is the same book</summary>
public sealed record LooseBookSuggestion(LooseBook Book, ImportPlan Plan, IReadOnlyList<ImportClue> Clues, LooseBookTwin? Twin);

/// <summary>A loose book an admin joined to a series (<c>loose_book_join</c>)</summary>
/// <param name="BookId">Its book, null when the scanner has not seen its file since (or the file is gone)</param>
public sealed record LooseBookJoin(string LibraryId, string BookUrl, string SeriesUrl, string? BookId, string? BookName, string? SeriesId, string? SeriesTitle,
    DateTime JoinedDate);
