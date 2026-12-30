namespace StripWolf.Server.Domain;

/// <summary>How an import folder places the books it can identify (<see cref="ImportFolder.Mode"/>, docs/imports.md)</summary>
public static class ImportModes
{
    /// <summary>A book the server is sure about is placed right away; the others wait for an admin (the default)</summary>
    public const string WhenSure = "WHEN_SURE";

    /// <summary>Every book waits for an admin; sure ones are offered with a ready plan (<see cref="ImportStates.Ready"/>)</summary>
    public const string Ask = "ASK";

    public static readonly IReadOnlyList<string> All = [WhenSure, Ask];
}

/// <summary>The import folder (inbox) of a library: new comics put there are identified and placed into the library's write folder</summary>
public sealed record ImportFolder
{
    public string LibraryId { get; init; } = "";

    /// <summary>The canonical folder</summary>
    public string Path { get; init; } = "";

    /// <summary>One of <see cref="ImportModes"/></summary>
    public string Mode { get; init; } = ImportModes.WhenSure;

    /// <summary>The endings of the files that are no comics and are cleaned up (<see cref="ImportCleanUp"/>); empty: none</summary>
    public IReadOnlyList<string> CleanUp { get; init; } = ImportCleanUp.Default;

    public DateTime CreatedDate { get; init; }

    public DateTime LastModifiedDate { get; init; }
}

/// <summary>Where a file of an import folder stands (<see cref="ImportItem.State"/>)</summary>
public static class ImportStates
{
    /// <summary>The states that wait for an admin: the Import page's "To decide" list</summary>
    public static readonly IReadOnlyList<string> ToDecide = [NeedsDecision, Ready, Duplicate, Failed];

    /// <summary>Found; waiting until it stops changing (a copy or download in progress), then it is checked and identified</summary>
    public const string Waiting = "WAITING";

    /// <summary>An admin has to decide where it goes (<see cref="ImportItem.Reason"/> says why)</summary>
    public const string NeedsDecision = "NEEDS_DECISION";

    /// <summary>Identified for sure, waiting for an admin's Accept (the folder's mode is <see cref="ImportModes.Ask"/>)</summary>
    public const string Ready = "READY";

    /// <summary>The library has it already (the same file, or the same ISBN); placed only when an admin says so</summary>
    public const string Duplicate = "DUPLICATE";

    /// <summary>Not a book the server can read (damaged, encrypted, not a comic format)</summary>
    public const string Failed = "FAILED";

    /// <summary>Placed into the library; the original waits in the import folder's <c>.imported</c> folder</summary>
    public const string Placed = "PLACED";

    /// <summary>Set aside by an admin: moved to the import folder's <c>.rejected</c> folder</summary>
    public const string Discarded = "DISCARDED";

    /// <summary>
    /// No comic, but a file of a type the folder cleans up (<see cref="ImportFolder.CleanUp"/>): moved to the import folder's
    /// <c>.imported</c> folder, where it is deleted after as many days as an original
    /// </summary>
    public const string Removed = "REMOVED";

    /// <summary>States whose file is still in the import folder itself</summary>
    public static readonly IReadOnlyList<string> Open = [Waiting, NeedsDecision, Ready, Duplicate, Failed];

    public static readonly IReadOnlyList<string> All = [Waiting, NeedsDecision, Ready, Duplicate, Failed, Placed, Discarded, Removed];
}

/// <summary>Why a file waits for an admin, or why it failed (<see cref="ImportItem.Reason"/>)</summary>
public static class ImportReasons
{
    /// <summary>No series name was found anywhere</summary>
    public const string NoSeries = "NO_SERIES";

    /// <summary>The names found match more than one series of the library, or disagree</summary>
    public const string SeveralSeries = "SEVERAL_SERIES";

    /// <summary>A new series, but only one source names it (a new series folder needs two that agree)</summary>
    public const string OneSource = "ONE_SOURCE";

    /// <summary>The book's number is unknown</summary>
    public const string NoNumber = "NO_NUMBER";

    /// <summary>The series has a book with this number already</summary>
    public const string NumberTaken = "NUMBER_TAKEN";

    /// <summary>The series folder has a file with the planned name</summary>
    public const string NameTaken = "NAME_TAKEN";

    /// <summary>A book of the library is the same file (same hash)</summary>
    public const string SameFile = "SAME_FILE";

    /// <summary>A book of the library has the same ISBN</summary>
    public const string SameIsbn = "SAME_ISBN";

    /// <summary>A series of the library a name found points at has a book with this number already</summary>
    public const string SameNumber = "SAME_NUMBER";

    /// <summary>The series lies in a folder the server cannot write a twin of (an unusual folder name)</summary>
    public const string NoFolder = "NO_FOLDER";

    /// <summary>The library has no write folder (and is not writable)</summary>
    public const string NoWriteFolder = "NO_WRITE_FOLDER";

    /// <summary>The folder's mode is <see cref="ImportModes.Ask"/></summary>
    public const string AskMode = "ASK_MODE";

    /// <summary>
    /// The library has this book already, but this file is clearly better (<see cref="ImportItem.Quality"/>): it replaces the library's
    /// copy (<see cref="ImportItem.ReplacesBookId"/>), which is hidden, never changed or deleted
    /// </summary>
    public const string BetterQuality = "BETTER_QUALITY";

    /// <summary>An admin undid its placement: it is never placed by itself again</summary>
    public const string Held = "HELD";

    /// <summary>Not a supported book format</summary>
    public const string NotABook = "NOT_A_BOOK";

    /// <summary>Damaged, empty, encrypted or a decompression bomb (<see cref="ImportItem.Detail"/> says which)</summary>
    public const string Unreadable = "UNREADABLE";

    /// <summary>Placing failed (disk full, the write folder unavailable); <see cref="ImportItem.Detail"/> says why</summary>
    public const string PlaceFailed = "PLACE_FAILED";
}

/// <summary>Where a clue about an imported file came from (<see cref="ImportClue.Source"/>)</summary>
public static class ImportSources
{
    public const string ComicInfo = "COMICINFO";
    public const string Epub = "EPUB";
    public const string FileName = "FILE_NAME";

    /// <summary>The folder the file lies in, inside the import folder (a series folder made for the import)</summary>
    public const string Folder = "FOLDER";

    /// <summary>The ISBN read from the barcode on the back cover</summary>
    public const string Barcode = "BARCODE";

    /// <summary>The ISBN read by OCR from an imprint page or the back cover (when the library searches with OCR)</summary>
    public const string Ocr = "OCR";

    /// <summary>An online catalogue, asked about the ISBN (<see cref="ImportClue.Detail"/> names it)</summary>
    public const string Catalogue = "CATALOGUE";

    /// <summary>An admin's decision</summary>
    public const string Admin = "ADMIN";
}

/// <summary>What one source says about an imported file; every value is optional</summary>
/// <param name="Detail">The catalogue's name for <see cref="ImportSources.Catalogue"/>, else null</param>
public sealed record ImportClue(string Source, string? Series = null, string? Number = null, string? Title = null, string? Isbn = null, string? Detail = null);

/// <summary>Where an imported file goes</summary>
/// <param name="SeriesId">The existing series, null for a new one</param>
/// <param name="Series">The series' title (a new series: its folder name)</param>
/// <param name="Folder">The folder relative to the library's write folder, '/' separated</param>
/// <param name="FileName">The new file name without extension</param>
public sealed record ImportTarget(string? SeriesId, string Series, string Folder, string FileName, string? Number, string? Title);

/// <summary>A file found in an import folder, and what became of it</summary>
public sealed record ImportItem
{
    public long Id { get; init; }

    public string LibraryId { get; init; } = "";

    /// <summary>The file's path relative to the import folder, '/' separated</summary>
    public string Path { get; init; } = "";

    public long FileSize { get; init; }

    public DateTime FileLastModified { get; init; }

    /// <summary>XXH3-128 of the file, lowercase hex; empty until it was checked</summary>
    public string FileHash { get; init; } = "";

    /// <summary>The detected format (<c>CBZ</c>, <c>PDF</c> ...), null until checked or when it is no book</summary>
    public string? Format { get; init; }

    public int Pages { get; init; }

    /// <summary>One of <see cref="ImportStates"/></summary>
    public string State { get; init; } = ImportStates.Waiting;

    /// <summary>One of <see cref="ImportReasons"/>, null when nothing is in the way</summary>
    public string? Reason { get; init; }

    /// <summary>More about a failure, in English (not shown for every reason)</summary>
    public string? Detail { get; init; }

    public IReadOnlyList<ImportClue> Clues { get; init; } = [];

    /// <summary>The plan: where it goes (also when it waits for an admin, as a proposal)</summary>
    public ImportTarget? Target { get; init; }

    /// <summary>The library's book that is the same file or has the same ISBN (<see cref="ImportStates.Duplicate"/>)</summary>
    public string? DuplicateBookId { get; init; }

    /// <summary>An admin undid its placement: it waits for a decision from then on</summary>
    public bool Held { get; init; }

    /// <summary>The book it became</summary>
    public string? BookId { get; init; }

    /// <summary>Where it was placed (the book file)</summary>
    public string? PlacedPath { get; init; }

    /// <summary>The original file in the import folder's <c>.imported</c> (or <c>.rejected</c>) folder, null once deleted</summary>
    public string? OriginalPath { get; init; }

    public DateTime? PlacedDate { get; init; }

    public DateTime CreatedDate { get; init; }

    public DateTime LastModifiedDate { get; init; }

    /// <summary>The file is converted to CBZ (a PDF, comic EPUB, solid archive or ACBF of a library that converts): the CBZ is placed</summary>
    public bool Converted { get; init; }

    /// <summary>XXH3 of the placed file (a CBZ with filled-in ComicInfo.xml differs from the original); null: the same as <see cref="FileHash"/></summary>
    public string? PlacedHash { get; init; }

    /// <summary>The file compared with the library's copy (<see cref="DuplicateBookId"/>) when that is not the same file; null otherwise</summary>
    public ImportQualityComparison? Quality { get; init; }

    /// <summary>
    /// The library's book this file replaces (planned, or done once <see cref="ImportStates.Placed"/>): the placed book supersedes it, so
    /// it is hidden while the new one lives, and comes back when the placement is undone
    /// </summary>
    public string? ReplacesBookId { get; init; }
}

/// <summary>Kinds of the file operations an import records (<see cref="ImportOperation.Kind"/>), so it can be undone</summary>
public static class ImportOperationKinds
{
    /// <summary>The file was copied into the library (Source: the original, Destination: the book file)</summary>
    public const string Copy = "COPY";

    /// <summary>The file was moved (the original into <c>.imported</c> or <c>.rejected</c>, or back)</summary>
    public const string Move = "MOVE";

    /// <summary>The file was deleted (Source: the deleted path)</summary>
    public const string Delete = "DELETE";

    /// <summary>
    /// A one-shot the admin picked as the file's series was joined to the series the file started (docs/loose-books.md; Source: the
    /// one-shot's book file, Destination: the series' folder)
    /// </summary>
    public const string Join = "JOIN";
}

/// <summary>One recorded file operation of an import item (the journal)</summary>
public sealed record ImportOperation(long Id, long ItemId, string Kind, string Source, string? Destination, string? Hash, DateTime Date, DateTime? UndoneDate);

/// <summary>Counts of an import folder's files by state, and the files kept in <c>.imported</c> (originals and cleaned-up files)</summary>
public sealed record ImportCounts(IReadOnlyDictionary<string, int> States, int Originals, long OriginalBytes);

/// <summary>An import folder with its library's name, its counts, and what is wrong with it (null when it works)</summary>
public sealed record ImportFolderOverview(ImportFolder Folder, string LibraryName, ImportCounts Counts, ImportFolderProblem? Problem);

/// <summary>Why an import folder cannot be used, or not fully</summary>
/// <param name="Code">One of <see cref="ImportFolderProblemCodes"/> (the browser shows it in its language)</param>
/// <param name="Reason">The same in words (English)</param>
/// <param name="Library">The other library's name (<see cref="ImportFolderProblemCodes.OverlapsLibrary"/>)</param>
public sealed record ImportFolderProblem(string Code, string Reason, string? Library = null)
{
    /// <summary>The files are not looked at; without a write folder they are identified, but not placed</summary>
    public bool StopsImport => Code != ImportFolderProblemCodes.NoWriteFolder;
}

/// <summary>What is wrong with an import folder (<see cref="ImportFolderProblem.Code"/>)</summary>
public static class ImportFolderProblemCodes
{
    /// <summary>The folder does not exist, or the server may not open it</summary>
    public const string Missing = "MISSING";

    /// <summary>The folder overlaps the root or the write folder of a library</summary>
    public const string OverlapsLibrary = "OVERLAPS_LIBRARY";

    /// <summary>The folder overlaps the import folder of another library</summary>
    public const string OverlapsImportFolder = "OVERLAPS_IMPORT_FOLDER";

    /// <summary>The library has no write folder (and is not writable): files are identified, but cannot be placed</summary>
    public const string NoWriteFolder = "NO_WRITE_FOLDER";

    /// <summary>The library is unavailable (its folder is gone)</summary>
    public const string LibraryUnavailable = "LIBRARY_UNAVAILABLE";
}
