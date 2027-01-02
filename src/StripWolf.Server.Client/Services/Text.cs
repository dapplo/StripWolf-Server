using System.Globalization;
using StripWolf.Server.Client.Logic;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;
using static StripWolf.Server.Client.Services.Localized;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Every text the UI shows, in one place. The texts themselves are in Resources/Strings.resx (English) and its
/// translations (Strings.de.resx, Strings.nl.resx); a property or method here picks the one for the UI language
/// (<see cref="Localized"/>). Server data is always rendered as text, never as markup.
/// </summary>
public static class Text
{
    public const string AppName = "StripWolf";

    // shell
    public static string Home => L("Home");
    public static string Libraries => L("Libraries");
    public static string AllLibraries => L("AllLibraries");
    public static string Collections => L("Collections");
    public static string ReadLists => L("ReadLists");
    public static string Account => L("Account");
    public static string Administration => L("Administration");
    public static string AdminLibraries => L("AdminLibraries");
    public static string ManageLibrary => L("ManageLibrary");
    public static string LibraryBrowse => L("LibraryBrowse");
    public static string LibraryAbout => L("LibraryAbout");
    public static string LibraryGone => L("LibraryGone");
    public static string LibraryChoose => L("LibraryChoose");
    public static string BackgroundWorkLibraryIntro => L("BackgroundWorkLibraryIntro");
    public static string AdminUsers => L("AdminUsers");
    public static string AdminServer => L("AdminServer");
    public static string AdminSettings => L("AdminSettings");
    public static string SignOut => L("SignOut");
    public static string Menu => L("Menu");
    public static string CloseMenu => L("CloseMenu");
    public static string SearchPlaceholder => L("SearchPlaceholder");
    public static string Search => L("Search");
    public static string ThemeToggle => L("ThemeToggle");
    public static string SkipToContent => L("SkipToContent");
    public static string Dismiss => L("Dismiss");
    public static string Loading => L("Loading");
    public static string ServerSectionLoading => L("ServerSectionLoading");
    public static string NotFoundTitle => L("NotFoundTitle");
    public static string NotFoundText => L("NotFoundText");
    public static string BackHome => L("BackHome");
    public static string SomethingWrong => L("SomethingWrong");
    public static string Retry => L("Retry");
    public static string NoLibraries => L("NoLibraries");
    public static string LibrariesLoadFailed => L("LibrariesLoadFailed");
    public static string NoLibrariesAdmin => L("NoLibrariesAdmin");

    // errors
    public static string ErrorForbidden => L("ErrorForbidden");
    public static string ErrorNetwork => L("ErrorNetwork");
    public static string ErrorUnexpected => L("ErrorUnexpected");
    public static string ErrorRequest(string message) => L("ErrorRequest_1") + message;

    // sign-in and setup
    public static string SignIn => L("SignIn");
    public static string Email => L("Email");
    public static string Password => L("Password");
    public static string PasswordRepeat => L("PasswordRepeat");
    public static string NewPassword => L("NewPassword");
    public static string WrongCredentials => L("WrongCredentials");
    public static string InsecureConnection => L("InsecureConnection");
    public static string Throttled(TimeSpan? retry) =>
        retry is { } r && r > TimeSpan.Zero
            ? F("Throttled_1", Math.Ceiling(r.TotalSeconds).ToString(CultureInfo.InvariantCulture))
            : L("Throttled_2");
    public static string SetupTitle => L("SetupTitle");
    public static string SetupIntro => L("SetupIntro");
    public static string CreateAdmin => L("CreateAdmin");
    public static string AlreadyClaimed => L("AlreadyClaimed");
    public static string PasswordTooShort => L("PasswordTooShort");
    public static string PasswordsDiffer => L("PasswordsDiffer");
    public static string EmailInvalid => L("EmailInvalid");
    public static string Strength(int score) => score switch
    {
        <= 1 => L("Strength_1"),
        2 => L("Strength_2"),
        3 => L("Strength_3"),
        _ => L("Strength_Other"),
    };

    // home
    public static string KeepReading => L("KeepReading");
    public static string OnDeck => L("OnDeck");
    public static string RecentlyAddedBooks => L("RecentlyAddedBooks");
    public static string Customize => L("Customize");
    public static string CustomizeHome => L("CustomizeHome");
    public static string CustomizeHomeHint => L("CustomizeHomeHint");
    public static string HomeEmpty => L("HomeEmpty");
    public static string HomeLibraries => L("HomeLibraries");
    public static string HomeLibrariesHint => L("HomeLibrariesHint");
    public static string HomeLibrariesAll => L("HomeLibrariesAll");
    public static string HomeLibrariesEmpty => L("HomeLibrariesEmpty");
    public static string Only => L("Only");
    public static string HomeLibraryOnly(string library) => F("HomeLibraryOnly_1", library);

    /// <summary>"2 of 5 libraries" on the home page's library button</summary>
    public static string HomeLibrariesSome(int shown, int all) => F("HomeLibrariesSome_2", shown, all);

    public static string HomeLayoutReset => L("HomeLayoutReset");
    public static string RecentLists => L("RecentLists");
    public static string RecentListsHint => L("RecentListsHint");
    public static string RecentListsClear => L("RecentListsClear");
    public static string RecentListsRestore => L("RecentListsRestore");
    public static string RecentListsCleared(DateTime cleared) => F("RecentListsCleared_1", DateAndTime(cleared));

    public static string MarkSeen => L("MarkSeen");
    public static string MarkSeenHint => L("MarkSeenHint");
    public static string MarkSeenAllHint => L("MarkSeenAllHint");
    public static string MarkedSeen => L("MarkedSeen");
    public static string Undo => L("Undo");

    /// <summary>"12 new" behind the heading of a recent row</summary>
    public static string CountNew(long count) => F("CountNew_1", count);

    /// <summary>The heading of a row of the home page</summary>
    public static string HomeRowTitle(HomeRow row) => row switch
    {
        HomeRow.KeepReading => KeepReading,
        HomeRow.OnDeck => OnDeck,
        HomeRow.WantToRead => WantToRead,
        HomeRow.RecentlyAddedBooks => RecentlyAddedBooks,
        HomeRow.RecentlyAddedSeries => RecentlyAddedSeries,
        _ => RecentlyUpdatedSeries,
    };

    /// <summary>What a row of the home page holds</summary>
    public static string HomeRowHint(HomeRow row) => row switch
    {
        HomeRow.KeepReading => L("KeepReadingHint"),
        HomeRow.OnDeck => L("OnDeckHint"),
        HomeRow.WantToRead => L("WantToReadHint"),
        HomeRow.RecentlyAddedBooks => L("RecentlyAddedBooksHint"),
        HomeRow.RecentlyAddedSeries => L("RecentlyAddedSeriesHint"),
        _ => L("RecentlyUpdatedSeriesHint"),
    };
    public static string RecentlyAddedSeries => L("RecentlyAddedSeries");

    // want to read, set aside and the reading history
    public static string WantToRead => L("WantToRead");
    public static string WantToReadAdd => L("WantToReadAdd");
    public static string WantToReadRemove => L("WantToReadRemove");
    public static string WantToReadAdded => L("WantToReadAdded");
    public static string WantToReadRemoved => L("WantToReadRemoved");
    public static string WantToReadEmpty => L("WantToReadEmpty");
    public static string SetAside => L("SetAside");
    public static string SetAsideHint => L("SetAsideHint");
    public static string SetAsideDone(string series) => F("SetAsideDone_1", series);
    public static string SetAsideUndo => L("SetAsideUndo");
    public static string SetAsideUndone => L("SetAsideUndone");
    public static string ReadingHistory => L("ReadingHistory");
    public static string HistoryEmpty => L("HistoryEmpty");
    public static string HistoryFinished => L("HistoryFinished");
    public static string HistoryRemove => L("HistoryRemove");
    public static string ClearHistory => L("ClearHistory");
    public static string ClearHistoryHint => L("ClearHistoryHint");
    public static string HistoryPages(int from, int to) => from == to ? PageAlt(to) : F("HistoryPages_2", from, to);

    /// <summary>When it was read: "20:15 – 21:02", or one time when it began and ended in the same minute</summary>
    public static string HistoryTimes(StripWolf.Server.Contracts.StripWolf.ReadingHistoryDto entry)
    {
        var (from, to) = (Time(entry.Started), Time(entry.Ended));
        return from == to ? to : $"{from} – {to}";

        static string Time(DateTimeOffset value) => LocalTime.ToLocal(value.UtcDateTime).ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>A day's heading: today, yesterday, or its date (both local)</summary>
    public static string Day(DateTime day, DateTime today) =>
        day == today ? L("Today") : day == today.AddDays(-1) ? L("Yesterday") : day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static string RecentlyUpdatedSeries => L("RecentlyUpdatedSeries");
    public static string ScrollLeft => L("ScrollLeft");
    public static string ScrollRight => L("ScrollRight");

    // browse
    public static string Series => L("Series");
    public static string Books => L("Books");
    public static string Sort => L("Sort");
    public static string Filter => L("Filter");
    public static string Filters => L("Filters");
    public static string ClearFilters => L("ClearFilters");
    public static string Ascending => L("Ascending");
    public static string Descending => L("Descending");
    public static string SortTitle => L("SortTitle");
    public static string SortDateAdded => L("SortDateAdded");
    public static string SortDateUpdated => L("SortDateUpdated");
    public static string SortReleaseDate => L("SortReleaseDate");
    public static string SortBooksCount => L("SortBooksCount");
    public static string ReadStatus => L("ReadStatus");
    public static string Unread => L("Unread");
    public static string InProgress => L("InProgress");
    public static string Read => L("Read");
    public static string Genre => L("Genre");
    public static string Genres => L("Genres");
    public static string Tag => L("Tag");
    public static string Tags => L("Tags");
    public static string Publisher => L("Publisher");
    public static string Language => L("Language");
    public static string AgeRating => L("AgeRating");
    public static string NoResults => L("NoResults");
    public static string LoadMore => L("LoadMore");
    public static string AllLetters => L("AllLetters");
    public static string FilterByLetter => L("FilterByLetter");
    public static string SeriesCount(long n) => n == 1 ? L("SeriesCount_1") : F("SeriesCount_2", N(n));
    public static string BooksCount(long n) => n == 1 ? L("BooksCount_1") : F("BooksCount_2", N(n));
    public static string UnreadBadge(int n) => F("UnreadBadge_1", n);
    public static string PagesCount(int n) => n == 1 ? L("PagesCount_1") : F("PagesCount_2", n);
    public static string CoverOf(string title) => L("CoverOf_1") + title;
    public static string SeriesOf(string title) => L("SeriesOf_1") + title;

    // series and book
    public static string Status => L("Status");
    public static string Summary => L("Summary");
    public static string Links => L("Links");
    public static string AlternateTitles => L("AlternateTitles");
    public static string Authors => L("Authors");
    public static string ReleaseDate => L("ReleaseDate");
    public static string ReadingDirection => L("ReadingDirection");
    public static string StartReading => L("StartReading");
    public static string Continue => L("Continue");
    public static string ReadAgain => L("ReadAgain");
    public static string ReadFromStart => L("ReadFromStart");
    public static string MarkRead => L("MarkRead");
    public static string MarkUnread => L("MarkUnread");
    public static string EditMetadata => L("EditMetadata");
    public static string EditDetails => L("EditDetails");
    public static string AddToCollection => L("AddToCollection");
    public static string AddToReadList => L("AddToReadList");
    public static string Download => L("Download");
    public static string PreviousBook => L("PreviousBook");
    public static string NextBook => L("NextBook");
    public static string InCollections => L("InCollections");
    public static string InReadLists => L("InReadLists");
    public static string Pages => L("Pages");
    public static string Size => L("Size");
    public static string Format => L("Format");
    public static string File => L("File");
    public static string Number => L("Number");
    public static string Progress => L("Progress");
    public static string Isbn => L("Isbn");
    public static string TotalBooks => L("TotalBooks");
    public static string Title => L("Title");
    public static string SortTitleField => L("SortTitleField");
    public static string GridView => L("GridView");
    public static string ListView => L("ListView");
    public static string ProgressText(int page, int pages) => F("ProgressText_1", page, pages);
    public static string ReadOf(int read, int total) => F("ReadOf_1", read, total);
    public static string MediaStatus(string status) => status switch
    {
        "READY" => L("MediaStatus_READY"),
        "ERROR" => L("MediaStatus_ERROR"),
        "UNSUPPORTED" => L("MediaStatus_UNSUPPORTED"),
        "OUTDATED" => L("MediaStatus_OUTDATED"),
        _ => L("MediaStatus_Other"),
    };
    public static string SeriesStatus(string status) => status switch
    {
        "ENDED" => L("SeriesStatus_ENDED"),
        "ABANDONED" => L("SeriesStatus_ABANDONED"),
        "HIATUS" => L("SeriesStatus_HIATUS"),
        _ => L("SeriesStatus_Other"),
    };
    public static string Direction(string komga) => komga switch
    {
        "LEFT_TO_RIGHT" => L("Direction_LEFT_TO_RIGHT"),
        "RIGHT_TO_LEFT" => L("Direction_RIGHT_TO_LEFT"),
        "VERTICAL" => L("Direction_VERTICAL"),
        "WEBTOON" => L("Direction_WEBTOON"),
        _ => L("Direction_Other"),
    };
    /// <summary>The display name of an author role; roles other than Komga's are shown as sent, capitalized</summary>
    public static string Role(string role) => role switch
    {
        "writer" => L("Role_writer"),
        "penciller" => L("Role_penciller"),
        "inker" => L("Role_inker"),
        "colorist" => L("Role_colorist"),
        "letterer" => L("Role_letterer"),
        "cover" => L("Role_cover"),
        "editor" => L("Role_editor"),
        "translator" => L("Role_translator"),
        "" => role,
        _ => char.ToUpperInvariant(role[0]) + role[1..],
    };
    public static string NotReadable => L("NotReadable");
    public static string NoPageStreaming => L("NoPageStreaming");
    public static string NotReadableReason(string status) =>
        status != "READY" ? F("NotReadableReason_1", MediaStatus(status)) : L("NotReadableReason_2");

    // PDF and EPUB
    public static string TextBookNote => L("TextBookNote");
    public static string TextPdfNote => L("TextPdfNote");
    public static string DownloadCbz => L("DownloadCbz");
    public static string PrepareCbz => L("PrepareCbz");
    /// <summary>"Download original (PDF)": the book's own file next to its CBZ</summary>
    public static string DownloadOriginal(string mediaType) => F("DownloadOriginal", FileFormat(mediaType));
    /// <summary>The format line of a book the server serves as the CBZ it made: "CBZ, converted from PDF"</summary>
    public static string ConvertedFrom(string mediaType) => F("ConvertedFrom", FileFormat(mediaType));

    /// <summary>The file format of a media type (CBZ, CBR, PDF, …; the media type itself when unknown)</summary>
    public static string FileFormat(string mediaType) =>
        BookSearchValues.FileFormats.FirstOrDefault(format => BookSearchValues.MediaTypesOf(format).Contains(mediaType)) ?? mediaType;
    public static string CbzFailed => L("CbzFailed");
    public static string ConvertedNote => L("ConvertedNote");
    public static string MakeSmaller => L("MakeSmaller");
    public static string MakeSmallerTry => L("MakeSmallerTry");
    public static string MakeSmallerOffer(long size, int pages) => F("MakeSmallerOffer_1", Bytes(size), PagesCount(pages));
    public static string MakeSmallerTrying => L("MakeSmallerTrying");
    public static string MakeSmallerTryingPages(int done, int total) => F("MakeSmallerTrying_1", done, total);
    public static string MakeSmallerChoose => L("MakeSmallerChoose");
    public static string MakeSmallerNothing => L("MakeSmallerNothing");
    public static string SmallerChoice(string resolution) => resolution == SmallerCopyResolutions.Reduced ? L("SmallerChoiceReduced")
        : resolution == SmallerCopyResolutions.Smallest ? L("SmallerChoiceSmallest") : L("SmallerChoiceSame");
    public static string SmallerChoiceNote(string resolution) => resolution == SmallerCopyResolutions.Reduced ? L("SmallerChoiceReducedNote")
        : resolution == SmallerCopyResolutions.Smallest ? L("SmallerChoiceSmallestNote") : L("SmallerChoiceSameNote");
    public static string SmallerChoiceBytes(long bytes) => F("SmallerChoiceBytes_1", Bytes(bytes));
    public static string SmallerChoiceRecommended => L("SmallerChoiceRecommended");
    public static string SmallerSampleOriginal(int page) => F("SmallerSampleOriginal_1", page);
    public static string SmallerScreenColours => L("SmallerScreenColours");
    public static string SmallerSampleCopy => L("SmallerSampleCopy");
    public static string MakeSmallerQueued => L("MakeSmallerQueued");
    public static string MakeSmallerRunning(int done, int total) => F("MakeSmallerRunning_1", done, total);
    public static string MakeSmallerFailed(string reason) => F("MakeSmallerFailed_1", reason);
    public static string SmallerCopyReady(long smaller, long size) => F("SmallerCopyReady_1", Bytes(smaller), Bytes(size));
    public static string SmallerCopyCheck => L("SmallerCopyCheck");
    public static string SmallerCopyReadOnly => L("SmallerCopyReadOnly");
    public static string BackToOriginal => L("BackToOriginal");
    public static string BackToOriginalDone => L("BackToOriginalDone");
    public static string DeleteOriginal => L("DeleteOriginal");
    public static string DeleteOriginalTitle => L("DeleteOriginalTitle");
    public static string DeleteOriginalMessage(string file) => F("DeleteOriginalMessage_1", file);
    public static string DeleteOriginalDone => L("DeleteOriginalDone");
    public static string OriginalsTitle => L("OriginalsTitle");
    public static string OriginalsIntro => L("OriginalsIntro");
    public static string OriginalsLine(int books, long size, long converted) =>
        books == 1 ? F("OriginalsLine_1", Bytes(size), Bytes(converted)) : F("OriginalsLine_2", N(books), Bytes(size), Bytes(converted));
    public static string OriginalsReadOnly(int books) => books == 1 ? L("OriginalsReadOnly_1") : F("OriginalsReadOnly_2", N(books));
    public static string OriginalsRunning => L("OriginalsRunning");
    public static string ReplaceOriginals => L("ReplaceOriginals");
    public static string ReplaceOriginalsTitle(string library) => F("ReplaceOriginalsTitle_1", library);
    public static string ReplaceOriginalsMessage(int books, long size, int smaller) =>
        (books == 1 ? F("ReplaceOriginalsMessage_1", Bytes(size)) : F("ReplaceOriginalsMessage_2", N(books), Bytes(size)))
        + (smaller == 0 ? "" : " " + (smaller == 1 ? L("ReplaceOriginalsSmaller_1") : F("ReplaceOriginalsSmaller_2", N(smaller))));
    public static string ReplaceOriginalsStarted => L("ReplaceOriginalsStarted");
    public static string WriteFolderBooksTitle => L("WriteFolderBooksTitle");
    public static string WriteFolderBooksIntro(string folder) => F("WriteFolderBooksIntro_1", folder);
    public static string WriteFolderBooksReadOnly(string folder) => F("WriteFolderBooksReadOnly_1", folder);
    public static string FilesOnDisk => L("FilesOnDisk");
    public static string FilesIntro => L("FilesIntro");
    public static string FilesInPlace => L("FilesInPlace");
    public static string FilesReadOnly => L("FilesReadOnly");
    public static string FilesOpenSettings => L("FilesOpenSettings");
    public static string BooksOutside(int books) => books == 1 ? L("BooksOutside_1") : F("BooksOutside_2", N(books));
    public static string OriginalsReady(int books) => books == 1 ? L("OriginalsReady_1") : F("OriginalsReady_2", N(books));
    public static string WriteFolderBooksLine(int books, long size) => books == 1 ? F("WriteFolderBooksLine_1", Bytes(size)) : F("WriteFolderBooksLine_2", N(books), Bytes(size));
    public static string WriteFolderBooksRunning => L("WriteFolderBooksRunning");
    public static string MoveIntoLibrary => L("MoveIntoLibrary");
    public static string MoveIntoLibraryTitle(string library) => F("MoveIntoLibraryTitle_1", library);
    public static string MoveIntoLibraryMessage(int books, long size) =>
        books == 1 ? F("MoveIntoLibraryMessage_1", Bytes(size)) : F("MoveIntoLibraryMessage_2", N(books), Bytes(size));
    public static string MoveIntoLibraryStarted => L("MoveIntoLibraryStarted");

    /// <summary>The conversion state of a solid archive, shown in its format line: "Solid archive (converted)"</summary>
    public static string SolidState(string? state) => state switch
    {
        "ready" => L("SolidState_ready"),
        "queued" => L("SolidState_queued"),
        "running" => L("SolidState_running"),
        "failed" => L("SolidState_failed"),
        _ => L("SolidState_Other"),
    };
    public static string Converting(int done, int total) => total > 0 ? F("Converting_1", done, total) : L("Converting_2");

    /// <summary>The format line of a book: "Comic archive", "PDF (comic)", "Book (text)" …</summary>
    public static string FormatName(MediaDto media) => (media.MediaProfile, media.ContentKind) switch
    {
        ("DIVINA", _) when media.MediaType == "application/x-acbf+xml" => L("FormatName_DIVINA"),
        ("DIVINA", _) when media.Solid => L("FormatName_DIVINA2"),
        ("DIVINA", _) => L("FormatName_DIVINA3"),
        ("PDF", "COMIC") => L("FormatName_PDF_COMIC"),
        ("PDF", "TEXT") => L("FormatName_PDF_TEXT"),
        ("PDF", _) => L("FormatName_PDF"),
        ("EPUB", "TEXT") => L("FormatName_EPUB_TEXT"),
        ("EPUB", "COMIC") => L("FormatName_EPUB_COMIC"),
        ("EPUB", _) => L("FormatName_EPUB"),
        _ => media.MediaType,
    };

    // editors
    public static string Save => L("Save");
    public static string Cancel => L("Cancel");
    public static string Close => L("Close");
    public static string ShowCoverFullSize => L("ShowCoverFullSize");

    // the cover dialog (docs/client.md, "Covers")
    public static string ChangeCover => L("ChangeCover");
    public static string CoverShown => L("CoverShown");
    public static string CoverByLibrary(string library) => F("CoverByLibrary_1", library);
    public static string CoverByLibraryLabel => L("CoverByLibraryLabel");
    public static string PosterType(string type) => type switch
    {
        "GENERATED" => L("PosterType_GENERATED"),
        "SIDECAR" => L("PosterType_SIDECAR"),
        _ => L("PosterType_USER_UPLOADED"),
    };
    public static string DeletePoster => L("DeletePoster");
    public static string PosterDeleted => L("PosterDeleted");
    public static string UploadCoverImage => L("UploadCoverImage");
    public static string UploadCoverImageHint => L("UploadCoverImageHint");
    public static string CoverUploaded => L("CoverUploaded");
    public static string CoverUploadFailed(string error) => F("CoverUploadFailed_1", error);
    public static string UseBookCover => L("UseBookCover");
    public static string CoverFromPage => L("CoverFromPage");
    public static string CoverPageLabel => L("CoverPageLabel");
    public static string CoverOfPages(int total) => F("CoverOfPages_1", total);
    public static string CurrentCoverPage => L("CurrentCoverPage");
    public static string CoverPageLoading => L("CoverPageLoading");
    public static string AutomaticCovers => L("AutomaticCovers");
    public static string ConfirmAutomaticCoversTitle => L("ConfirmAutomaticCoversTitle");
    public static string ConfirmAutomaticCoversSeries(int n) => F("ConfirmAutomaticCoversSeries_1", SeriesCount(n));
    public static string ConfirmAutomaticCoversBooks(int n) => F("ConfirmAutomaticCoversBooks_1", BooksCount(n));
    public static string AutomaticCoversQueued(int n) => F("AutomaticCoversQueued_1", BooksCount(n));
    public static string CoverPart => L("CoverPart");
    public static string CoverModeAutomatic => L("CoverModeAutomatic");
    public static string CoverModeWholePage => L("CoverModeWholePage");
    public static string CoverModeCrop => L("CoverModeCrop");
    public static string CoverAutomaticFront => L("CoverAutomaticFront");
    public static string CoverAutomaticWhole => L("CoverAutomaticWhole");
    public static string CoverWholePageHint => L("CoverWholePageHint");
    public static string CropHint => L("CropHint");
    public static string CropRightHalf => L("CropRightHalf");
    public static string CropLeftHalf => L("CropLeftHalf");
    public static string CropFrontCover => L("CropFrontCover");
    public static string SaveCover => L("SaveCover");
    public static string CoverSaved => L("CoverSaved");
    public static string Delete => L("Delete");
    public static string Create => L("Create");
    public static string Edit => L("Edit");
    public static string Rename => L("Rename");
    public static string Name => L("Name");
    public static string Locked => L("Locked");
    public static string LockField => L("LockField");
    public static string Saved => L("Saved");
    public static string PillPlaceholder => L("PillPlaceholder");
    public static string PillRemove(string value) => F("PillRemove_1", value);
    public static string PillCreate(string value) => F("PillCreate_1", value);
    /// <summary>The button that adds a row to the web links</summary>
    public static string AddLink => L("AddLink");
    public static string LinkService => L("LinkService");
    public static string LinkAddress => L("LinkAddress");
    public static string AlternateTitlesHint => L("AlternateTitlesHint");
    /// <summary>The button that adds a row to who made a book</summary>
    public static string AddPerson => L("AddPerson");
    /// <summary>The filter for one person, in any role</summary>
    public static string Person => L("Person");
    /// <summary>The link behind a person's or publisher's name</summary>
    public static string AllBooksOf(string name) => F("AllBooksOf", name);
    public static string ConfirmDelete => L("ConfirmDelete");
    public static string Ordered => L("Ordered");
    public static string MoveUp => L("MoveUp");
    public static string MoveDown => L("MoveDown");
    public static string Remove => L("Remove");
    public static string NewCollection => L("NewCollection");
    public static string NewReadList => L("NewReadList");
    // Shelves and labels
    public static string Shelves => L("Shelves");
    public static string ShelvesButton => L("ShelvesButton");
    public static string NewShelf => L("NewShelf");
    public static string NewShelfHint => L("NewShelfHint");
    public static string ShelfPickHint => L("ShelfPickHint");
    public static string ShelfLeftOut => L("ShelfLeftOut");
    public static string Removed => L("Removed");
    public static string Deleted => L("Deleted");
    public static string Labels => L("Labels");
    public static string LabelsHint => L("LabelsHint");
    public static string UserSees => L("UserSees");
    public static string SeesEverything => L("SeesEverything");
    public static string SeesOnlyShelves => L("SeesOnlyShelves");
    public static string SeesOnlyShelvesHint => L("SeesOnlyShelvesHint");
    public static string NoShelvesYetHint => L("NoShelvesYetHint");
    public static string PickAShelf => L("PickAShelf");
    public static string ShelfLabelsAnyHint => L("ShelfLabelsAnyHint");
    public static string ShelfLibrariesHint => L("ShelfLibrariesHint");
    public static string ShelfNeedsLabel => L("ShelfNeedsLabel");
    public static string ShelfLabelBoth => L("ShelfLabelBoth");
    public static string NoShelves => L("NoShelves");
    public static string NoShelvesAdmin => L("NoShelvesAdmin");
    public static string TakeOffShelf => L("TakeOffShelf");
    public static string EmptyShelfAdmin => L("EmptyShelfAdmin");
    public static string GoneFromDisk => L("GoneFromDisk");
    public static string GoneFromDiskHint => L("GoneFromDiskHint");
    public static string Forget => L("Forget");
    public static string GoneLine(string library, int books, DateTime gone) =>
        (library.Length > 0 ? library + " · " : "") + (books == 0 ? L("GoneLine_1") : books == 1 ? L("GoneLine_2") : F("GoneLine_3", books)) + L("GoneLine_4") + Date(gone);
    public static string ShowAllSeries(int count) => F("ShowAllSeries_1", count);
    public static string ShelfGivenTo(int users) => users switch
    {
        0 => L("ShelfGivenTo_0"),
        1 => L("ShelfGivenTo_1"),
        _ => F("ShelfGivenTo_Other", users),
    };
    /// <summary>A shelf's rule in a line: "Shows genres x or labels y, but never labels z."</summary>
    public static string ShelfRule(StripWolf.Server.Contracts.StripWolf.ShelfDto shelf)
    {
        static string Terms(IReadOnlyList<string> labels, IReadOnlyList<string> genres, IReadOnlyList<string> tags)
        {
            var parts = new List<string>();
            if (labels.Count > 0) { parts.Add(F("ShelfTermLabels", string.Join(", ", labels))); }
            if (genres.Count > 0) { parts.Add(F("ShelfTermGenres", string.Join(", ", genres))); }
            if (tags.Count > 0) { parts.Add(F("ShelfTermTags", string.Join(", ", tags))); }
            return string.Join(L("ShelfTermOr"), parts);
        }
        var show = Terms(shelf.LabelsAny, shelf.GenresAny, shelf.TagsAny);
        var hide = Terms(shelf.LabelsNone, shelf.GenresNone, shelf.TagsNone);
        return hide.Length == 0 ? F("ShelfRule_1", show) : F("ShelfRule_2", show, hide);
    }
    public static string ShelfShow => L("ShelfShow");
    public static string ShelfShowHint => L("ShelfShowHint");
    public static string ShelfHide => L("ShelfHide");
    public static string ShelfHideHint => L("ShelfHideHint");
    public static string ShelfByRuleOnly => L("ShelfByRuleOnly");
    public static string NoCollections => L("NoCollections");
    public static string NoReadLists => L("NoReadLists");
    public static string Added => L("Added");
    public static string CreateAndAdd => L("CreateAndAdd");
    public static string OrPickExisting => L("OrPickExisting");
    public static string AlreadyContains => L("AlreadyContains");

    // reader
    public static string Reader => L("Reader");
    public static string BackToSeries => L("BackToSeries");
    public static string Back => L("Back");
    public static string ScrollToTop => L("ScrollToTop");
    public static string ScrollToBottom => L("ScrollToBottom");
    public static string Settings => L("Settings");
    public static string ReadingMode => L("ReadingMode");
    public static string ModeSingle => L("ModeSingle");
    public static string ModeDouble => L("ModeDouble");
    public static string ModeContinuous => L("ModeContinuous");
    public static string Direction_ => L("Direction_");
    public static string DirLtr => L("DirLtr");
    public static string DirRtl => L("DirRtl");
    public static string DirVertical => L("DirVertical");
    public static string Fit => L("Fit");
    public static string FitScreen => L("FitScreen");
    public static string FitWidth => L("FitWidth");
    public static string FitHeight => L("FitHeight");
    public static string FitOriginal => L("FitOriginal");
    public static string Background => L("Background");
    public static string BgBlack => L("BgBlack");
    public static string BgGray => L("BgGray");
    public static string BgWhite => L("BgWhite");
    public static string CoverAlone => L("CoverAlone");
    public static string HideWhiteBorders => L("HideWhiteBorders");
    public static string HideWhiteBordersHint => L("HideWhiteBordersHint");
    public static string SkipAds => L("SkipAds");
    public static string SkipAdsHint => L("SkipAdsHint");
    public static string Bookmarks => L("Bookmarks");
    public static string MyBookmarks => L("MyBookmarks");
    public static string NoBookmarks => L("NoBookmarks");
    public static string BookmarksInFile => L("BookmarksInFile");
    public static string BookmarkPage(int page) => F("BookmarkPage_1", page);
    public static string RemoveBookmarkOf(int page) => F("RemoveBookmarkOf_1", page);
    public static string BookmarkSet(int page) => F("BookmarkSet_1", page);
    public static string BookmarkRemoved(int page) => F("BookmarkRemoved_1", page);
    public static string BookmarkNote => L("BookmarkNote");
    public static string BookmarkNoteOf(int page) => F("BookmarkNoteOf_1", page);
    public static string ShowThumbnails => L("ShowThumbnails");
    public static string Fullscreen => L("Fullscreen");
    public static string GoToPage => L("GoToPage");
    public static string Go => L("Go");
    public static string PageSlider => L("PageSlider");
    public static string Shortcuts => L("Shortcuts");
    public static string ResetZoom(int percent) => F("ResetZoom_1", percent);
    public static string EndOfBook => L("EndOfBook");
    public static string StartOfBook => L("StartOfBook");
    public static string NoNextBook => L("NoNextBook");
    public static string NoPreviousBook => L("NoPreviousBook");
    public static string ReadNext => L("ReadNext");
    public static string ReadPrevious => L("ReadPrevious");
    public static string ImageFailed => L("ImageFailed");
    public static string PageAlt(int page) => F("PageAlt_1", page);
    public static string PageThumb(int page) => F("PageThumb_1", page);
    public static (string Keys, string What)[] ShortcutList(bool canEditPages) =>
    [
        (L("Shortcut_1"), L("Shortcut_2")),
        (L("Shortcut_3"), L("Shortcut_4")),
        (L("Shortcut_5"), L("Shortcut_6")),
        (L("Shortcut_7"), L("Shortcut_8")),
        (L("Shortcut_9"), L("Shortcut_10")),
        (L("Shortcut_11"), L("Shortcut_12")),
        (L("Shortcut_13"), L("Shortcut_14")),
        ("0", L("Shortcut_15")),
        ("F", L("Shortcut_16")),
        ("D", L("Shortcut_17")),
        ("C", L("Shortcut_18")),
        ("R", L("Shortcut_19")),
        ("W", L("Shortcut_20")),
        ("T", L("Shortcut_29")),
        ("G", L("Shortcut_21")),
        ("B", L("Shortcut_22")),
        (L("Shortcut_27"), L("Shortcut_28")),
        ("P", L("Shortcut_25")),
        .. canEditPages ? [("E", L("Shortcut_26"))] : Array.Empty<(string, string)>(),
        (L("Shortcut_23"), L("Shortcut_24")),
    ];

    /// <summary>Short label of a ComicInfo page type (thumbnail strip, details)</summary>
    public static string PageType(string type) => type switch
    {
        "FrontCover" => L("PageType_FrontCover"),
        "InnerCover" => L("PageType_InnerCover"),
        "Roundup" => L("PageType_Roundup"),
        "Story" => L("PageType_Story"),
        "Advertisement" => L("PageType_Advertisement"),
        "Editorial" => L("PageType_Editorial"),
        "Letters" => L("PageType_Letters"),
        "Preview" => L("PageType_Preview"),
        "BackCover" => L("PageType_BackCover"),
        "Deleted" => L("PageType_Deleted"),
        _ => L("PageType_Other"),
    };

    // book details from ComicInfo
    public static string Details => L("Details");
    public static string Characters => L("Characters");
    public static string Teams => L("Teams");
    public static string Locations => L("Locations");
    public static string MainCharacterOrTeam => L("MainCharacterOrTeam");
    public static string Imprint => L("Imprint");
    public static string BookFormat => L("BookFormat");
    public static string StoryArc => L("StoryArc");
    public static string SeriesGroup => L("SeriesGroup");
    public static string AlternateSeries => L("AlternateSeries");
    public static string Volume => L("Volume");
    public static string IssueCount => L("IssueCount");
    public static string CommunityRating => L("CommunityRating");
    public static string Rating(decimal rating) => rating.ToString("0.##", CultureInfo.CurrentCulture) + " / 5";
    public static string BlackAndWhite => L("BlackAndWhite");
    public static string Manga => L("Manga");
    public static string YesNo(string value) => value switch
    {
        "Yes" => L("YesNo_Yes"),
        "No" => L("YesNo_No"),
        "YesAndRightToLeft" => L("YesNo_YesAndRightToLeft"),
        _ => L("YesNo_Other"),
    };
    public static string Notes => L("Notes");
    public static string Review => L("Review");
    public static string ScanInformation => L("ScanInformation");
    public static string DeclaredPages => L("DeclaredPages");
    public static string Gtin => L("Gtin");
    public static string BooksWith(string kind, string value) => kind switch
    {
        "character" => F("BooksWith_character", value),
        "team" => F("BooksWith_team", value),
        _ => F("BooksWith_Other", value),
    };

    // search
    public static string SearchResults(string q) => F("SearchResults_1", q);
    public static string SearchHint => L("SearchHint");
    public static string SeeAllResults => L("SeeAllResults");
    public static string SearchIn => L("SearchIn");
    public static string Everywhere => L("Everywhere");
    public static string SearchPlaceholderIn(string place) => F("SearchPlaceholderIn_1", place);
    public static string SearchResultsIn(string q, string place) => F("SearchResultsIn_2", q, place);

    // account and admin
    public static string UiLanguage => L("UiLanguage");
    public static string UiLanguageHint => L("UiLanguageHint");
    public static string FileLocations => L("FileLocations");
    public static string ShowFileLocations => L("ShowFileLocations");
    public static string ShowFileLocationsHint => L("ShowFileLocationsHint");
    public static string Covers => L("Covers");
    public static string ShowBookCover3D => L("ShowBookCover3D");
    public static string ShowBookCover3DHint => L("ShowBookCover3DHint");
    public static string Reading => L("Reading");
    public static string SameAsSeries => L("SameAsSeries");
    public static string FromTheSeries => L("FromTheSeries");
    public static string FollowRightToLeft => L("FollowRightToLeft");
    public static string FollowRightToLeftHint => L("FollowRightToLeftHint");
    public static string KeepScreenOn => L("KeepScreenOn");
    public static string KeepScreenOnHint => L("KeepScreenOnHint");
    public static string KeepScreenOnChoice(int minutes) => minutes switch
    {
        Logic.KeepScreenOn.Off => L("KeepScreenOnOff"),
        Logic.KeepScreenOn.Always => L("KeepScreenOnAlways"),
        _ => F("KeepScreenOnMinutes_1", minutes),
    };
    public static string OfflineReading => L("OfflineReading");
    public static string PageOnThisDevice => L("PageOnThisDevice");
    public static string OfflineReadingHint => L("OfflineReadingHint");
    public static string OfflineReadingChoice(int megabytes) => megabytes switch
    {
        Logic.OfflineReading.Off => L("OfflineReadingOff"),
        < 1024 => F("OfflineReadingMegabytes_1", megabytes),
        _ => F("OfflineReadingGigabytes_1", megabytes / 1024),
    };
    public static string Downloads => L("Downloads");
    public static string DownloadsHint => L("DownloadsHint");
    public static string HomeOffline => L("HomeOffline");
    public static string KeepOffline => L("KeepOffline");
    public static string KeepOfflineHint => L("KeepOfflineHint");
    public static string KeepOfflineBook(string title) => F("KeepOfflineBook_1", title);
    public static string KeepOfflineSeries(int books) => F("KeepOfflineSeries_1", books);
    public static string KeepOfflineAll(int books) => F("KeepOfflineAll_1", books);
    public static string KeepOfflineUnread(int books) => F("KeepOfflineUnread_1", books);
    public static string RemoveOffline => L("RemoveOffline");
    public static string RemoveOfflineBook(string title) => F("RemoveOfflineBook_1", title);
    public static string RemoveOfflineSeries(int books) => F("RemoveOfflineSeries_1", books);
    public static string RemoveOfflineAll => L("RemoveOfflineAll");
    public static string RemoveOfflineAllMessage => L("RemoveOfflineAllMessage");
    public static string OfflineKept => L("OfflineKept");
    public static string OfflineOpened => L("OfflineOpened");
    public static string OfflineOpenedHint => L("OfflineOpenedHint");
    public static string OfflineEmpty => L("OfflineEmpty");
    public static string OfflineUnsupported => L("OfflineUnsupported");
    public static string OfflineOf(int complete, int kept) => F("OfflineOf_2", complete, kept);
    public static string OfflineTotal(int books, long bytes) => F("OfflineTotal_2", books, Bytes(bytes));
    public static string OfflineFree(long bytes) => F("OfflineFree_1", Bytes(bytes));

    /// <summary>What there is of a book on this device (<paramref name="storing"/>: it is being stored now)</summary>
    public static string OfflineState(Logic.OfflineBook book, bool storing = false) => book switch
    {
        { Complete: true } => F("OfflineComplete_1", Bytes((long)book.Bytes)),
        { Full: true } => F("OfflineFull_2", book.Stored, book.Pages),
        { Stored: 0 } when storing => L("OfflineStarting"),
        _ when book.Stored > 0 => F("OfflinePart_2", book.Stored, book.Pages),
        _ => L("OfflineWaiting"),
    };
    public static string NotOnThisDevice => L("NotOnThisDevice");
    public static string ServerOutOfReach => L("ServerOutOfReach");
    public static string TurnOver => L("TurnOver");
    public static string ShowFront => L("ShowFront");
    public static string BackCoverOf(string title) => L("BackCoverOf_1") + title;
    public static string SpineOf(string title) => L("SpineOf_1") + title;
    public static string Folder => L("Folder");
    public static string UiLanguageBrowser => L("UiLanguageBrowser");
    public static string ChangePassword => L("ChangePassword");
    public static string PasswordChanged => L("PasswordChanged");
    // a lost admin password (/lost-password)
    public static string LostPasswordLink => L("LostPasswordLink");
    public static string LostPassword => L("LostPassword");
    public static string LostPasswordUser => L("LostPasswordUser");
    public static string LostPasswordAdmin => L("LostPasswordAdmin");
    public static string LostPasswordAdminThen => L("LostPasswordAdminThen");
    public static string ResetIntro => L("ResetIntro");
    public static string ResetCode => L("ResetCode");
    public static string ResetEmail => L("ResetEmail");
    public static string ResetEmailHint => L("ResetEmailHint");
    public static string ResetSetPassword => L("ResetSetPassword");
    public static string ResetCodeWrong => L("ResetCodeWrong");
    public static string ResetAccountUnclear => L("ResetAccountUnclear");
    public static string ResetDone(string email) => F("ResetDone", email);
    public static string WelcomeTitle => L("WelcomeTitle");
    public static string WelcomeIntro(string serverName) => F("WelcomeIntro", serverName);
    public static string ChooseYourPassword => L("ChooseYourPassword");
    public static string SetPasswordAndSignIn => L("SetPasswordAndSignIn");
    public static string SetupLinkValidUntil(string when) => F("SetupLinkValidUntil", when);
    public static string SetupLinkInvalid => L("SetupLinkInvalid");
    public static string SetupLinkInvalidHint => L("SetupLinkInvalidHint");
    public static string PasswordAtLeast(int length) => F("PasswordAtLeast", length);
    public static string SetupLinkFor(string email) => F("SetupLinkFor", email);
    public static string SetupLinkIntro(string email, string until) => F("SetupLinkIntro", email, until);
    public static string SendByEmail => L("SendByEmail");
    public static string SetupLinkQrLabel => L("SetupLinkQrLabel");
    public static string SetupLinkQrHint => L("SetupLinkQrHint");
    public static string SetupLinkPrivate => L("SetupLinkPrivate");
    public static string SetupMailSubject => L("SetupMailSubject");
    public static string SetupMailBody(string link, string until) => F("SetupMailBody", link, until);
    public static string PasswordOptional => L("PasswordOptional");
    public static string PasswordOptionalHint => L("PasswordOptionalHint");
    public static string SetupLinkActive(string until) => F("SetupLinkActive", until);
    public static string NoPasswordLinkExpired => L("NoPasswordLinkExpired");
    public static string NoPasswordYet => L("NoPasswordYet");
    public static string ResetByLink => L("ResetByLink");
    public static string ResetByLinkHint => L("ResetByLinkHint");
    public static string ResetBySetting => L("ResetBySetting");
    public static string CancelSetupLink => L("CancelSetupLink");
    public static string MakeSetupLink => L("MakeSetupLink");
    public static string ResetRemoveSetting => L("ResetRemoveSetting");
    public static string CurrentPassword => L("CurrentPassword");
    public static string CurrentPasswordWrong => L("CurrentPasswordWrong");
    public static string YourPassword => L("YourPassword");
    public static string YourPasswordHint => L("YourPasswordHint");
    public static string SyncUrlInsecure => L("SyncUrlInsecure");
    public static string SyncUnencrypted => L("SyncUnencrypted");
    public static string ApiKeys => L("ApiKeys");
    public static string ApiKeysIntro => L("ApiKeysIntro");
    public static string ApiKeyComment => L("ApiKeyComment");
    public static string CreateApiKey => L("CreateApiKey");
    public static string NewApiKey => L("NewApiKey");
    public static string NewApiKeyHint => L("NewApiKeyHint");
    public static string Copy => L("Copy");
    public static string Copied => L("Copied");
    public static string CopyFailed => L("CopyFailed");
    public static string NoApiKeys => L("NoApiKeys");
    public static string Created => L("Created");
    public static string Roles => L("Roles");
    public static string RoleAdmin => L("RoleAdmin");
    public static string RoleDownload => L("RoleDownload");
    public static string RoleStreaming => L("RoleStreaming");
    public static string RoleKoboSync => L("RoleKoboSync");
    public static string RoleKoreaderSync => L("RoleKoreaderSync");
    public static string RoleUpload => L("RoleUpload");
    public static string RoleBookReplace => L("RoleBookReplace");
    public static string RoleBookReplaceHint => L("RoleBookReplaceHint");
    public static string RoleServerSync => L("RoleServerSync");
    public static string RoleServerSyncHint => L("RoleServerSyncHint");
    public static string RolePanelEdit => L("RolePanelEdit");
    public static string RolePanelEditHint => L("RolePanelEditHint");
    public static string PanelFileSave => L("PanelFileSave");
    public static string PanelFileHint => L("PanelFileHint");
    public static string PanelFileConfirmTitle => L("PanelFileConfirmTitle");
    public static string PanelFileConfirm(int pages) => F("PanelFileConfirm_1", pages);
    public static string PanelFileSaved(int pages, string document) => F("PanelFileSaved_2", pages, document);
    public static string PanelFileReadOnly => L("PanelFileReadOnly");
    public static string PanelFileFormat => L("PanelFileFormat");
    public static string PanelFileMissing => L("PanelFileMissing");
    public static string PanelFileNothing => L("PanelFileNothing");
    public static string PanelFileConfirmConverted(int pages) => F("PanelFileConfirmConverted_1", pages);
    public static string PanelFileConfirmConvert(int pages) => F("PanelFileConfirmConvert_1", pages);
    public static string PanelFileConverting => L("PanelFileConverting");
    public static string PanelFileCopyNote => L("PanelFileCopyNote");
    public static string PanelPageType => L("PanelPageType");
    public static string PanelPageTypeNone => L("PanelPageTypeNone");
    public static string PanelDoublePage => L("PanelDoublePage");
    public static string PanelPageTypeHint => L("PanelPageTypeHint");
    public static string PanelFileSavedTypes(int pages) => F("PanelFileSavedTypes_1", pages);

    /// <summary>The display name of a Komga role; unknown roles are shown as sent.</summary>
    public static string RoleName(string role) => role switch
    {
        UserRoles.Admin => RoleAdmin,
        UserRoles.FileDownload => RoleDownload,
        UserRoles.PageStreaming => RoleStreaming,
        UserRoles.KoboSync => RoleKoboSync,
        UserRoles.KoreaderSync => RoleKoreaderSync,
        UserRoles.Upload => RoleUpload,
        UserRoles.BookReplace => RoleBookReplace,
        UserRoles.ServerSync => RoleServerSync,
        UserRoles.PanelEdit => RolePanelEdit,
        _ => role,
    };
    public static string LibraryAccess => L("LibraryAccess");
    public static string AllLibrariesAccess => L("AllLibrariesAccess");
    public static string NewUser => L("NewUser");
    public static string ResetPassword => L("ResetPassword");
    public static string You => L("You");
    public static string NewLibrary => L("NewLibrary");
    public static string Root => L("Root");
    public static string RootHint => L("RootHint");
    public static string BrowseFolders => L("BrowseFolders");
    public static string BrowseFoldersLabel => L("BrowseFoldersLabel");
    public static string FolderPickerTop => L("FolderPickerTop");
    public static string FolderPickerUp => L("FolderPickerUp");
    public static string FolderPickerUse => L("FolderPickerUse");
    public static string FolderPickerEmpty => L("FolderPickerEmpty");
    public static string FolderPickerLoading => L("FolderPickerLoading");
    public static string FolderPickerNoPermission => L("FolderPickerNoPermission");
    public static string FolderPickerNoPermissionHint => L("FolderPickerNoPermissionHint");
    public static string FolderPickerTruncated => L("FolderPickerTruncated");
    public static string FolderPickerTitle(string what) => L("FolderPickerTitle_1") + what;
    public static string Scan => L("Scan");
    public static string ScanDeep => L("ScanDeep");
    public static string Analyze => L("Analyze");
    public static string RefreshMetadata => L("RefreshMetadata");
    public static string EmptyTrashCount(int books) => F("EmptyTrash_1", N(books));
    public static string EmptyTrashHint(int books) => F("EmptyTrashHint_1", N(books));
    public static string ScanForChanges => L("ScanForChanges");
    public static string ScanHint => L("ScanHint");
    public static string LibraryMoreActions => L("LibraryMoreActions");
    public static string ScanDeepHint => L("ScanDeepHint");
    public static string AnalyzeHint => L("AnalyzeHint");
    public static string RefreshMetadataHint => L("RefreshMetadataHint");
    public static string ScanSpeedHint => L("ScanSpeedHint");
    public static string TaskQueued => L("TaskQueued");
    public static string ScanInterval => L("ScanInterval");
    public static string ScanOnStartup => L("ScanOnStartup");
    public static string ScanFormats => L("ScanFormats");
    public static string ImportComicInfoBook => L("ImportComicInfoBook");
    public static string ImportComicInfoSeries => L("ImportComicInfoSeries");
    public static string ImportComicInfoCollection => L("ImportComicInfoCollection");
    public static string ImportComicInfoReadList => L("ImportComicInfoReadList");
    public static string ImportComicInfoSeriesAppendVolume => L("ImportComicInfoSeriesAppendVolume");
    public static string ImportLocalArtwork => L("ImportLocalArtwork");
    public static string ImportBarcodeIsbn => L("ImportBarcodeIsbn");
    public static string ImportBarcodeIsbnHint => L("ImportBarcodeIsbnHint");
    public static string ImportOcrIsbn => L("ImportOcrIsbn");
    public static string ImportOcrIsbnHint => L("ImportOcrIsbnHint");
    public static string LookupIsbnMetadata => L("LookupIsbnMetadata");
    public static string LookupIsbnMetadataHint => L("LookupIsbnMetadataHint");
    public static string MatchIsbnByTitle => L("MatchIsbnByTitle");
    public static string MatchIsbnByTitleHint => L("MatchIsbnByTitleHint");
    public static string LookupIsbn => L("LookupIsbn");
    public static string LookupIsbnHint => L("LookupIsbnHint");
    public static string LookupUpc => L("LookupUpc");
    public static string LookupUpcHint => L("LookupUpcHint");

    /// <summary>The toast after looking up one book by its ISBN; <paramref name="unavailable"/> replaces "a catalogue could not be reached" by which one and why</summary>
    public static string IsbnLookupResult(string? result, IReadOnlyList<string> fields,
        IReadOnlyList<StripWolf.Server.Contracts.StripWolf.IsbnUnavailableCatalogueDto>? unavailable = null)
    {
        var found = result switch
        {
            "APPLIED" or "PARTIAL" when fields.Count > 0 => F("IsbnLookupResult_Filled", string.Join(", ", fields.Select(IsbnLookupField))),
            "APPLIED" or "PARTIAL" => L("IsbnLookupResult_AlreadyFilled"),
            "NONE" => L("IsbnLookupResult_Unknown"),
            "FAILED" => null,
            _ => L("IsbnLookupResult_NoIsbn"),
        };
        var failed = result is not ("PARTIAL" or "FAILED") ? null
            : unavailable is { Count: > 0 } ? IsbnUnavailable(unavailable)
            : L("IsbnLookupResult_Unreachable");
        return found is null ? failed! : failed is null ? found : found + ". " + failed;
    }

    public static string FromCatalogues => L("FromCatalogues");
    public static string FromCataloguesHint => L("FromCataloguesHint");

    /// <summary>"Title, summary: Google Books · Authors: Deutsche Nationalbibliothek (2026-12-12)"</summary>
    public static string IsbnLookupOrigin(StripWolf.Server.Contracts.StripWolf.BookIsbnLookupDto lookup)
    {
        var groups = lookup.Fields.Where(f => f.Field != "links")
            .GroupBy(f => f.Sources.Count == 0 ? "" : string.Join(" + ", f.Sources.Select(CatalogueName)))
            .Select(g => (g.Key.Length == 0 ? "" : g.Key + ": ") + Capitalized(string.Join(", ", g.Select(f => IsbnLookupField(f.Field)))))
            .ToList();
        var text = lookup.Result switch
        {
            "NONE" => L("IsbnLookupOrigin_NONE"),
            "FAILED" => L("IsbnLookupOrigin_FAILED"),
            _ when groups.Count == 0 => L("IsbnLookupOrigin_Other"),
            _ => string.Join(" · ", groups),
        };
        if (lookup.Result is "PARTIAL" or "FAILED" && lookup.Unavailable.Count > 0)
        {
            text = (lookup.Result == "FAILED" ? "" : text + " (" + Date(lookup.LookedUpDate) + ") · ") + IsbnUnavailable(lookup.Unavailable);
            return text;
        }
        if (lookup.Result == "PARTIAL")
        {
            text += L("IsbnLookupOrigin_1");
        }
        return text + " (" + Date(lookup.LookedUpDate) + ")";
    }

    /// <summary>
    /// "Google Books used up its daily quota (an API key raises it, see docs/isbn-lookup.md); asked again after 2026-12-15 02:10 ·
    /// Open Library could not be reached (no answer in time); tried again later"
    /// </summary>
    public static string IsbnUnavailable(IReadOnlyList<StripWolf.Server.Contracts.StripWolf.IsbnUnavailableCatalogueDto> unavailable) =>
        string.Join(" · ", unavailable.Select(u => u.Reason switch
        {
            "RATE_LIMITED" when u.Problem == "daily quota used up" =>
                CatalogueName(u.Source) + L("IsbnUnavailable_1") + After(u.Until),
            "RATE_LIMITED" when u.Problem == "API key refused: check the Google Books API key" =>
                CatalogueName(u.Source) + L("IsbnUnavailable_5") + After(u.Until),
            "RATE_LIMITED" when u.Problem == "sign-in refused: check the Metron API token" =>
                CatalogueName(u.Source) + L("IsbnUnavailable_6") + After(u.Until),
            "RATE_LIMITED" when u.Problem == "sign-in refused: check the comics.org account" =>
                CatalogueName(u.Source) + L("IsbnUnavailable_7") + After(u.Until),
            "RATE_LIMITED" when u.Problem == "hourly limit without an account used up" =>
                CatalogueName(u.Source) + L("IsbnUnavailable_8") + After(u.Until),
            "RATE_LIMITED" => CatalogueName(u.Source) + L("IsbnUnavailable_2") + After(u.Until),
            _ => CatalogueName(u.Source) + L("IsbnUnavailable_3") + (string.IsNullOrWhiteSpace(u.Problem) ? "" : " (" + u.Problem + ")") + L("IsbnUnavailable_4"),
        }));

    private static string After(DateTimeOffset? until) =>
        until is { } at ? L("After_1") + DateAndTime(at.UtcDateTime) : L("After_2");

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The name of an online catalogue of the ISBN lookup</summary>
    public static string CatalogueName(string source) => source switch
    {
        "DNB" => L("CatalogueName_DNB"),
        "BNF" => L("CatalogueName_BNF"),
        "KB" => L("CatalogueName_KB"),
        "LOC" => L("CatalogueName_LOC"),
        "OPENLIBRARY" => L("CatalogueName_OPENLIBRARY"),
        "GOOGLEBOOKS" => L("CatalogueName_GOOGLEBOOKS"),
        "METRON" => L("CatalogueName_METRON"),
        "GCD" => L("CatalogueName_GCD"),
        _ => source,
    };

    // "Fetch details" in the book editor (docs/isbn-lookup.md)
    public static string FetchDetails => L("FetchDetails");
    public static string FetchDetailsHint => L("FetchDetailsHint");
    public static string FetchDetailsClose => L("FetchDetailsClose");
    public static string FetchedNote(string fields) => F("FetchedNote_1", fields);
    public static string CatalogueSearchHint(IReadOnlyList<string> catalogues) => F("CatalogueSearchHint_1", string.Join(", ", catalogues));
    public static string CatalogueSearchNoCatalogue => L("CatalogueSearchNoCatalogue");
    public static string CatalogueSearchMetronHint => L("CatalogueSearchMetronHint");
    public static string CatalogueSearchMetronMissing => L("CatalogueSearchMetronMissing");
    public static string CatalogueSearchNothing => L("CatalogueSearchNothing");
    public static string CatalogueFillTake => L("CatalogueFillTake");
    public static string CatalogueFillField => L("CatalogueFillField");
    public static string CatalogueFillNow => L("CatalogueFillNow");
    public static string CatalogueFillFound => L("CatalogueFillFound");
    public static string CatalogueFillNothing => L("CatalogueFillNothing");
    public static string CatalogueFillEditionHint => L("CatalogueFillEditionHint");
    public static string CatalogueFillSeriesHint => L("CatalogueFillSeriesHint");
    public static string BookSeriesTitleHint(int books) => F("BookSeriesTitleHint_1", books);
    public static string CatalogueFillBack => L("CatalogueFillBack");
    public static string CatalogueFillApply => L("CatalogueFillApply");

    /// <summary>The label of a field "Fetch details" can fill (<see cref="Logic.CatalogueFill.Fields"/>)</summary>
    public static string CatalogueFillFieldName(string field) => field switch
    {
        Logic.CatalogueFill.Isbn => Isbn,
        Logic.CatalogueFill.Series => Series,
        Logic.CatalogueFill.Title => Title,
        Logic.CatalogueFill.Number => Number,
        Logic.CatalogueFill.ReleaseDate => ReleaseDate,
        Logic.CatalogueFill.Publisher => Publisher,
        Logic.CatalogueFill.Summary => Summary,
        Logic.CatalogueFill.Authors => Authors,
        _ => Links,
    };

    public static string OnlineCatalogues => L("OnlineCatalogues");
    public static string OnlineCataloguesHint => L("OnlineCataloguesHint");
    public static string OcrPageOrder => L("OcrPageOrder");
    public static string OcrPageOrderHint(int minFinds) => F("OcrPageOrderHint_1", minFinds);
    public static string OcrFinds => L("OcrFinds");
    public static string OcrOrder => L("OcrOrder");
    public static string OcrWhere => L("OcrWhere");
    public static string OcrTimes => L("OcrTimes");
    public static string OcrTimesHint => L("OcrTimesHint");
    public static string OcrUpcs => L("OcrUpcs");
    public static string BookBarcodeByOcr => L("BookBarcodeByOcr");
    public static string OcrResult => L("OcrResult");
    public static string OcrTextPages => L("OcrTextPages");
    public static string OcrTime => L("OcrTime");
    public static string OcrPerBook => L("OcrPerBook");
    public static string OcrResultName(string result) => result switch
    {
        "FOUND" => L("OcrResult_FOUND"),
        "NONE" => L("OcrResult_NONE"),
        "NO_TEXT_PAGE" => L("OcrResult_NO_TEXT_PAGE"),
        "FAILED" => L("OcrResult_FAILED"),
        _ => result,
    };
    /// <summary>A short time with its fraction: "0.85 s", "12.4 s", from a minute on like <see cref="Duration"/></summary>
    public static string ShortTime(double seconds) => seconds switch
    {
        < 10 => seconds.ToString("0.00", CultureInfo.CurrentCulture) + " s",
        < 60 => seconds.ToString("0.0", CultureInfo.CurrentCulture) + " s",
        _ => Duration(seconds),
    };
    public static string OcrOrderName(OcrPageOrderDto order) =>
        order.Learned ? L("OcrLearned") : F("OcrFixedOrder_1", Math.Max(0, order.MinFinds - order.Finds));
    public static string OcrSlot(OcrPageSlotDto slot) => slot switch
    {
        { Side: "BACK", Offset: 0 } => L("OcrSlotBackCover"),
        { Side: "BACK", Offset: 1 } => L("OcrSlotLastInner"),
        { Side: "BACK" } => F("OcrSlotBack_1", slot.Offset),
        _ => F("OcrSlotFront_1", slot.Offset),
    };
    public static string Catalogue => L("Catalogue");
    public static string IsbnPrefixes => L("IsbnPrefixes");
    public static string Answers => L("Answers");
    public static string LastFound => L("LastFound");
    public static string LastProblem => L("LastProblem");

    public static string CatalogueStatus(string status, DateTimeOffset? blockedUntil) => status switch
    {
        "OK" => L("CatalogueStatus_OK"),
        "NOT_ASKED" => L("CatalogueStatus_NOT_ASKED"),
        "RATE_LIMITED" => L("CatalogueStatus_RATE_LIMITED") + (blockedUntil is { } until ? L("CatalogueStatus_1") + DateAndTime(until.UtcDateTime) : ""),
        "FAILING" => L("CatalogueStatus_FAILING"),
        "UNREADABLE" => L("CatalogueStatus_UNREADABLE"),
        "NOTHING_FOUND" => L("CatalogueStatus_NOTHING_FOUND"),
        _ => status,
    };

    public static string CatalogueAnswers(IsbnCatalogueDto c) =>
        F("CatalogueAnswers_1", c.Asked, c.Found, c.NotFound, c.Failed, c.Unreadable > 0 ? F("CatalogueAnswers_2", c.Unreadable) : "", c.RateLimited);

    public static string IsbnPrefixList(IReadOnlyList<string> prefixes) => string.Join(", ", prefixes.Select(p => p switch { "*" => L("IsbnPrefixList_1"), "UPC" => L("IsbnPrefixList_Upc"), _ => p }));

    // "Find in catalogue" on a series page (docs/isbn-lookup.md)
    public static string FindInCatalogue => L("FindInCatalogue");
    public static string FindInCatalogueHint => L("FindInCatalogueHint");
    public static string FindInCatalogueName => L("FindInCatalogueName");
    public static string FindInCatalogueNameHint => L("FindInCatalogueNameHint");
    public static string FindInCatalogueNoMetron => L("FindInCatalogueNoMetron");
    public static string FindInCatalogueMatchedTo(string volume, bool automatic) => automatic
        ? F("FindInCatalogueMatchedAuto", volume) : F("FindInCatalogueMatchedTo", volume);
    public static string FindInCatalogueWhere => L("FindInCatalogueWhere");
    public static string FindInCatalogueByTitle(IReadOnlyList<string> catalogues) => F("FindInCatalogueByTitle", string.Join(", ", catalogues));
    public static string FindInCatalogueOpenPage(string catalogue) => F("FindInCatalogueOpenPage", CatalogueName(catalogue));
    public static string GcdCredit => L("GcdCredit");
    public static string FindInCatalogueNoVolumes(string catalogue) => F("FindInCatalogueNoVolumes", CatalogueName(catalogue));
    public static string FindInCataloguePickVolume => L("FindInCataloguePickVolume");
    public static string FindInCatalogueSuggested => L("FindInCatalogueSuggested");
    public static string FindInCatalogueCurrent => L("FindInCatalogueCurrent");
    public static string FindInCatalogueLoadingIssues => L("FindInCatalogueLoadingIssues");
    /// <summary>
    /// How many of the series' books the catalogue has (matched by number), and whether the series is complete. That second part is left
    /// out without the catalogue's whole list (<paramref name="complete"/> false), as nothing can be said about missing books then.
    /// </summary>
    public static string FindInCatalogueSummary(int found, int books, int inSeries, int missing, bool complete)
    {
        var summary = found == 0 ? L("FindInCatalogueSummary_FoundNone")
            : found < books ? F("FindInCatalogueSummary_FoundSome", N(found), N(books))
            : books == 1 ? L("FindInCatalogueSummary_FoundAll_1")
            : F("FindInCatalogueSummary_FoundAll_2", N(books));
        if (!complete || inSeries == 0)
        {
            return summary;
        }
        return summary + " " + (missing == 0 ? F("FindInCatalogueSummary_Complete", BooksCount(inSeries))
            : F("FindInCatalogueSummary_Incomplete", BooksCount(inSeries), N(missing)));
    }
    public static string FindInCatalogueTick(string name) => F("FindInCatalogueTick", name);
    public static string FindInCatalogueIssueCover(string number) => F("FindInCatalogueIssueCover", number);
    public static string FindInCatalogueIssue(string number, string? month) => month is null ? F("FindInCatalogueIssue_1", number) : F("FindInCatalogueIssue_2", number, month);
    public static string FindInCatalogueReason(string? reason) => reason switch
    {
        "NO_NUMBER" => L("FindInCatalogueReason_NO_NUMBER"),
        "NO_ISSUE" => L("FindInCatalogueReason_NO_ISSUE"),
        "SAME_NUMBER" => L("FindInCatalogueReason_SAME_NUMBER"),
        _ => reason ?? "",
    };
    public static string FindInCatalogueFills(IReadOnlyList<string> fields) =>
        fields.Count == 0 ? L("FindInCatalogueFillsNothing") : F("FindInCatalogueFills", string.Join(", ", fields.Select(IsbnLookupField)));
    public static string FindInCatalogueState(string state, IReadOnlyList<string> fields) => state switch
    {
        "PENDING" => L("FindInCatalogueState_PENDING"),
        "APPLIED" when fields.Count > 0 => F("FindInCatalogueState_APPLIED", string.Join(", ", fields.Select(IsbnLookupField))),
        "APPLIED" => L("FindInCatalogueState_APPLIED_NONE"),
        "FAILED" => L("FindInCatalogueState_FAILED"),
        "NONE" => L("FindInCatalogueState_NONE"),
        "SKIPPED" => L("FindInCatalogueState_SKIPPED"),
        _ => state,
    };
    public static string FindInCatalogueMissing(int n) => F("FindInCatalogueMissing", N(n));
    public static string FindInCatalogueApplyHint => L("FindInCatalogueApplyHint");
    public static string FindInCatalogueForget => L("FindInCatalogueForget");
    public static string FindInCatalogueForgetHint => L("FindInCatalogueForgetHint");
    public static string FindInCatalogueForgotten => L("FindInCatalogueForgotten");
    public static string FindInCatalogueApply(int n) => n == 1 ? L("FindInCatalogueApply_1") : F("FindInCatalogueApply_2", N(n));
    public static string FindInCatalogueApplied(int matched, int pending) => F("FindInCatalogueApplied", N(matched), N(pending));
    public static string FindInCatalogueIssueCount(int n) => n == 1 ? L("FindInCatalogueIssueCount_1") : F("FindInCatalogueIssueCount_2", N(n));

    public static string FindInCatalogueTitlesHint(IReadOnlyList<string> catalogues) => F("FindInCatalogueTitlesHint", string.Join(", ", catalogues));
    public static string FindInCatalogueTitlesOff => L("FindInCatalogueTitlesOff");
    public static string FindInCatalogueTitleState(string isbn, string? source, string? result, string? candidate, double? score) => (isbn, result) switch
    {
        ({ Length: > 0 }, _) => F("FindInCatalogueTitle_HAS", isbn, IsbnFromShort(source)),
        (_, _) when candidate is not null => F("FindInCatalogueTitle_CANDIDATE", candidate, (score ?? 0).ToString("0.#", CultureInfo.CurrentCulture)),
        (_, "SKIPPED") => L("FindInCatalogueTitle_SKIPPED"),
        (_, "FAILED") => L("FindInCatalogueTitle_FAILED"),
        (_, null) => L("FindInCatalogueTitle_WAITING"),
        _ => L("FindInCatalogueTitle_NONE"),
    };
    public static string FindInCatalogueShowAlbum => L("FindInCatalogueShowAlbum");
    public static string FindInCatalogueCandidate(CatalogueDetailsDto details) => !details.Found ? L("FindInCatalogueCandidateNotFound")
        : string.Join(" · ", new[] { details.Series is null ? null : details.Series + (details.Number is null ? "" : " " + details.Number), details.Title, details.Publisher,
            details.ReleaseDate?.Year.ToString(CultureInfo.InvariantCulture) }.Where(s => !string.IsNullOrEmpty(s)));
    public static string FindInCatalogueTitlesApplyHint => L("FindInCatalogueTitlesApplyHint");
    public static string FindInCatalogueTitlesApplyHintNoLookup => L("FindInCatalogueTitlesApplyHintNoLookup");
    public static string FindInCatalogueTitlesApplied(int n) => n == 1 ? L("FindInCatalogueTitlesApplied_1") : F("FindInCatalogueTitlesApplied_2", N(n));

    public static string IsbnLookupField(string field) => field switch
    {
        "title" => L("IsbnLookupField_title"),
        "summary" => L("IsbnLookupField_summary"),
        "number" => L("IsbnLookupField_number"),
        "releaseDate" => L("IsbnLookupField_releaseDate"),
        "authors" => L("IsbnLookupField_authors"),
        "links" => L("IsbnLookupField_links"),
        "publisher" => L("IsbnLookupField_publisher"),
        "seriesPublisher" => L("IsbnLookupField_seriesPublisher"),
        "seriesLanguage" => L("IsbnLookupField_seriesLanguage"),
        "isbn" => L("IsbnLookupField_isbn"),
        _ => field,
    };

    public static string ImportEpubBook => L("ImportEpubBook");
    public static string ImportEpubSeries => L("ImportEpubSeries");
    public static string EmptyTrashAfterScan => L("EmptyTrashAfterScan");
    public static string WatchForChanges => L("WatchForChanges");
    public static string WatchForChangesHint => L("WatchForChangesHint");
    public static string WatchSettleSeconds => L("WatchSettleSeconds");
    public static string WatchSettleSecondsHint => L("WatchSettleSecondsHint");
    public static string ScanDiskReads => L("ScanDiskReads");
    public static string ScanDiskReadsHint => L("ScanDiskReadsHint");
    public static string ScanForceModifiedTime => L("ScanForceModifiedTime");
    public static string SeriesCover => L("SeriesCover");
    public static string HashFiles => L("HashFiles");
    public static string HashPages => L("HashPages");
    public static string HashPagesHint => L("HashPagesHint");
    public static string AnalyzeDimensions => L("AnalyzeDimensions");
    public static string Exclusions => L("Exclusions");
    public static string OneshotsDirectory => L("OneshotsDirectory");
    public static string NamingLanguages => L("NamingLanguages");
    public static string NamingLanguagesFitsMost => L("NamingLanguagesFitsMost");
    public static string NamingLanguagesHint => L("NamingLanguagesHint");

    /// <summary>The language codes of <c>LibraryDto.NamingLanguages</c>, in display order (the server's NamingLanguages.All)</summary>
    public static readonly IReadOnlyList<string> NamingLanguageCodes = ["de", "en", "fr", "nl"];

    public static string NamingLanguage(string code) => code switch
    {
        "de" => L("NamingLanguage_de"),
        "en" => L("NamingLanguage_en"),
        "fr" => L("NamingLanguage_fr"),
        "nl" => L("NamingLanguage_nl"),
        _ => code,
    };
    public static string Unavailable => L("Unavailable");
    public static string Version => L("Version");
    public static string ServerFeatures => L("ServerFeatures");
    public static string KomgaApi => L("KomgaApi");
    public static string ServerProcess => L("ServerProcess");
    public static string ServerMemory => L("ServerMemory");
    public static string ServerStorage => L("ServerStorage");
    public static string ServerRefresh => L("ServerRefresh");
    public static string ServerTrim => L("ServerTrim");
    public static string ServerTrimmed => L("ServerTrimmed");
    public static string ServerIntro => L("ServerIntro");
    public static string Uptime => L("Uptime");
    public static string Runtime => L("Runtime");
    public static string Processor => L("Processor");
    public static string WorkingSet => L("WorkingSet");
    public static string WorkingSetHint => L("WorkingSetHint");
    public static string PeakWorkingSet => L("PeakWorkingSet");
    public static string ManagedHeap => L("ManagedHeap");
    public static string ManagedHeapHint => L("ManagedHeapHint");
    public static string SqliteMemory => L("SqliteMemory");
    public static string SqliteMemoryHint => L("SqliteMemoryHint");
    public static string MemoryAvailable => L("MemoryAvailable");
    public static string MemoryAvailableHint => L("MemoryAvailableHint");
    public static string ContainerMemory => L("ContainerMemory");
    public static string ContainerTotal => L("ContainerTotal");
    public static string ContainerShown => L("ContainerShown");
    public static string ContainerShownHint => L("ContainerShownHint");
    public static string ContainerDatabase => L("ContainerDatabase");
    public static string ContainerDatabaseHint => L("ContainerDatabaseHint");
    public static string ContainerDatabaseValue(long cached, long size) => F("ContainerDatabaseValue", Bytes(cached), Bytes(size));
    public static string ContainerProcess => L("ContainerProcess");
    public static string ContainerProcessHint => L("ContainerProcessHint");
    public static string ContainerFileCache => L("ContainerFileCache");
    public static string ContainerFileCacheValue(long total, long active, long inactive) => F("ContainerFileCacheValue", Bytes(total), Bytes(active), Bytes(inactive));
    public static string ContainerOther => L("ContainerOther");
    public static string ContainerLimit => L("ContainerLimit");
    public static string ContainerNoLimit => L("ContainerNoLimit");
    public static string ContainerHint => L("ContainerHint");
    public static string AfterTrim => L("AfterTrim");
    public static string AfterTrimHint => L("AfterTrimHint");
    public static string Threads => L("Threads");
    public static string DataFolder => L("DataFolder");
    public static string DatabaseFile => L("DatabaseFile");
    public static string DatabaseWalHint => L("DatabaseWalHint");
    public static string ThumbnailsFolder => L("ThumbnailsFolder");
    public static string PageCacheFolder => L("PageCacheFolder");
    public static string ConvertedCacheFolder => L("ConvertedCacheFolder");
    public static string UploadsFolder => L("UploadsFolder");
    public static string DiskFree => L("DiskFree");
    public static string WithWal(long db, long wal) => wal > 0 ? F("WithWal_1", Bytes(db), Bytes(wal)) : Bytes(db);
    public static string HeapAndCommitted(long heap, long committed) => committed > heap ? F("HeapAndCommitted_1", Bytes(heap), Bytes(committed)) : Bytes(heap);
    public static string CoversSize(long bytes, int files) => F("CoversSize_1", Bytes(bytes), N(files));
    public static string FreeOf(long free, long total) => total > 0 ? F("FreeOf_1", Bytes(free), Bytes(total)) : L("FreeOf_2");
    public static string Percent(double value) => value.ToString(value < 10 ? "0.#" : "0", CultureInfo.CurrentCulture) + " %";
    public static string CpuUse(int processors, double average, double? recent, double? recentSeconds) =>
        F("CpuUse_1", processors.ToString(CultureInfo.InvariantCulture), Percent(average))
        + (recent is { } r && recentSeconds is { } window ? F("CpuUse_2", Percent(r), Duration(window)) : "");
    public static string RunningSince(double seconds, DateTime startedAt) => F("RunningSince_1", UptimeText(seconds), DateAndTime(startedAt));
    public static string UptimeText(double seconds) => seconds >= 86400
        ? $"{Math.Floor(seconds / 86400).ToString(CultureInfo.InvariantCulture)} d {Math.Floor(seconds % 86400 / 3600).ToString(CultureInfo.InvariantCulture)} h"
        : Duration(seconds);
    public static string TrimmedAt(long bytes, DateTime at, int trims) => F("TrimmedAt_1", Bytes(bytes), DateAndTime(at), trims.ToString(CultureInfo.InvariantCulture));
    public static string NotTrimmedYet => L("NotTrimmedYet");
    public static string IdleTrimEvery(int seconds) => seconds > 0 ? F("IdleTrimEvery_1", Duration(seconds)) : L("IdleTrimEvery_2");
    public static string SizesMeasured(DateTime at) => F("SizesMeasured_1", DateAndTime(at));
    public static string Interval(string v) => v switch
    {
        "DISABLED" => L("Interval_DISABLED"),
        "HOURLY" => L("Interval_HOURLY"),
        "EVERY_12H" => L("Interval_EVERY_12H"),
        "DAILY" => L("Interval_DAILY"),
        "WEEKLY" => L("Interval_WEEKLY"),
        _ => L("Interval_Other"),
    };
    public static string Cover(string v) => v switch
    {
        "FIRST_UNREAD_OR_FIRST" => L("Cover_FIRST_UNREAD_OR_FIRST"),
        "FIRST_UNREAD_OR_LAST" => L("Cover_FIRST_UNREAD_OR_LAST"),
        "LAST" => L("Cover_LAST"),
        _ => L("Cover_Other"),
    };

    // writable libraries and uploads
    public static string Writable => L("Writable");
    public static string WritableHint => L("WritableHint");
    public static string WritePath => L("WritePath");
    public static string WritePathPlaceholder => L("WritePathPlaceholder");
    public static string WritePathHint => L("WritePathHint");

    // details written into the comic files (docs/comicinfo.md, "Writing details into the files")
    public static string WriteDetailsToFile => L("WriteDetailsToFile");
    public static string WriteDetailsToFileHint(string state, IReadOnlyList<string> changes) =>
        state == "CONVERT" ? L("WriteDetailsToFileConvertHint") : F("WriteDetailsToFileHint", string.Join(", ", changes));
    public static string WriteDetailsToFileConfirm(string state, IReadOnlyList<string> changes) =>
        state switch
        {
            "CONVERT" => L("WriteDetailsToFileConfirmConvert"),
            "CONVERTED" => F("WriteDetailsToFileConfirmConverted", string.Join(", ", changes)),
            _ => F("WriteDetailsToFileConfirm", string.Join(", ", changes)),
        };
    public static string FileDetailsWritten(string state, IReadOnlyList<string> changes) =>
        state == "CONVERTING" ? L("FileDetailsConverting") : changes.Count == 0 ? L("FileDetailsUpToDate") : F("FileDetailsWritten", string.Join(", ", changes));
    public static string WriteSeriesDetails => L("WriteSeriesDetails");
    public static string WriteSeriesDetailsHint => L("WriteSeriesDetailsHint");
    public static string WriteSeriesDetailsConfirm => L("WriteSeriesDetailsConfirm");
    public static string WriteSeriesDetailsQueued => L("WriteSeriesDetailsQueued");
    public static string WriteDetailsToFiles => L("WriteDetailsToFiles");
    public static string WriteDetailsToFilesHint => L("WriteDetailsToFilesHint");
    public static string WriteDetailsToFilesNeedsPlace => L("WriteDetailsToFilesNeedsPlace");
    public static string ReadOnly => L("ReadOnly");
    public static string ReadOnlyHint => L("ReadOnlyHint");
    public static string WritableBadge => L("WritableBadge");
    public static string ConvertLegend => L("ConvertLegend");
    public static string ConvertToCbz => L("ConvertToCbz");
    public static string ConvertToCbzHint => L("ConvertToCbzHint");
    /// <summary>Where the CBZs of the library being edited go (write folder as typed, writable root)</summary>
    public static string ConvertPlace(string writePath, bool writable) =>
        writePath.Length > 0 ? F("ConvertPlace_1", writePath)
        : writable ? L("ConvertPlace_2")
        : L("ConvertPlace_3");
    public static string ConvertTextBooks => L("ConvertTextBooks");
    public static string ConvertTextBooksHint => L("ConvertTextBooksHint");
    public static string ConvertSolidArchives => L("ConvertSolidArchives");
    public static string ConvertSolidArchivesHint => L("ConvertSolidArchivesHint");
    public static string ConvertArchives => L("ConvertArchives");
    public static string ConvertArchivesHint => L("ConvertArchivesHint");
    public static string ConvertNeedsTarget => L("ConvertNeedsTarget");
    public static string Upload => L("Upload");
    public static string UploadTitle => L("UploadTitle");
    public static string UploadIntro => L("UploadIntro");
    public static string UploadNoLibrary => L("UploadNoLibrary");
    public static string UploadNotAllowed => L("UploadNotAllowed");
    public static string UploadLibrary => L("UploadLibrary");
    public static string UploadSeries => L("UploadSeries");
    public static string UploadSeriesHint => L("UploadSeriesHint");
    public static string UploadSeriesKeep => L("UploadSeriesKeep");
    public static string UploadPlacement => L("UploadPlacement");
    public static string UploadSeriesMissing => L("UploadSeriesMissing");
    public static string UploadPlacementAuto => L("UploadPlacementAuto");
    public static string UploadPlacementAutoHint => L("UploadPlacementAutoHint");
    public static string UploadPlacementSeries => L("UploadPlacementSeries");
    public static string UploadPlacementOneshot => L("UploadPlacementOneshot");
    public static string UploadPlacementOneshotHint => L("UploadPlacementOneshotHint");
    public static string UploadDrop => L("UploadDrop");
    public static string UploadPick => L("UploadPick");
    public static string UploadPickOne => L("UploadPickOne");
    public static string QueueHeading => L("QueueHeading");
    public static string UploadQueueEmpty => L("UploadQueueEmpty");
    public static string ClearFinished => L("ClearFinished");
    public static string Pause => L("Pause");
    public static string Resume => L("Resume");
    public static string UploadStateName(UploadState state) => state switch
    {
        Services.UploadState.Queued => L("UploadStateName_Queued"),
        Services.UploadState.Uploading => L("UploadStateName_Uploading"),
        Services.UploadState.Paused => L("UploadStateName_Paused"),
        Services.UploadState.Verifying => L("UploadStateName_Verifying"),
        Services.UploadState.Checking => L("UploadStateName_Checking"),
        Services.UploadState.Done => L("UploadStateName_Done"),
        _ => L("UploadStateName_Other"),
    };
    public static string UploadProgress(long sent, long size) => F("UploadProgress_1", Bytes(sent), Bytes(size));
    public static string OpenBook => L("OpenBook");
    public static string UploadUnsupported => L("UploadUnsupported");
    public static string UploadEmpty => L("UploadEmpty");
    public static string UploadLimit(long max) => F("UploadLimit_1", Bytes(max));
    public static string UploadTooLarge(long max) => F("UploadTooLarge_1", Bytes(max));
    public static string UploadFileGone => L("UploadFileGone");
    public static string UploadExpired => L("UploadExpired");
    public static string UploadLeaving => L("UploadLeaving");

    /// <summary>A clear reason for a refused upload; the server's message adds the details</summary>
    public static string UploadError(System.Net.HttpStatusCode status, string message)
    {
        var reason = (int)status switch
        {
            0 => ErrorNetwork,
            400 => L("UploadError_400"),
            401 => L("UploadError_401"),
            403 => L("UploadError_403"),
            404 => L("UploadError_404"),
            409 => L("UploadError_409"),
            411 or 413 => L("UploadError_411_or_413"),
            415 => L("UploadError_415"),
            422 => L("UploadError_422"),
            429 => L("UploadError_429"),
            507 => L("UploadError_507"),
            >= 500 => L("UploadError_500"),
            _ => L("UploadError_Other"),
        };
        return string.IsNullOrWhiteSpace(message) || message.StartsWith(((int)status).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            ? reason.TrimEnd('.') + "."
            : reason.TrimEnd('.') + ": " + message.TrimEnd('.') + ".";
    }

    public static string Bytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024d).ToString("0.#", CultureInfo.CurrentCulture) + " KB",
        < 1024L * 1024 * 1024 => (bytes / 1024d / 1024).ToString("0.#", CultureInfo.CurrentCulture) + " MB",
        _ => (bytes / 1024d / 1024 / 1024).ToString("0.##", CultureInfo.CurrentCulture) + " GB",
    };

    // book files
    public static string ReplaceFile => L("ReplaceFile");
    public static string DeleteFile => L("DeleteFile");
    public static string DeleteFileTitle => L("DeleteFileTitle");
    public static string DeleteFileMessage(string file) => F("DeleteFileMessage_1", file);
    public static string FileDeleted => L("FileDeleted");
    public static string ReplaceTitle => L("ReplaceTitle");

    /// <summary>What replacing does, in one place for the confirm dialog and the upload page</summary>
    public static string ReplaceExplained => L("ReplaceExplained");
    public static string ReplaceMessage(string title, string file) => F("ReplaceMessage_1", file, title, ReplaceExplained);
    public static string ReplaceConfirm => L("ReplaceConfirm");
    public static string Replacing(string title) => F("Replacing_1", title);
    public static string SupersedesNote => L("SupersedesNote");
    public static string SupersedesHiddenNote => L("SupersedesHiddenNote");
    public static string ShowOriginal => L("ShowOriginal");
    public static string SupersededNote => L("SupersededNote");
    public static string SupersededFileNote => L("SupersededFileNote");
    public static string ShowReplacement => L("ShowReplacement");
    public static string UploadedOn => L("UploadedOn");

    public static string Date(DateTime value) => value == default ? "" : LocalTime.ToLocal(value).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    // connecting the StripWolf app (account)
    public static string ConnectApp => L("ConnectApp");
    public static string ConnectAppIntro => L("ConnectAppIntro");
    public static string ServerAddress => L("ServerAddress");
    public static string ServerAddressHint => L("ServerAddressHint");
    public static string DeviceNameOptional => L("DeviceNameOptional");
    public static string DeviceNamePlaceholder => L("DeviceNamePlaceholder");
    public static string ShowQrCode => L("ShowQrCode");
    public static string NewCode => L("NewCode");
    public static string QrCodeLabel => L("QrCodeLabel");
    public static string ScanWithApp => L("ScanWithApp");
    public static string OrTypeCode => L("OrTypeCode");
    public static string PairingFor(string url) => F("PairingFor_1", url);
    public static string ExpiresIn(TimeSpan left) => left <= TimeSpan.Zero
        ? L("ExpiresIn_1")
        : F("ExpiresIn_2", (int)left.TotalMinutes, left.Seconds.ToString("00", CultureInfo.InvariantCulture));
    public static string CodeExpired => L("CodeExpired");
    public static string Connected(string? device) => device is null ? L("Connected_1") : F("Connected_2", device);
    public static string PairingWarning(string code) => code switch
    {
        "LOCALHOST" => L("PairingWarning_LOCALHOST"),
        "PRIVATE_NETWORK" => L("PairingWarning_PRIVATE_NETWORK"),
        "PLAIN_HTTP" => L("PairingWarning_PLAIN_HTTP"),
        _ => code,
    };
    // signing in a browser on another device with a code (account, /code)
    public static string SignInOtherDevice => L("SignInOtherDevice");
    public static string SignInOtherDeviceIntro => L("SignInOtherDeviceIntro");
    public static string OtherDeviceAddress => L("OtherDeviceAddress");
    public static string OtherDeviceAddressHint => L("OtherDeviceAddressHint");
    public static string OtherDevicePlaceholder => L("OtherDevicePlaceholder");
    public static string SignInQrCodeLabel => L("SignInQrCodeLabel");
    public static string ScanWithCamera => L("ScanWithCamera");
    public static string OrOpenAndType(string url) => F("OrOpenAndType_1", url, StripWolf.Server.Contracts.StripWolf.PairingAddress.SignInPath);
    public static string SignedInOn(string? device) => device is null ? L("SignedInOn_1") : F("SignedInOn_2", device);
    public static string SignOutOtherDeviceHint => L("SignOutOtherDeviceHint");
    public static string BrowserPairingWarning(string code) => code switch
    {
        "LOCALHOST" => L("BrowserPairingWarning_LOCALHOST"),
        "PRIVATE_NETWORK" => L("BrowserPairingWarning_PRIVATE_NETWORK"),
        "PLAIN_HTTP" => L("BrowserPairingWarning_PLAIN_HTTP"),
        _ => code,
    };
    public static string SignOutEverywhere => L("SignOutEverywhere");
    public static string SignOutEverywhereIntro => L("SignOutEverywhereIntro");
    public static string SignOutEverywhereConfirm => L("SignOutEverywhereConfirm");
    public static string SignInWithCode => L("SignInWithCode");
    public static string SignInWithCodeIntro => L("SignInWithCodeIntro");
    public static string SignInWithCodeLink => L("SignInWithCodeLink");
    public static string CodeFromQr => L("CodeFromQr");
    public static string ShortCodeLabel => L("ShortCodeLabel");
    public static string ShortCodePlaceholder => L("ShortCodePlaceholder");
    public static string KeepSignedIn => L("KeepSignedIn");
    public static string InvalidSignInCode => L("InvalidSignInCode");
    public static string SignInWithPassword => L("SignInWithPassword");
    public static string LastUsed => L("LastUsed");
    public static string Never => L("Never");

    // conversions (administration)
    public static string Conversions => L("Conversions");
    public static string ConversionsIntro => L("ConversionsIntro");
    public static string ConvertOnScanOff => L("ConvertOnScanOff");
    /// <summary>Why a library that converts to CBZ stores none, and what happens instead (the code of a conversion target problem)</summary>
    public static string ConversionTargetProblem(string code, string? folder, string reason, bool convertOnScan)
    {
        var problem = code switch
        {
            "READ_ONLY" => L("ConversionTarget_READ_ONLY"),
            "UNAVAILABLE" => L("ConversionTarget_UNAVAILABLE"),
            "WRITE_FOLDER_MISSING" => F("ConversionTarget_WRITE_FOLDER_MISSING", folder ?? ""),
            _ => null,
        };
        if (problem is null)
        {
            // a server that does not send codes yet
            return reason;
        }
        return problem + " " + (convertOnScan ? L("ConversionTargetInsteadAfterScan") : L("ConversionTargetInsteadWhenRead"));
    }
    /// <summary>What is wrong with an import folder (its code; <paramref name="reason"/>: the server's words, for a code not known here)</summary>
    public static string ImportFolderProblem(string? code, string? library, string reason) => code switch
    {
        "MISSING" => L("ImportFolderProblem_MISSING"),
        "OVERLAPS_LIBRARY" => F("ImportFolderProblem_OVERLAPS_LIBRARY", library ?? ""),
        "OVERLAPS_IMPORT_FOLDER" => L("ImportFolderProblem_OVERLAPS_IMPORT_FOLDER"),
        "NO_WRITE_FOLDER" => L("ImportFolderProblem_NO_WRITE_FOLDER"),
        "LIBRARY_UNAVAILABLE" => L("ImportFolderProblem_LIBRARY_UNAVAILABLE"),
        _ => reason,
    };
    public static string NotPreConverted(int n) => (n == 1 ? L("NotPreConverted_1") : F("NotPreConverted_2", n)) + L("NotPreConverted_3");
    public static string ConversionsPaused(string folder, long free, long needed) =>
        F("ConversionsPaused_1", folder, Bytes(free), Bytes(needed));
    // pausing the background work (administration)
    public static string PauseBackground => L("PauseBackground");
    public static string PauseBackgroundHint => L("PauseBackgroundHint");
    public static string ResumeBackground => L("ResumeBackground");
    public static string BackgroundPausedToast => L("BackgroundPausedToast");
    public static string BackgroundResumedToast => L("BackgroundResumedToast");
    public static string BackgroundPaused(DateTime since) =>
        F("BackgroundPaused_1", DateAndTime(since));

    /// <summary>A temperature in degrees Celsius ("–" when unknown)</summary>
    public static string Celsius(double? celsius) => celsius is { } c ? c.ToString("0.#", CultureInfo.CurrentCulture) + " °C" : "–";

    /// <summary>The notice while the temperature guard pauses the background work: how long it must stay cool, or how much of that is left</summary>
    public static string HeatPaused(HeatStateDto heat) => heat.StepsBackInSeconds is { } left
        ? F("HeatPausedCooling", Celsius(heat.Celsius), Celsius(heat.PauseAt - heat.CoolDown), left)
        : F("HeatPaused_3", Celsius(heat.Celsius), Celsius(heat.PauseAt - heat.CoolDown), heat.StepBackSeconds);

    /// <summary>The notice while the temperature guard slows the background work down: how long it must stay cool, or how much of that is left</summary>
    public static string HeatSlow(HeatStateDto heat) => heat.StepsBackInSeconds is { } left
        ? F("HeatSlowCooling", Celsius(heat.Celsius), Celsius(heat.SlowAt - heat.CoolDown), left)
        : F("HeatSlow_3", Celsius(heat.Celsius), Celsius(heat.SlowAt - heat.CoolDown), heat.StepBackSeconds);

    public static string TemperatureTitle => L("TemperatureTitle");

    public static string TemperatureIntro => L("TemperatureIntro");

    /// <summary>What the guard does now: NORMAL, SLOW, PAUSED, OFF or NO_SENSOR</summary>
    public static string HeatLevel(string level) => level switch
    {
        "NORMAL" => L("HeatLevel_NORMAL"),
        "SLOW" => L("HeatLevel_SLOW"),
        "PAUSED" => L("HeatLevel_PAUSED"),
        "OFF" => L("HeatLevel_OFF"),
        "NO_SENSOR" => L("HeatLevel_NO_SENSOR"),
        _ => level,
    };

    public static string HeatThresholds(int slowAt, int pauseAt, int coolDown) => F("HeatThresholds_3", Celsius(slowAt), Celsius(pauseAt), Celsius(coolDown));

    /// <summary>Where the limit comes from: SYNOLOGY, SENSOR or DEFAULT</summary>
    public static string HeatLimit(string source, double limit) => source switch
    {
        "SYNOLOGY" => F("HeatLimit_SYNOLOGY_1", Celsius(limit)),
        "SENSOR" => F("HeatLimit_SENSOR_1", Celsius(limit)),
        _ => F("HeatLimit_DEFAULT_1", Celsius(limit)),
    };

    public static string HeatNoSensorHint => L("HeatNoSensorHint");

    public static string TemperatureSensors => L("TemperatureSensors");

    public static string TemperatureSensor => L("TemperatureSensor");

    public static string TemperatureNow => L("TemperatureNow");

    public static string TemperatureHigh => L("TemperatureHigh");

    public static string TemperatureCritical => L("TemperatureCritical");

    public static string TemperatureGuarded => L("TemperatureGuarded");

    public static string TemperatureProcessor => L("TemperatureProcessor");
    public static string ConversionNow => L("ConversionNow");
    public static string ConversionIdle => L("ConversionIdle");
    public static string ConversionWaiting(int n) => n switch { 0 => L("ConversionWaiting_1"), 1 => L("ConversionWaiting_2"), _ => F("ConversionWaiting_3", n) };
    public static string PagesOf(int done, int total) => F("PagesOf_1", done, total);
    public static string ConvertedCache => L("ConvertedCache");
    public static string ConvertedAhead => L("ConvertedAhead");
    public static string ConvertedCacheHint => L("ConvertedCacheHint");
    public static string ConvertedAheadHint => L("ConvertedAheadHint");
    public static string BytesOf(long used, long max) => F("BytesOf_1", Bytes(used), Bytes(max));
    public static string ConversionNext => L("ConversionNext");
    public static string ConvertNow => L("ConvertNow");
    public static string ConversionFailures => L("ConversionFailures");
    public static string ConversionNoFailures => L("ConversionNoFailures");
    public static string UnknownBook => L("UnknownBook");
    public static string ConversionQueuedToast(string name) => F("ConversionQueuedToast_1", name);
    public static string TryAnyway => L("TryAnyway");
    public static string TryAnywayHint => L("TryAnywayHint");
    public static string ConversionFailedWithRaisedLimits => L("ConversionFailedWithRaisedLimits");
    public static string ConversionSource(string source) => source switch
    {
        "SOLID_RAR" => L("ConversionSource_SOLID_RAR"),
        "SOLID_7Z" => L("ConversionSource_SOLID_7Z"),
        "RAR" => L("ConversionSource_RAR"),
        "7Z" => L("ConversionSource_7Z"),
        "TAR" => L("ConversionSource_TAR"),
        "ACBF" => L("ConversionSource_ACBF"),
        "SMALLER" => L("ConversionSource_SMALLER"),
        _ => source,
    };
    public static string ConversionKind(string kind) => kind switch
    {
        "LIBRARY" => L("ConversionKind_LIBRARY"),
        "AHEAD_OF_TIME" => L("ConversionKind_AHEAD_OF_TIME"),
        "ON_DEMAND" => L("ConversionKind_ON_DEMAND"),
        "SMALLER" => L("ConversionKind_SMALLER"),
        _ => kind,
    };
    public static string ConversionHistory => L("ConversionHistory");
    public static string ConversionHistoryEmpty => L("ConversionHistoryEmpty");
    public static string ConversionHistoryHint => L("ConversionHistoryHint");
    public static string ConversionReason(string reason) => reason switch
    {
        "SCAN" => L("ConversionReason_SCAN"),
        "READER" => L("ConversionReason_READER"),
        "REQUESTED" => L("ConversionReason_REQUESTED"),
        _ => reason,
    };
    public static string ConversionDestination(string destination, string? targetFile) => destination switch
    {
        "LIBRARY" => L("ConversionDestination_LIBRARY") + (targetFile is null ? "" : $": {targetFile}"),
        "CACHE_PINNED" => L("ConversionDestination_CACHE_PINNED"),
        "CACHE" => L("ConversionDestination_CACHE"),
        _ => L("ConversionDestination_Other"),
    };
    public static string ConversionTook(double seconds, int pages, long bytes) =>
        F("ConversionTook_1", Duration(seconds), PagesCount(pages)) + (bytes > 0 ? $" · {Bytes(bytes)}" : "");
    public static string DateAndTime(System.DateTime value) => LocalTime.ToLocal(value).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    // scan progress (administration)
    public static string ScanKind(string kind) => kind switch
    {
        "DEEP_SCAN" => L("ScanKind_DEEP_SCAN"),
        "ANALYZE" => L("ScanKind_ANALYZE"),
        "CHANGES" => L("ScanKind_CHANGES"),
        "BARCODES" => L("ScanKind_BARCODES"),
        "MAINTENANCE" => L("ScanKind_MAINTENANCE"),
        _ => L("ScanKind_Other"),
    };
    public static string ScanPhase(string phase) => phase switch
    {
        "DISCOVERING" => L("ScanPhase_DISCOVERING"),
        "COMPARING" => L("ScanPhase_COMPARING"),
        "ANALYZING" => L("ScanPhase_ANALYZING"),
        "FINISHING" => L("ScanPhase_FINISHING"),
        "DONE" => L("ScanPhase_DONE"),
        "FAILED" => L("ScanPhase_FAILED"),
        "CANCELLED" => L("ScanPhase_CANCELLED"),
        _ => phase,
    };
    private static string N(long n) => n.ToString("N0", CultureInfo.CurrentCulture);
    public static string FilesFound(int n) => n == 1 ? L("FilesFound_1") : F("FilesFound_2", N(n));
    /// <summary>Counts down: the files still to compare of all found</summary>
    public static string FilesCompared(int done, int total) => F("FilesCompared_1", N(Left(done, total)), N(total));
    /// <summary>Counts down: the books still to analyze of all</summary>
    public static string BooksOf(int done, int total) => F("BooksOf_1", N(Left(done, total)), N(total));

    /// <summary>What is left of a count that runs up to a total, never below zero</summary>
    private static int Left(int done, int total) => Math.Max(0, total - done);
    public static string BooksAnalyzed(int n) => n == 1 ? L("BooksAnalyzed_1") : F("BooksAnalyzed_2", N(n));
    public static string TotalUnknown => L("TotalUnknown");
    public static string Speed(double? booksPerSecond, double? bytesPerSecond) => booksPerSecond is not { } books
        ? L("Speed_1")
        : (books >= 10 ? books.ToString("0", CultureInfo.InvariantCulture) : books.ToString("0.#", CultureInfo.CurrentCulture)) + L("Speed_2")
          + (bytesPerSecond is { } bytes and > 0 ? " · " + Bytes((long)bytes) + "/s" : "");
    public static string Duration(double seconds) => Math.Round(seconds) switch
    {
        < 1 => L("Duration_1"),
        < 60 and var s => $"{s.ToString(CultureInfo.InvariantCulture)} s",
        < 3600 and var s => $"{Math.Floor(s / 60).ToString(CultureInfo.InvariantCulture)} min {(s % 60).ToString("00", CultureInfo.InvariantCulture)} s",
        var s => $"{Math.Floor(s / 3600).ToString(CultureInfo.InvariantCulture)} h {Math.Floor(s % 3600 / 60).ToString("00", CultureInfo.InvariantCulture)} min",
    };
    public static string TimeLeft(double seconds) => seconds < 5 ? L("TimeLeft_1") : F("TimeLeft_2", Duration(seconds));
    public static string Elapsed(double seconds) => F("Elapsed_1", Duration(seconds));
    public static string FinishedIn(string phase, double seconds) => F("FinishedIn_1", ScanPhase(phase), Duration(seconds));
    public static string ScanThrottled => L("ScanThrottled");
    public static string ScanThrottledHint => L("ScanThrottledHint");
    /// <summary>Who slows a scan down: the latest reader's e-mail (null: not signed in), how they signed in, their app and request</summary>
    public static string ScanThrottledBy(string? user, string? client, string? agent, string request, string? address = null)
    {
        var how = client switch
        {
            "browser" => L("ThrottledByBrowser"),
            "apiKey" => L("ThrottledByApiKey"),
            "basic" => L("ThrottledByBasic"),
            _ => null,
        };
        if (how is not null && !string.IsNullOrEmpty(agent))
        {
            how = F("ThrottledByAgent_2", how, agent);
        }
        var who = user ?? L("ThrottledBySomeone");
        if (!string.IsNullOrEmpty(address))
        {
            who = F("ThrottledByAgent_2", who, address);
        }
        return F("ScanThrottledBy_3", who, how ?? agent ?? "?", request);
    }
    public static string ScanAdded(int n) => F("ScanAdded_1", N(n));
    public static string ScanChanged(int n) => F("ScanChanged_1", N(n));
    public static string ScanRemoved(int n) => F("ScanRemoved_1", N(n));
    public static string ScanSeriesRemoved(int n) => n == 1 ? L("ScanSeriesRemoved_1") : F("ScanSeriesRemoved_2", N(n));
    public static string ScanErrors(int n) => n == 1 ? L("ScanErrors_1") : F("ScanErrors_2", N(n));
    public static string ConversionsPending(int waiting, bool running) => (waiting + (running ? 1 : 0)) switch
    {
        0 => "",
        1 => L("ConversionsPending_1"),
        var n => F("ConversionsPending_var_n", N(n)),
    };
    public static string LastScan => L("LastScan");
    public static string ScanningNow => L("ScanningNow");

    // library cards (Libraries)
    public static string LibraryLocation => L("LibraryLocation");
    public static string LibraryFiles => L("LibraryFiles");
    public static string WritableHintShort => L("WritableHintShort");
    public static string WriteFolderBadge => L("WriteFolderBadge");
    public static string WriteFolderHintShort(string path, bool writable) =>
        writable ? F("WriteFolderHintShort_3", path) : path.Length > 0 ? F("WriteFolderHintShort_1", path) : L("WriteFolderHintShort_2");
    public static string ReadOnlyHintShort => L("ReadOnlyHintShort");
    public static string ScanSchedule => L("ScanSchedule");
    public static string WatchingForChanges => L("WatchingForChanges");
    public static string LibraryFormats => L("LibraryFormats");
    public static string LibraryMetadata => L("LibraryMetadata");
    public static string ConversionToCbz => L("ConversionToCbz");
    public static string ExcludedFolders => L("ExcludedFolders");
    public static string YourReading => L("YourReading");
    public static string NeedsAttention => L("NeedsAttention");
    public static string StatSeries => L("StatSeries");
    public static string StatBooks => L("StatBooks");
    public static string StatPages => L("StatPages");
    public static string StatOnDisk => L("StatOnDisk");
    public static string StatSize => L("StatSize");
    public static string StatOnDiskHint => L("StatOnDiskHint");
    public static string LibraryStatistics => L("LibraryStatistics");
    public static string TrashHint => L("TrashHint");
    public static string ScanIgnored(int n) => F("ScanIgnored_1", N(n));
    public static string ScanIgnoredHint => L("ScanIgnoredHint");
    /// <summary>Counts down while conversions wait or run, then names how many were converted</summary>
    public static string ScanConversions(int left, int total, int done) => left > 0 ? F("ScanConversions_1", N(left), N(total)) : F("ScanConversions_2", N(done));
    public static string ConversionCurrent(string? name, int pagesDone, int pagesTotal) =>
        (string.IsNullOrEmpty(name) ? L("ConversionCurrent_1") : F("ConversionCurrent_2", name)) + (pagesTotal > 0 ? F("ConversionCurrent_3", N(pagesDone), N(pagesTotal)) : "");
    public static string ConversionsTook(double seconds, double? perBook) =>
        F("ConversionsTook_1", Duration(seconds)) + (perBook is { } average ? F("ConversionsTook_2", Duration(average)) : "");
    public static string ConversionsRunningFor(double seconds, double? perBook) =>
        F("ConversionsRunningFor_1", Duration(seconds)) + (perBook is { } average ? F("ConversionsRunningFor_2", Duration(average)) : "");
    public static string ReadingBarcodes(int done, int total) => F("ReadingBarcodes_1", N(Left(done, total)), N(total));
    public static string BarcodesRead(int done) => done == 1 ? L("BarcodesRead_1") : F("BarcodesRead_2", N(done));
    public static string ReadingImprints(int done, int total) => F("ReadingImprints_1", N(Left(done, total)), N(total));
    public static string ImprintsRead(int done) => done == 1 ? L("ImprintsRead_1") : F("ImprintsRead_2", N(done));
    public static string OcrHint => L("OcrHint");
    /// <summary>A catch-up task (MaintenanceTasks) with the books it still has to go through</summary>
    public static string Maintenance(string task, int done, int total) => task switch
    {
        "PAGE_CHECKSUMS" => F("Maintenance_PAGE_CHECKSUMS", N(Left(done, total)), N(total)),
        "PAGE_HASHES" => F("Maintenance_PAGE_HASHES", N(Left(done, total)), N(total)),
        "PANELS" => F("Maintenance_PANELS", N(Left(done, total)), N(total)),
        "FILE_DETAILS" => F("Maintenance_FILE_DETAILS", N(Left(done, total)), N(total)),
        "WIDE_COVERS" => F("Maintenance_WIDE_COVERS", N(Left(done, total)), N(total)),
        "OUTDATED_COVERS" => F("Maintenance_OUTDATED_COVERS", N(Left(done, total)), N(total)),
        "CHECK_AGAIN" => F("Maintenance_CHECK_AGAIN", N(Left(done, total)), N(total)),
        "REPLACE_ORIGINALS" => F("Maintenance_REPLACE_ORIGINALS", N(Left(done, total)), N(total)),
        "MOVE_INTO_LIBRARY" => F("Maintenance_MOVE_INTO_LIBRARY", N(Left(done, total)), N(total)),
        "ARRANGE_FILES" => F("Maintenance_ARRANGE_FILES", N(Left(done, total)), N(total)),
        "PLAIN_NAMES" => F("Maintenance_PLAIN_NAMES", N(Left(done, total)), N(total)),
        _ => F("Maintenance_Other", N(Left(done, total)), N(total)),
    };
    public static string MaintenanceHint => L("MaintenanceHint");
    public static string BarcodesFound(int n) => n == 1 ? L("BarcodesFound_1") : F("BarcodesFound_2", N(n));
    public static string UpcsFound(int n) => n == 1 ? L("UpcsFound_1") : F("UpcsFound_2", N(n));
    public static string BarcodesHint => L("BarcodesHint");
    public static string LibraryIdentified => L("LibraryIdentified");
    public static string LibraryIdentifiedHow => L("LibraryIdentifiedHow");
    public static string IdentifiedHint => L("IdentifiedHint");
    public static string DetailIdentification => L("DetailIdentification");
    public static string DetailIdentificationHint => L("DetailIdentificationHint");
    public static string DetailColumnHow => L("DetailColumnHow");
    public static string DetailByIsbn => L("DetailByIsbn");
    public static string DetailByUpc => L("DetailByUpc");
    public static string DetailNotIdentified => L("DetailNotIdentified");
    public static string DetailShowNotIdentified => L("DetailShowNotIdentified");
    public static string DetailOtherCodeOnly => L("DetailOtherCodeOnly");
    public static string DetailNoNumber => L("DetailNoNumber");
    public static string DetailLookups => L("DetailLookups");
    public static string DetailLookupsHint => L("DetailLookupsHint");
    public static string DetailLookupsOff => L("DetailLookupsOff");
    public static string ScanConversionsHint => L("ScanConversionsHint");
    public static string ConversionsWaiting(int n) => F("ConversionsWaiting_1", N(n));
    public static string ConversionRunning => L("ConversionRunning");
    public static string ConversionsFailed(int n) => F("ConversionsFailed_1", N(n));
    public static string LibraryConversions => L("LibraryConversions");
    /// <summary>Counts down the books still to convert, then says none are left</summary>
    public static string LibraryConverted(int converted, int convertible) =>
        converted < convertible ? F("LibraryConverted_1", N(convertible - converted), N(convertible)) : F("LibraryConverted_2", N(convertible));
    public static string LibraryConvertedHint => L("LibraryConvertedHint");
    public static string ConversionsStartAfter(string after) => after == ConversionStartsAfter.Hashing
        ? L("ConversionsStartAfter_1") : L("ConversionsStartAfter_2");
    public static string ConversionsStartAfterHint => L("ConversionsStartAfterHint");
    public static string LibraryNotPreConverted(int n) => F("LibraryNotPreConverted_1", N(n));
    public static string LibraryIgnored(int n) => F("LibraryIgnored_1", N(n));
    public static string LibraryNeedsALook(int n) => n == 1 ? L("LibraryNeedsALook_1") : F("LibraryNeedsALook_2", N(n));
    public static string LibraryUnreadable(int n) => F("LibraryUnreadable_1", N(n));

    // duplicates (administration)
    public static string Duplicates => L("Duplicates");
    public static string RepeatedPages => L("RepeatedPages");
    public static string RepeatedPagesIntro => L("RepeatedPagesIntro");
    public static string RepeatedPagesNoLibrary => L("RepeatedPagesNoLibrary");
    public static string RepeatedPagesHowFound => L("RepeatedPagesHowFound");
    public static string RepeatedPagesToDecide => L("RepeatedPagesToDecide");
    public static string RepeatedPagesSkipped => L("RepeatedPagesSkipped");
    public static string RepeatedPagesKept => L("RepeatedPagesKept");
    public static string RepeatedPagesNone => L("RepeatedPagesNone");
    public static string RepeatedPagesNoneDecided => L("RepeatedPagesNoneDecided");
    public static string RepeatedPageSkip => L("RepeatedPageSkip");
    public static string RepeatedPageKeep => L("RepeatedPageKeep");
    public static string RepeatedPageUndo => L("RepeatedPageUndo");
    public static string RepeatedPageBooks => L("RepeatedPageBooks");
    public static string RepeatedPageHideBooks => L("RepeatedPageHideBooks");
    public static string RepeatedPageSkippedToast => L("RepeatedPageSkippedToast");
    public static string RepeatedPageKeptToast => L("RepeatedPageKeptToast");
    public static string RepeatedPageUndoneToast => L("RepeatedPageUndoneToast");
    public static string RepeatedPageEnlarge => L("RepeatedPageEnlarge");
    public static string RepeatedPageCounts(int books, int series) =>
        F("RepeatedPageCounts", BooksCount(books), SeriesCount(series));
    public static string RepeatedPageMatches(int pages) => pages == 1 ? L("RepeatedPageMatches_1") : F("RepeatedPageMatches_2", N(pages));
    public static string RepeatedPageAt(int page) => F("RepeatedPageAt_1", page);
    public static string RepeatedPagesMoreBooks(long more) => more == 1 ? L("RepeatedPagesMoreBooks_1") : F("RepeatedPagesMoreBooks_2", N(more));
    public static string DuplicatesIntro => L("DuplicatesIntro");
    public static string DuplicatesWhatHappens => L("DuplicatesWhatHappens");
    public static string DuplicateWhy(string reason, string key, IEnumerable<string?> isbnSources, IEnumerable<string?>? gtinSources = null,
        bool otherIsbn = false)
    {
        if (reason == "GTIN")
        {
            var sources = (gtinSources ?? []).ToList();
            var from = sources.Contains("OCR") ? (sources.All(source => source == "OCR") ? L("DuplicateWhy_10") : L("DuplicateWhy_11"))
                : sources.Contains("BARCODE") && sources.Contains("COMICINFO") ? L("DuplicateWhy_1")
                : sources.Contains("BARCODE") ? L("DuplicateWhy_2") : L("DuplicateWhy_3");
            return F("DuplicateWhy_4", GtinDisplay(key), from)
                + L("DuplicateWhy_5");
        }
        if (reason != "ISBN")
        {
            return L("DuplicateWhy_6");
        }
        var barcode = isbnSources.Contains("BARCODE");
        var ocr = isbnSources.Contains("OCR");
        return F("DuplicateWhy_7", key)
            + (barcode ? L("DuplicateWhy_8") : "")
            + (ocr ? L("DuplicateWhy_9") : "")
            + (otherIsbn ? L("DuplicateWhy_12") : "");
    }
    public static string DuplicateOtherIsbn(string ownIsbn) => F("DuplicateOtherIsbn_1", ownIsbn);
    public static string DuplicateOtherIsbnHint => L("DuplicateOtherIsbnHint");
    public static string OtherIsbns => L("OtherIsbns");
    public static string OtherIsbnsHint => L("OtherIsbnsHint");
    public static string DuplicatesDecided => L("DuplicatesDecided");
    public static string DuplicatesUndecided => L("DuplicatesUndecided");
    public static string DuplicateKeep => L("DuplicateKeep");
    public static string DuplicateKeepColumn => L("DuplicateKeepColumn");
    public static string DuplicateKeepThis(string title) => F("DuplicateKeepThis_1", title);
    public static string DuplicateKept => L("DuplicateKept");
    public static string DuplicateToCleanUp => L("DuplicateToCleanUp");
    public static string DuplicateGroupState(int toCleanUp) => toCleanUp == 1 ? L("DuplicateGroupState_1") : F("DuplicateGroupState_2", N(toCleanUp));
    public static string DuplicateChooseHint => L("DuplicateChooseHint");
    public static string DuplicateUndo => L("DuplicateUndo");
    public static string DuplicateChoiceSaved => L("DuplicateChoiceSaved");
    public static string DuplicateConverted => L("DuplicateConverted");
    public static string DuplicateWritable => L("DuplicateWritable");
    public static string DuplicateReadOnly => L("DuplicateReadOnly");
    public static string DuplicateDeleteOthers => L("DuplicateDeleteOthers");
    public static string DuplicateDeleteOthersTitle => L("DuplicateDeleteOthersTitle");
    public static string DuplicateDeleteOthersMessage(IEnumerable<string> files) =>
        F("DuplicateDeleteOthersMessage_1", string.Join(", ", files));
    public static string DuplicatesDeleted(int n) => n == 1 ? L("DuplicatesDeleted_1") : F("DuplicatesDeleted_2", N(n));
    public static string DuplicatesCleanupList => L("DuplicatesCleanupList");
    public static string DuplicatesCleanupCsv => L("DuplicatesCleanupCsv");
    public static string DuplicatesCleanupText => L("DuplicatesCleanupText");
    public static string DuplicatesCleanupHint => L("DuplicatesCleanupHint");
    public static string DuplicatesNone => L("DuplicatesNone");
    public static string DuplicatesHashHint => L("DuplicatesHashHint");
    public static string DuplicateReasonName(string reason) => reason switch
    {
        "FILE" => L("DuplicateReasonName_FILE"),
        "ISBN" => L("DuplicateReasonName_ISBN"),
        "GTIN" => L("DuplicateReasonName_GTIN"),
        _ => reason,
    };
    public static string DuplicateGroupTitle(string reason, string key, int books) => reason switch
    {
        "ISBN" => F("DuplicateGroupTitle_ISBN", key, N(books)),
        "GTIN" => F("DuplicateGroupTitle_GTIN", GtinDisplay(key), N(books)),
        _ => F("DuplicateGroupTitle_Other", N(books)),
    };
    /// <summary>A GTIN duplicate key as printed under a barcode: <c>main+addon</c> becomes "main addon"</summary>
    public static string GtinDisplay(string key) => key.Replace('+', ' ');
    public static string GtinFromShort(string? source) => source switch
    {
        "BARCODE" => L("GtinFromShort_BARCODE"),
        "COMICINFO" => L("GtinFromShort_COMICINFO"),
        "OCR" => L("GtinFromShort_OCR"),
        _ => "",
    };
    public static string AllDuplicates => L("AllDuplicates");
    public static string DuplicatesCount(long n) => n == 1 ? L("DuplicatesCount_1") : F("DuplicatesCount_2", N(n));
    public static string ReadState => L("ReadState");
    public static string StateRead => L("StateRead");
    public static string StateUnread => L("StateUnread");
    public static string StateAtPage(int page) => F("StateAtPage_1", N(page));
    /// <summary>Where an ISBN came from, short (a column of the duplicates page)</summary>
    public static string IsbnFromShort(string? source) => source switch
    {
        "COMICINFO" => L("IsbnFromShort_COMICINFO"),
        "BARCODE" => L("IsbnFromShort_BARCODE"),
        "OCR" => L("IsbnFromShort_OCR"),
        "USER" => L("IsbnFromShort_USER"),
        "MATCHED" => L("IsbnFromShort_MATCHED"),
        _ => "",
    };

    public static string IsbnFrom(string? source) => source switch
    {
        "COMICINFO" => L("IsbnFrom_COMICINFO"),
        "BARCODE" => L("IsbnFrom_BARCODE"),
        "OCR" => L("IsbnFrom_OCR"),
        "USER" => L("IsbnFrom_USER"),
        "MATCHED" => L("IsbnFrom_MATCHED"),
        _ => "",
    };
    public static string Book => L("Book");

    // ignored files (administration)
    public static string IgnoredFiles => L("IgnoredFiles");
    public static string BackgroundWorkRunning => L("BackgroundWorkRunning");
    public static string BackgroundWork => L("BackgroundWork");
    public static string BackgroundWorkIntro => L("BackgroundWorkIntro");
    public static string BackgroundWorkRunningNow => L("BackgroundWorkRunningNow");
    public static string BackgroundWorkPausedNow => L("BackgroundWorkPausedNow");
    public static string BackgroundWorkWaiting(int n) => F("BackgroundWorkWaiting", N(n));
    public static string BackgroundWorkTasks(int n) => F("BackgroundWorkTasks", N(n));
    public static string BackgroundWorkMore(int n) => F("BackgroundWorkMore", N(n));
    public static string BackgroundWorkServer => L("BackgroundWorkServer");
    public static string BackgroundWorkColState => L("BackgroundWorkColState");
    public static string BackgroundWorkColTask => L("BackgroundWorkColTask");
    public static string BackgroundWorkColLibrary => L("BackgroundWorkColLibrary");
    public static string BackgroundWorkColProgress => L("BackgroundWorkColProgress");
    public static string BackgroundWorkTitle(string tasks) => F("BackgroundWorkTitle", tasks);
    public static string BackgroundWorkConversions => L("BackgroundWorkConversions");
    public static string BackgroundWorkConversionsHint => L("BackgroundWorkConversionsHint");
    public static string BackgroundWorkConverting => L("BackgroundWorkConverting");
    public static string BackgroundWorkAfterConversions => L("BackgroundWorkAfterConversions");
    public static string BackgroundWorkConversionsWaiting(int n) => F("BackgroundWorkConversionsWaiting", N(n));
    public static string BackgroundWorkConvertingAndWaiting(int n) => F("BackgroundWorkConvertingAndWaiting", N(n));

    /// <summary>A background task's type (<c>TaskQueueStatus</c> names, <c>tasks</c> of the task progress)</summary>
    public static string TaskType(string type) => type switch
    {
        "ScanLibrary" => L("TaskType_ScanLibrary"),
        "ScanChanges" => L("TaskType_ScanChanges"),
        "ScanTest" => L("TaskType_ScanTest"),
        "IdentificationTest" => L("TaskType_IdentificationTest"),
        "AnalyzeLibrary" => L("TaskType_AnalyzeLibrary"),
        "AnalyzePending" => L("TaskType_AnalyzePending"),
        "RefreshMetadata" => L("TaskType_RefreshMetadata"),
        "AnalyzeSeries" => L("TaskType_AnalyzeSeries"),
        "RefreshSeriesMetadata" => L("TaskType_RefreshSeriesMetadata"),
        "EmptyTrash" => L("TaskType_EmptyTrash"),
        "FindUnfinishedWork" => L("TaskType_FindUnfinishedWork"),
        "HashLibrary" => L("TaskType_HashLibrary"),
        "ConvertLibrary" => L("TaskType_ConvertLibrary"),
        "ApplyIdentificationFile" => L("TaskType_ApplyIdentificationFile"),
        "ReadBarcodes" => L("TaskType_ReadBarcodes"),
        "HashPages" => L("TaskType_HashPages"),
        "ReadPanels" => L("TaskType_ReadPanels"),
        "ReadIsbnText" => L("TaskType_ReadIsbnText"),
        "ReadBookIsbnText" => L("TaskType_ReadBookIsbnText"),
        "LookupIsbn" => L("TaskType_LookupIsbn"),
        "MatchIsbnByTitle" => L("TaskType_MatchIsbnByTitle"),
        "FillMatchedIssues" => L("TaskType_FillMatchedIssues"),
        "FindIssueLists" => L("TaskType_FindIssueLists"),
        "FindMissingBooks" => L("TaskType_FindMissingBooks"),
        "WriteDetails" => L("TaskType_WriteDetails"),
        "ReplaceOriginals" => L("TaskType_ReplaceOriginals"),
        "MoveIntoLibrary" => L("TaskType_MoveIntoLibrary"),
        "ArrangeFiles" => L("TaskType_ArrangeFiles"),
        "AutomaticCovers" => L("TaskType_AutomaticCovers"),
        "CropWideCovers" => L("TaskType_CropWideCovers"),
        "RemakeCovers" => L("TaskType_RemakeCovers"),
        "CheckFilesAgain" => L("TaskType_CheckFilesAgain"),
        "Maintenance" => L("TaskType_Maintenance"),
        _ => L("TaskType_Other"),
    };

    /// <summary>What a background task (<see cref="TaskType"/>) does, in a sentence; null for a type without one</summary>
    public static string? TaskHint(string type) => type switch
    {
        "ScanLibrary" => L("TaskHint_ScanLibrary"),
        "ScanChanges" => L("TaskHint_ScanChanges"),
        "ScanTest" => L("TaskHint_ScanTest"),
        "IdentificationTest" => L("TaskHint_IdentificationTest"),
        "AnalyzeLibrary" => L("TaskHint_AnalyzeLibrary"),
        "AnalyzePending" => L("TaskHint_AnalyzePending"),
        "RefreshMetadata" => L("TaskHint_RefreshMetadata"),
        "AnalyzeSeries" => L("TaskHint_AnalyzeSeries"),
        "RefreshSeriesMetadata" => L("TaskHint_RefreshSeriesMetadata"),
        "EmptyTrash" => L("TaskHint_EmptyTrash"),
        "FindUnfinishedWork" => L("TaskHint_FindUnfinishedWork"),
        "HashLibrary" => L("TaskHint_HashLibrary"),
        "ConvertLibrary" => L("TaskHint_ConvertLibrary"),
        "ApplyIdentificationFile" => L("TaskHint_ApplyIdentificationFile"),
        "ReadBarcodes" => L("TaskHint_ReadBarcodes"),
        "HashPages" => L("TaskHint_HashPages"),
        "ReadPanels" => L("TaskHint_ReadPanels"),
        "ReadIsbnText" => L("TaskHint_ReadIsbnText"),
        "ReadBookIsbnText" => L("TaskHint_ReadBookIsbnText"),
        "LookupIsbn" => L("TaskHint_LookupIsbn"),
        "MatchIsbnByTitle" => L("TaskHint_MatchIsbnByTitle"),
        "FillMatchedIssues" => L("TaskHint_FillMatchedIssues"),
        "FindIssueLists" => L("TaskHint_FindIssueLists"),
        "FindMissingBooks" => L("TaskHint_FindMissingBooks"),
        "WriteDetails" => L("TaskHint_WriteDetails"),
        "ReplaceOriginals" => L("TaskHint_ReplaceOriginals"),
        "MoveIntoLibrary" => L("TaskHint_MoveIntoLibrary"),
        "ArrangeFiles" => L("TaskHint_ArrangeFiles"),
        "AutomaticCovers" => L("TaskHint_AutomaticCovers"),
        "CropWideCovers" => L("TaskHint_CropWideCovers"),
        "RemakeCovers" => L("TaskHint_RemakeCovers"),
        "CheckFilesAgain" => L("TaskHint_CheckFilesAgain"),
        "Maintenance" => L("TaskHint_Maintenance"),
        _ => null,
    };

    public static string BackgroundWorkHelperHint => L("BackgroundWorkHelperHint");

    /// <summary>The books a waiting task still has to go through</summary>
    public static string BooksLeft(int n) => n == 1 ? L("BooksLeft_1") : F("BooksLeft_2", N(n));
    public static string IgnoredIntro => L("IgnoredIntro");
    public static string Library => L("Library");
    public static string SearchByName => L("SearchByName");
    public static string IgnoredSearchPlaceholder => L("IgnoredSearchPlaceholder");
    public static string IgnoredReason => L("IgnoredReason");
    public static string AllReasons => L("AllReasons");
    public static string IgnoredNone => L("IgnoredNone");
    public static string NothingFound => L("NothingFound");
    public static string Seen => L("Seen");
    public static string Actions => L("Actions");
    public static string Include => L("Include");
    public static string Keep => L("Keep");
    public static string KeepHint => L("KeepHint");
    public static string IgnoreFile => L("IgnoreFile");
    public static string UndoDecision => L("UndoDecision");
    public static string UndoDecisionHint => L("UndoDecisionHint");
    public static string CheckAgain => L("CheckAgain");
    public static string CheckAgainHint => L("CheckAgainHint");
    public static string IgnoredLook => L("IgnoredLook");
    public static string IgnoredLookHint => L("IgnoredLookHint");
    public static string IgnoredOpenBookHint => L("IgnoredOpenBookHint");
    public static string SamplesSummary(int sampled, int comic, int text, int unclear) => F("SamplesSummary_4", N(sampled), N(comic), N(text), N(unclear));
    public static string SamplesComicNeeds(int pages) => F("SamplesComicNeeds_1", N(pages));
    public static string SamplesTextNeeds(int textPages, int comicPages) => F("SamplesTextNeeds_2", N(textPages), N(comicPages));
    public static string SamplesPages => L("SamplesPages");
    public static string SamplePage(int page) => F("SamplePage_1", N(page));
    /// <summary>What a sampled page looked like: COMIC, TEXT or UNKNOWN</summary>
    public static string SampleKind(string kind) => kind switch
    {
        "COMIC" => L("SampleKind_COMIC"),
        "TEXT" => L("SampleKind_TEXT"),
        _ => L("SampleKind_UNKNOWN"),
    };
    public static string SamplePictures(int percent) => F("SamplePictures_1", Percent(percent));
    public static string SampleRunningText(int lines, int letters) => F("SampleRunningText_2", N(lines), N(letters));
    public static string SampleLettering(int letters) => F("SampleLettering_1", N(letters));
    public static string SampleSmallPictures(int percent, int letters) => F("SampleSmallPictures_2", Percent(percent), N(letters));
    public static string SamplesMissing => L("SamplesMissing");
    public static string CheckStateName(string check) => check switch
    {
        Contracts.Admin.IgnoredFileChecks.Running => L("CheckState_RUNNING"),
        Contracts.Admin.IgnoredFileChecks.Paused => L("CheckState_PAUSED"),
        _ => L("CheckState_QUEUED"),
    };
    public static string CheckQueuedHint => L("CheckQueuedHint");
    public static string CheckPausedHint => L("CheckPausedHint");
    public static string CheckAlreadyQueued => L("CheckAlreadyQueued");
    public static string CheckedStillFailing(string time) => F("CheckedStillFailing_1", time);
    public static string LastRead(string time) => F("LastRead_1", time);
    public static string CheckFixedToast(string name) => F("CheckFixedToast_1", name);
    public static string CheckAgainToast(string name) => F("CheckAgainToast_1", name);
    public static string CheckAgainRulesHint => L("CheckAgainRulesHint");
    public static string CheckAgainReconvertToast(string name) => F("CheckAgainReconvertToast_1", name);
    public static string CheckedNoChange(string time) => F("CheckedNoChange_1", time);
    public static string CheckLeftListToast(string name) => F("CheckLeftListToast_1", name);
    public static string CheckAllAgain => L("CheckAllAgain");
    public static string CheckAllAgainCount(long n) => n == 1 ? L("CheckAllAgainCount_One") : F("CheckAllAgainCount_Many", N(n));
    public static string CheckAllAgainHint => L("CheckAllAgainHint");
    public static string CheckAllAgainNote => L("CheckAllAgainNote");
    public static string CheckAllAgainTitle => L("CheckAllAgainTitle");

    /// <summary>The confirmation of "Check all again"; <paramref name="n"/> 0: the number is not known (all reasons)</summary>
    public static string CheckAllAgainMessage(long n) => F("CheckAllAgainMessage_1",
        n == 0 ? L("CheckAllAgainFiles_All") : n == 1 ? L("CheckAllAgainFiles_One") : F("CheckAllAgainFiles_Many", N(n)));
    public static string CheckAllAgainToast(int n) => n == 1 ? L("CheckAllAgainToast_One") : F("CheckAllAgainToast_Many", N(n));
    public static string CheckAllAgainReconvertToast(int n, int reconverting) => F("CheckAllAgainReconvertToast_2", N(n), N(reconverting));
    public static string Previous => L("Previous");
    public static string Next => L("Next");
    public static string PageOf(int page, int total) => F("PageOf_1", page, total);
    public static string IncludedToast(string name) => F("IncludedToast_1", name);
    public static string IgnoredToast(string name) => F("IgnoredToast_1", name);
    public static string UndoneToast(string name) => F("UndoneToast_1", name);
    public static string IgnoreThisFile => L("IgnoreThisFile");
    public static string IgnoreThisFileHint => L("IgnoreThisFileHint");
    public static string IgnoredReasonName(string reason) => reason switch
    {
        "TEXT_BOOK" => L("IgnoredReasonName_TEXT_BOOK"),
        "IGNORED_BY_ADMIN" => L("IgnoredReasonName_IGNORED_BY_ADMIN"),
        "NEEDS_A_LOOK" => L("IgnoredReasonName_NEEDS_A_LOOK"),
        "UNREADABLE" => L("IgnoredReasonName_UNREADABLE"),
        "DAMAGED_PAGES" => L("IgnoredReasonName_DAMAGED_PAGES"),
        "ENCRYPTED" => L("IgnoredReasonName_ENCRYPTED"),
        "UNSUPPORTED" => L("IgnoredReasonName_UNSUPPORTED"),
        "INCLUDED" => L("IgnoredReasonName_INCLUDED"),
        _ => reason,
    };
    public static string IncludeTextBooks => L("IncludeTextBooks");
    public static string IncludeTextBooksHint => L("IncludeTextBooksHint");
    public static string ConvertTextBooksNeedsInclude => L("ConvertTextBooksNeedsInclude");

    // book search (find books by file, metadata, ISBN, pages)
    public static string FindBooks => L("FindBooks");
    public static string CoverColumn => L("CoverColumn");
    public static string FindBooksIntro => L("FindBooksIntro");
    public static string SearchAction => L("SearchAction");
    public static string Any => L("Any");
    public static string Yes => L("Yes");
    public static string No => L("No");
    public static string FilterTextGroup => L("FilterTextGroup");
    public static string FilterMetadataGroup => L("FilterMetadataGroup");
    public static string FilterFileGroup => L("FilterFileGroup");
    public static string FilterLibraryGroup => L("FilterLibraryGroup");
    public static string ExpertFilters => L("ExpertFilters");
    public static string ExpertFiltersHint => L("ExpertFiltersHint");
    public static string FilterAddedGroup => L("FilterAddedGroup");
    public static string AddedField => L("AddedField");
    public static string AddedFromField => L("AddedFromField");
    public static string AddedToField => L("AddedToField");
    public static string InTheLastDays(string days) => F("InTheLastDays", days);
    public static string PresetAddedLastDays(string days) => F("PresetAddedLastDays", days);
    public static string FilterPagesGroup => L("FilterPagesGroup");
    public static string FullTextField => L("FullTextField");
    public static string TitleContains => L("TitleContains");
    public static string FileNameContains => L("FileNameContains");
    public static string PathContains => L("PathContains");
    public static string AuthorContains => L("AuthorContains");
    public static string IdentifiedFilter => L("IdentifiedFilter");
    public static string HasIsbn => L("HasIsbn");
    public static string HasUpc => L("HasUpc");
    public static string BookBarcode => L("BookBarcode");
    public static string BookBarcodeHint => L("BookBarcodeHint");
    public static string BookBarcodePage(int page) => F("BookBarcodePage", page);
    public static string BookOcr => L("BookOcr");
    public static string BookOcrHint => L("BookOcrHint");
    public static string BookOcrReadAgain => L("BookOcrReadAgain");
    public static string BookOcrReadAgainHint => L("BookOcrReadAgainHint");

    /// <summary>A book's OCR read that a person asked for (<c>BookOcrDto.Reading</c>): waiting or running</summary>
    public static string BookOcrReading(string reading) => reading == "RUNNING" ? L("BookOcrRunning") : L("BookOcrWaiting");
    public static string BookOcrOutdated => L("BookOcrOutdated");
    public static string BookOcrNotRead => L("BookOcrNotRead");

    /// <summary>What the stored OCR search of a book found (<c>BookOcrDto.Result</c>)</summary>
    public static string BookOcrResult(string result, int textPages) => result switch
    {
        "FOUND" => L("BookOcr_FOUND"),
        "NONE" => F("BookOcr_NONE", textPages),
        "NO_TEXT_PAGE" => L("BookOcr_NO_TEXT_PAGE"),
        "FAILED" => L("BookOcr_FAILED"),
        _ => result,
    };

    /// <summary>The pages the OCR read and could not read, when, and how long it took</summary>
    public static string BookOcrDetails(IReadOnlyList<int> readPages, IReadOnlyList<int> failedPages, DateTime? scanned, double seconds)
    {
        var parts = new List<string>();
        if (readPages.Count > 0)
        {
            parts.Add(F("BookOcrPagesRead", string.Join(", ", readPages)));
        }
        if (failedPages.Count > 0)
        {
            parts.Add(F("BookOcrPagesFailed", string.Join(", ", failedPages)));
        }
        if (scanned is { } date)
        {
            parts.Add(DateAndTime(date));
        }
        parts.Add(seconds.ToString("0.0", CultureInfo.CurrentCulture) + " s");
        return string.Join(" · ", parts);
    }

    /// <summary>What the first digits of a barcode say (<c>BookBarcodeDto.Prefix</c>), with the country of a national product code</summary>
    public static string BarcodeKind(string prefix, string? country) => prefix switch
    {
        "ISBN" => L("BarcodeKind_ISBN"),
        "ISSN" => L("BarcodeKind_ISSN"),
        "UPC" => L("BarcodeKind_UPC"),
        "IN_STORE" => L("BarcodeKind_IN_STORE"),
        "COUPON" => L("BarcodeKind_COUPON"),
        _ => country is { Length: > 0 } ? F("BarcodeKind_EAN_Country", country) : L("BarcodeKind_EAN"),
    };
    public static string IsbnSourceField => L("IsbnSourceField");
    public static string BarcodeField => L("BarcodeField");
    public static string HasComicInfo => L("HasComicInfo");
    public static string FileFormatField => L("FileFormatField");
    public static string MediaStatusField => L("MediaStatusField");
    public static string SolidField => L("SolidField");
    public static string ConvertedField => L("ConvertedField");
    public static string OriginalReplacedField => L("OriginalReplacedField");
    public static string UploadedField => L("UploadedField");
    public static string DoublePageField => L("DoublePageField");
    public static string InTrashField => L("InTrashField");
    public static string PageCountField => L("PageCountField");
    public static string PageHeightField => L("PageHeightField");
    public static string PageWidthField => L("PageWidthField");
    public static string FileSizeField => L("FileSizeField");
    public static string AtLeast => L("AtLeast");
    public static string AtMost => L("AtMost");
    public static string PresetNoIsbn => L("PresetNoIsbn");
    public static string PresetNoComicInfo => L("PresetNoComicInfo");
    public static string PresetLowResolution => L("PresetLowResolution");
    public static string PresetErrors => L("PresetErrors");
    public static string PresetBarcodeNone => L("PresetBarcodeNone");
    public static string Presets => L("Presets");
    public static string ResultFile => L("ResultFile");
    public static string ResultIsbn => L("ResultIsbn");
    public static string ResultAdded => L("ResultAdded");
    public static string NoIsbn => L("NoIsbn");
    public static string SortedAscending => L("SortedAscending");
    public static string SortedDescending => L("SortedDescending");
    public static string BooksFound(long n) => n == 1 ? L("BooksFound_1") : F("BooksFound_2", N(n));
    public static string FilterValueName(string value) => value switch
    {
        "COMICINFO" => L("FilterValueName_COMICINFO"),
        "BARCODE" => L("FilterValueName_BARCODE"),
        "OCR" => L("FilterValueName_OCR"),
        "USER" => L("FilterValueName_USER"),
        "MATCHED" => L("FilterValueName_MATCHED"),
        "FOUND" => L("FilterValueName_FOUND"),
        "NONE" => L("FilterValueName_NONE"),
        "FAILED" => L("FilterValueName_FAILED"),
        "NOT_SCANNED" => L("FilterValueName_NOT_SCANNED"),
        "READY" => L("FilterValueName_READY"),
        "ERROR" => L("FilterValueName_ERROR"),
        "UNSUPPORTED" => L("FilterValueName_UNSUPPORTED"),
        "UNKNOWN" => L("FilterValueName_UNKNOWN"),
        "OUTDATED" => L("FilterValueName_OUTDATED"),
        "UNREAD" => Unread,
        "IN_PROGRESS" => InProgress,
        "READ" => Read,
        _ => value,
    };
    public static string IsbnLookupFilter => L("IsbnLookupFilter");
    public static string PanelsFilter => L("PanelsFilter");
    public static string PresetPanels => L("PresetPanels");
    public static string PresetPanelsHint => L("PresetPanelsHint");
    public static string PanelView => L("PanelView");
    public static string PanelViewHint => L("PanelViewHint");
    public static string EditThisPage => L("EditThisPage");
    public static string BackToReading => L("BackToReading");
    public static string EditPanels => L("EditPanels");
    public static string PanelPagesReviewed(int reviewed, int total) => F("PanelPagesReviewed_2", reviewed, total);
    public static string NextUnreviewed => L("NextUnreviewed");
    public static string PanelWholePage => L("PanelWholePage");
    public static string PanelSortRows => L("PanelSortRows");
    public static string PanelCopyPrevious => L("PanelCopyPrevious");
    public static string PanelClear => L("PanelClear");
    public static string PanelUndo => L("PanelUndo");
    public static string PanelReviewed => L("PanelReviewed");
    public static string PanelReviewedHint => L("PanelReviewedHint");
    public static string PanelDone => L("PanelDone");
    public static string PanelCount(int count) => F("PanelCount_1", count);

    /// <summary>Where a page's stored panels come from, and whether they are checked</summary>
    public static string PanelSourceName(string source, bool reviewed) =>
        source switch
        {
            "ACBF" => L("PanelSource_ACBF"),
            "EDITED" => L("PanelSource_EDITED"),
            "DETECTED" => L("PanelSource_DETECTED"),
            _ => L("PanelSource_NONE"),
        } + (reviewed ? "" : " · " + L("PanelUnchecked"));

    public static string PanelKeyDraw => L("PanelKeyDraw");
    public static string PanelKeyDrawHint => L("PanelKeyDrawHint");
    public static string PanelPolygonTool => L("PanelPolygonTool");
    public static string PanelPolygonToolHint => L("PanelPolygonToolHint");
    public static string PanelKeyPolygon => L("PanelKeyPolygon");
    public static string PanelToggleOutline => L("PanelToggleOutline");
    public static string PanelToggleOutlineHint => L("PanelToggleOutlineHint");
    public static string PanelKeyDoubleClick => L("PanelKeyDoubleClick");
    public static string PanelKeyDoubleClickHint => L("PanelKeyDoubleClickHint");
    public static string PanelKeyAltClick => L("PanelKeyAltClick");
    public static string PanelKeyAltClickHint => L("PanelKeyAltClickHint");
    public static string PanelKeyDelete => L("PanelKeyDelete");
    public static string PanelKeyOrder => L("PanelKeyOrder");
    public static string PanelEditNotAllowed => L("PanelEditNotAllowed");
    public static string PanelAllReviewed => L("PanelAllReviewed");
    public static string PanelUnsaved => L("PanelUnsaved");
    public static string PanelSaving => L("PanelSaving");
    public static string PanelNotSaved(string reason) => F("PanelNotSaved_1", reason);
    public static string PanelOf(int panel, int count) => F("PanelOf_2", panel, count);

    /// <summary>The values of the <c>panels</c> filter (docs/panels.md)</summary>
    public static string PanelsValueName(string value) => value switch
    {
        "ACBF" => L("PanelsValue_ACBF"),
        "REVIEWED" => L("PanelsValue_REVIEWED"),
        "COMPLETE" => L("PanelsValue_COMPLETE"),
        "DETECTED" => L("PanelsValue_DETECTED"),
        "NONE" => L("PanelsValue_NONE"),
        _ => value,
    };
    public static string PresetIsbnLookupFilled => L("PresetIsbnLookupFilled");
    public static string PresetIsbnLookupFilledHint => L("PresetIsbnLookupFilledHint");

    /// <summary>The values of the <c>isbnLookup</c> filter: the book's last catalogue lookup</summary>
    public static string IsbnLookupValueName(string value) => value switch
    {
        "FILLED" => L("IsbnLookupValue_FILLED"),
        "NOTHING_FILLED" => L("IsbnLookupValue_NOTHING_FILLED"),
        "NONE" => L("IsbnLookupValue_NONE"),
        "FAILED" => L("IsbnLookupValue_FAILED"),
        "NOT_LOOKED_UP" => L("IsbnLookupValue_NOT_LOOKED_UP"),
        _ => value,
    };
    public static string SortColumnName(string key) => key switch
    {
        "series" => Series,
        "title" => SortTitle,
        "file" => ResultFile,
        "pages" => Pages,
        "size" => Size,
        "added" => ResultAdded,
        "release" => SortReleaseDate,
        _ => key,
    };

    // remote servers and imports from them (Pages/Admin/RemoteServers.razor, Components/LibraryViews/RemoteImportView.razor)
    public static string RemoteServersTitle => L("RemoteServersTitle");
    public static string RemoteServersIntro => L("RemoteServersIntro");
    public static string RemoteServersNone => L("RemoteServersNone");
    public static string RemoteServerAdd => L("RemoteServerAdd");
    public static string RemoteServerKomgaHint => L("RemoteServerKomgaHint");
    public static string RemoteServerSync => L("RemoteServerSync");
    public static string RemoteServerSyncHint => L("RemoteServerSyncHint");
    public static string RemoteServerSaved => L("RemoteServerSaved");
    public static string RemoteServerDelete => L("RemoteServerDelete");
    public static string RemoteServerUsedFor => L("RemoteServerUsedFor");
    public static string SyncRemoteServersLink => L("SyncRemoteServersLink");
    public static string RemoteImportTitle => L("RemoteImportTitle");
    public static string RemoteImportIntro => L("RemoteImportIntro");
    public static string RemoteImportNoServers => L("RemoteImportNoServers");
    public static string RemoteImportNoTargets => L("RemoteImportNoTargets");
    public static string RemoteImportRemoteLibrary => L("RemoteImportRemoteLibrary");
    public static string RemoteImportAllLibraries => L("RemoteImportAllLibraries");
    public static string RemoteImportSearch => L("RemoteImportSearch");
    public static string RemoteImportSearchPlaceholder => L("RemoteImportSearchPlaceholder");
    public static string RemoteImportSearchButton => L("RemoteImportSearchButton");
    public static string RemoteImportNoSeries => L("RemoteImportNoSeries");
    public static string RemoteImportBackToSeries => L("RemoteImportBackToSeries");
    public static string RemoteImportNoBooks => L("RemoteImportNoBooks");
    public static string RemoteImportSelectMissing => L("RemoteImportSelectMissing");
    public static string RemoteImportSelectNone => L("RemoteImportSelectNone");
    public static string RemoteImportCover => L("RemoteImportCover");
    public static string RemoteImportHere => L("RemoteImportHere");
    public static string RemoteImportPick(int n) => n == 1 ? L("RemoteImportPick_1") : F("RemoteImportPick_2", N(n));
    public static string RemoteImportDownloads => L("RemoteImportDownloads");
    public static string RemoteImportState => L("RemoteImportState");
    public static string RemoteImportDownloadedTo(string path) => F("RemoteImportDownloadedTo", path);
    public static string RemoteImportRetry => L("RemoteImportRetry");
    public static string RemoteImportRemove => L("RemoteImportRemove");
    public static string RemoteImportUnreachable(string message) => F("RemoteImportUnreachable", message);
    public static string RemoteImportQueued(int n) => n switch
    {
        0 => L("RemoteImportQueued_0"),
        1 => L("RemoteImportQueued_1"),
        _ => F("RemoteImportQueued_2", N(n)),
    };
    /// <summary>What became of a remote book here; a picked one by how far its download got</summary>
    public static string RemoteBookStatus(string status, string? importState) => status switch
    {
        RemoteBookStatuses.InLibrary => L("RemoteBookStatus_IN_LIBRARY"),
        RemoteBookStatuses.SameName => L("RemoteBookStatus_SAME_NAME"),
        RemoteBookStatuses.Picked when importState is not null => RemoteImportStateName(importState),
        _ => L("RemoteBookStatus_NEW"),
    };
    public static string RemoteImportStateName(string state) => state switch
    {
        RemoteImportStates.Queued => L("RemoteImportState_QUEUED"),
        RemoteImportStates.Downloading => L("RemoteImportState_DOWNLOADING"),
        RemoteImportStates.Downloaded => L("RemoteImportState_DOWNLOADED"),
        _ => L("RemoteImportState_FAILED"),
    };

    // syncing from other servers (SyncView.razor, Pages/Admin/Sync*.razor)
    public static string Sync => L("Sync");
    public static string SyncTitle => L("SyncTitle");
    public static string SyncIntro => L("SyncIntro");
    public static string SyncAddServer => L("SyncAddServer");
    public static string SyncNoRemotes => L("SyncNoRemotes");
    public static string SyncRemoteName => L("SyncRemoteName");
    public static string SyncRemoteNameHint => L("SyncRemoteNameHint");
    public static string SyncKind => L("SyncKind");
    public static string SyncKindKomga => L("SyncKindKomga");
    public static string SyncKindStripWolf => L("SyncKindStripWolf");
    public static string SyncKindKomgaHint => L("SyncKindKomgaHint");
    public static string SyncKindStripWolfHint => L("SyncKindStripWolfHint");
    public static string SyncKindName(string kind) => kind == RemoteKinds.Komga ? SyncKindKomga : SyncKindStripWolf;
    public static string SyncUrl => L("SyncUrl");
    public static string SyncUrlHint => L("SyncUrlHint");
    public static string SyncApiKey => L("SyncApiKey");
    public static string SyncApiKeyHint => L("SyncApiKeyHint");

    /// <summary>The text of a link to a page where a key is made</summary>
    public static string KeyPage(KeyPage page) => page switch
    {
        Logic.KeyPage.GoogleBooksApi => L("KeyPage_GoogleBooksApi"),
        Logic.KeyPage.GoogleCredentials => L("KeyPage_GoogleCredentials"),
        Logic.KeyPage.MetronSignUp => L("KeyPage_MetronSignUp"),
        Logic.KeyPage.MetronTokens => L("KeyPage_MetronTokens"),
        Logic.KeyPage.GcdRegister => L("KeyPage_GcdRegister"),
        _ => L("KeyPage_RemoteApiKeys"),
    };
    public static string SyncApiKeyKeep(string hint) => hint.Length > 0 ? F("SyncApiKeyKeep_1", hint) : L("SyncApiKeyKeep_2");
    public static string SyncTargetLibrary => L("SyncTargetLibrary");
    public static string SyncTargetLibraryHint => L("SyncTargetLibraryHint");
    public static string SyncMapping => L("SyncMapping");
    public static string SyncMappingHint => L("SyncMappingHint");
    public static string SyncMappingTestFirst => L("SyncMappingTestFirst");
    public static string SyncDontSync => L("SyncDontSync");
    public static string SyncNewLibraries => L("SyncNewLibraries");
    public static string SyncNewLibrariesSkip => L("SyncNewLibrariesSkip");
    public static string SyncNewLibrariesInto(string library) => F("SyncNewLibrariesInto_1", library);
    public static string SyncNewLibrariesHint => L("SyncNewLibrariesHint");
    public static string SyncNewLibrary => L("SyncNewLibrary");
    public static string SyncSuggested => L("SyncSuggested");
    public static string SyncPlacementOptions => L("SyncPlacementOptions");
    public static string SyncKeepInTarget => L("SyncKeepInTarget");
    public static string SyncKeepInTargetHint => L("SyncKeepInTargetHint");
    public static string SyncReviewAll => L("SyncReviewAll");
    public static string SyncReviewAllHint => L("SyncReviewAllHint");
    public static string SyncLabels => L("SyncLabels");
    public static string SyncSkipLabels => L("SyncSkipLabels");
    public static string SyncSkipLabelsHint => L("SyncSkipLabelsHint");
    public static string SyncTagLabel => L("SyncTagLabel");
    public static string SyncTagLabelHint => L("SyncTagLabelHint");
    public static string SyncMappedTo(SyncRemoteDto remote, Func<string, string> libraryName)
    {
        var mapped = (remote.Libraries ?? []).Where(map => map.LocalLibraryId is not null).Select(map => libraryName(map.LocalLibraryId!)).Distinct().ToList();
        return mapped.Count == 0 ? (remote.LibraryId is { } fallback ? libraryName(fallback) : L("SyncMappedTo_1")) : string.Join(", ", mapped);
    }
    public static string SyncWaiting(int series) => series == 1 ? L("SyncWaiting_1") : F("SyncWaiting_2", series.ToString(CultureInfo.InvariantCulture));
    public static string SyncNewOnRemote(IReadOnlyList<string> names) => names.Count == 1 ? F("SyncNewOnRemote_1", names[0]) : F("SyncNewOnRemote_2", string.Join(", ", names));
    public static string SyncReviewTitle => L("SyncReviewTitle");
    public static string SyncReviewHint => L("SyncReviewHint");
    public static string SyncReviewEmpty => L("SyncReviewEmpty");
    public static string SyncReviewReason(string reason) => reason switch
    {
        SyncReviewReasons.OtherLibrary => L("SyncReviewReason_OtherLibrary"),
        SyncReviewReasons.Several => L("SyncReviewReason_Several"),
        _ => L("SyncReviewReason_Other"),
    };
    public static string SyncApprove => L("SyncApprove");
    public static string SyncApproveAll => L("SyncApproveAll");
    public static string SyncIgnore => L("SyncIgnore");
    public static string SyncJoin(string title, string library) => F("SyncJoin_1", title, library);
    public static string SyncNewSeriesIn(string library) => F("SyncNewSeriesIn_1", library);
    public static string SyncDecided => L("SyncDecided");
    public static string SyncPlacements => L("SyncPlacements");
    public static string SyncPlacementsHint => L("SyncPlacementsHint");
    public static string SyncPlacementsEmpty => L("SyncPlacementsEmpty");
    public static string SyncForget => L("SyncForget");
    public static string SyncChosen => L("SyncChosen");
    public static string SyncAutomatic => L("SyncAutomatic");
    public static string SyncWaitingCount => L("SyncWaitingCount");
    public static string SyncNoTargetLibrary => L("SyncNoTargetLibrary");
    public static string SyncSchedule => L("SyncSchedule");
    public static string SyncScheduleName(int hours) => hours switch
    {
        0 => L("SyncScheduleName_0"),
        1 => L("SyncScheduleName_1"),
        6 => L("SyncScheduleName_6"),
        12 => L("SyncScheduleName_12"),
        24 => L("SyncScheduleName_24"),
        168 => L("SyncScheduleName_168"),
        _ => F("SyncScheduleName_Other", hours.ToString(CultureInfo.InvariantCulture)),
    };
    public static string SyncTest => L("SyncTest");
    public static string SyncTestOk(int libraries) => libraries == 1 ? L("SyncTestOk_1") : F("SyncTestOk_2", libraries.ToString(CultureInfo.InvariantCulture));
    public static string SyncTestOkNone => L("SyncTestOkNone");
    public static string SyncError(string? code, string? message) => code switch
    {
        "UNREACHABLE" => L("SyncError_UNREACHABLE") + message,
        "UNAUTHORIZED" => L("SyncError_UNAUTHORIZED"),
        "FORBIDDEN" => L("SyncError_FORBIDDEN"),
        "NOT_STRIPWOLF" => L("SyncError_NOT_STRIPWOLF"),
        "IS_STRIPWOLF" => L("SyncError_IS_STRIPWOLF"),
        _ => message ?? L("SyncError_1"),
    };
    public static string SyncNow => L("SyncNow");
    public static string SyncCheckOnly => L("SyncCheckOnly");
    public static string SyncCheckOnlyHint => L("SyncCheckOnlyHint");
    public static string SyncCancel => L("SyncCancel");
    public static string SyncStarted(string name) => F("SyncStarted_1", name);
    public static string SyncCheckStarted(string name) => F("SyncCheckStarted_1", name);
    public static string SyncStopped => L("SyncStopped");
    public static string SyncLastRun => L("SyncLastRun");
    public static string SyncNextRun => L("SyncNextRun");
    public static string SyncNever => L("SyncNever");
    public static string SyncRunState(string state) => state switch
    {
        SyncRunStates.Queued => L("SyncRunState_Queued"),
        SyncRunStates.Running => L("SyncRunState_Running"),
        SyncRunStates.Done => L("SyncRunState_Done"),
        SyncRunStates.Partial => L("SyncRunState_Partial"),
        SyncRunStates.Failed => L("SyncRunState_Failed"),
        SyncRunStates.Cancelled => L("SyncRunState_Cancelled"),
        _ => state,
    };
    public static string SyncRunSummary(SyncRunDto run) => (run.DryRun
        ? F("SyncRunSummary_ToCopy", BookCount(run.BooksMissing - run.BooksWaiting), BookCount(run.BooksPresent), BookCount(run.BooksExcluded))
        : F("SyncRunSummary_Copied", BookCount(run.BooksCopied), Bytes(run.BytesCopied))
          + (run.BooksFailed > 0 ? F("SyncRunSummary_1", run.BooksFailed.ToString(CultureInfo.InvariantCulture)) : "")
          + F("SyncRunSummary_Present", BookCount(run.BooksPresent))
          + (run.BooksExcluded > 0 ? F("SyncRunSummary_Excluded", BookCount(run.BooksExcluded)) : ""))
        + (run.BooksWaiting > 0 ? F("SyncRunSummary_Waiting", BookCount(run.BooksWaiting)) : "");
    public static string SyncRunProgress(SyncRunDto run) => run.State == SyncRunStates.Queued
        ? run.WaitingFor switch
        {
            SyncWaitReasons.LocalWork => L("SyncRunProgress_LocalWork"),
            SyncWaitReasons.Paused => L("SyncRunProgress_Paused"),
            _ => L("SyncRunProgress_1"),
        }
        : run.BooksMissing == 0 && run.Current is null
            ? F("SyncRunProgress_Comparing", BookCount(run.BooksSeen))
            : F("SyncRunProgress_Copying", run.BooksCopied.ToString(CultureInfo.InvariantCulture), BookCount(run.BooksMissing), Bytes(run.BytesCopied), Bytes(run.BytesMissing));
    private static string BookCount(int n) => n == 1 ? L("BookCount_1") : F("BookCount_2", n.ToString(CultureInfo.InvariantCulture));
    public static string SyncCheckRun => L("SyncCheckRun");
    public static string SyncTriggerScheduled => L("SyncTriggerScheduled");
    public static string SyncTriggerManual => L("SyncTriggerManual");
    public static string SyncReports => L("SyncReports");
    public static string SyncReportsHint => L("SyncReportsHint");
    public static string SyncNoReports => L("SyncNoReports");
    public static string SyncStartedAt => L("SyncStartedAt");
    public static string SyncServer => L("SyncServer");
    public static string SyncResult => L("SyncResult");
    public static string SyncTook => L("SyncTook");
    public static string SyncSettings => L("SyncSettings");
    public static string SyncDownloadLimit => L("SyncDownloadLimit");
    public static string SyncDownloadLimitHint => L("SyncDownloadLimitHint");
    public static string SyncUploadLimit => L("SyncUploadLimit");
    public static string SyncUploadLimitHint => L("SyncUploadLimitHint");
    public static string SyncShared => L("SyncShared");
    public static string SyncSharedHint => L("SyncSharedHint");
    public static string SyncSettingsSaved => L("SyncSettingsSaved");
    public static string SyncSeriesExclusions => L("SyncSeriesExclusions");
    public static string SyncSeriesExclusionsHint => L("SyncSeriesExclusionsHint");
    public static string SyncNoExclusions => L("SyncNoExclusions");
    public static string SyncFindSeries => L("SyncFindSeries");
    public static string SyncExclude => L("SyncExclude");
    public static string SyncInclude => L("SyncInclude");
    public static string SyncExcluded => L("SyncExcluded");
    public static string SyncRemoteLoadFailed => L("SyncRemoteLoadFailed");
    public static string SyncBack => L("SyncBack");
    public static string SyncRunTitle => L("SyncRunTitle");
    public static string SyncRunBooks => L("SyncRunBooks");
    public static string SyncRunBooksHint => L("SyncRunBooksHint");
    public static string SyncRunNoBooks => L("SyncRunNoBooks");
    public static string SyncBookResult(string result) => result switch
    {
        SyncBookResults.Copied => L("SyncBookResult_Copied"),
        SyncBookResults.Missing => L("SyncBookResult_Missing"),
        SyncBookResults.SameName => L("RemoteBookStatus_SAME_NAME"),
        SyncBookResults.Failed => L("SyncBookResult_Failed"),
        _ => result,
    };
    public static string SyncSeen => L("SyncSeen");
    public static string SyncPresent => L("SyncPresent");
    public static string SyncExcludedCount => L("SyncExcludedCount");
    public static string SyncMissing => L("SyncMissing");
    public static string SyncCopied => L("SyncCopied");
    public static string SyncFailed => L("SyncFailed");
    public static string SyncRemoteDeleted => L("SyncRemoteDeleted");
    public static string SyncSaved => L("SyncSaved");
    public static string SyncDeleteRemote => L("SyncDeleteRemote");
    public static string SyncDownloading(string name, long bytes, long size) => F("SyncDownloading_1", name, Bytes(bytes), Bytes(size));
    public static string SyncExclusionCount(int n) => n == 0 ? L("SyncExclusionCount_1") : n == 1 ? L("SyncExclusionCount_2") : F("SyncExclusionCount_3", n.ToString(CultureInfo.InvariantCulture));

    // server settings (admin page /admin/settings)
    public static string SettingsIntro => L("SettingsIntro");
    public static string SettingsRestartNeeded => L("SettingsRestartNeeded");
    public static string SettingsSave => L("SettingsSave");
    public static string SettingsSaved => L("SettingsSaved");
    public static string SettingsNoChanges => L("SettingsNoChanges");
    public static string SettingsReset => L("SettingsReset");
    public static string SettingsWasReset => L("SettingsWasReset");
    public static string SettingsAfterRestart => L("SettingsAfterRestart");
    public static string SettingsAfterRestartHint => L("SettingsAfterRestartHint");
    public static string SettingsSourceDefault => L("SettingsSourceDefault");
    public static string SettingsSourceContainer => L("SettingsSourceContainer");
    public static string SettingsSourceOverride => L("SettingsSourceOverride");
    public static string SettingsSecretSet => L("SettingsSecretSet");
    public static string SettingsSecretUnset => L("SettingsSecretUnset");
    public static string SettingsSecretClear => L("SettingsSecretClear");
    public static string SettingsTimeFrom => L("SettingsTimeFrom");
    public static string SettingsTimeTo => L("SettingsTimeTo");
    public static string SettingsServerTime(string time, string zone) => F("SettingsServerTime_2", time, zone);
    public static string SettingsContainerValue(string value) => F("SettingsContainerValue", OrNone(value));
    public static string SettingsRunning(string running, string saved) => F("SettingsRunning", OrNone(running), OrNone(saved));
    private static string OrNone(string value) => value.Length == 0 ? L("SettingsNone") : value;
    // access attempts (administration)
    // helpers (administration, docs/helpers.md)
    public static string Helpers => L("Helpers");
    public static string HelpersIntro => L("HelpersIntro");
    public static string HelperAdd => L("HelperAdd");
    public static string HelperDownloads => L("HelperDownloads");
    public static string HelperStepStart => L("HelperStepStart");
    public static string HelperStepAnswer => L("HelperStepAnswer");
    public static string HelperMakeCode => L("HelperMakeCode");
    public static string HelperServerAddress => L("HelperServerAddress");
    public static string HelpersNone => L("HelpersNone");
    public static string HelperName => L("HelperName");
    public static string HelperState => L("HelperState");
    public static string HelperWork => L("HelperWork");
    public static string HelperNeverSeen => L("HelperNeverSeen");
    public static string HelperRestSetting => L("HelperRestSetting");
    public static string HelperStepDownload(string version) => F("HelperStepDownload", version);
    public static string HelperPaired(string name) => F("HelperPaired", name);
    public static string HelperStateName(string state) => state switch
    {
        "WORKING" => L("HelperState_WORKING"),
        "WAITING" => L("HelperState_WAITING"),
        "OTHER_VERSION" => L("HelperState_OTHER_VERSION"),
        _ => L("HelperState_AWAY"),
    };
    public static string HelperOtherVersionHint(string? helper, string server, string? outdated) =>
        F("HelperOtherVersionHint", helper ?? "?", server, outdated == "SERVER" ? L("HelperUpdateServer") : L("HelperUpdateHelper"));
    public static string HelperHolding(int n) => n == 1 ? F("HelperHolding_1", n) : F("HelperHolding_2", n);
    public static string HelperSpeed(double perMinute) => F("HelperSpeed", perMinute.ToString(perMinute < 10 ? "0.#" : "0", CultureInfo.CurrentCulture));
    public static string HelperBooks(long n) => n == 1 ? F("HelperBooks_1", N(n)) : F("HelperBooks_2", N(n));
    public static string HelperCodes(long n) => F("HelperCodes", N(n));
    public static string HelperPairedOn(System.DateTime date) => F("HelperPairedOn", DateAndTime(date));
    public static string HelperLastSeen(System.DateTime date) => F("HelperLastSeen", DateAndTime(date));
    public static string HelperRemoveConfirm(string name) => F("HelperRemoveConfirm", name);
    public static string SetupChoice => L("SetupChoice");
    public static string SetupNewServer => L("SetupNewServer");
    public static string SetupNewServerHint => L("SetupNewServerHint");
    public static string HelpAnotherServer => L("HelpAnotherServer");
    public static string HelpAnotherServerHint => L("HelpAnotherServerHint");
    public static string HelperPairIntro => L("HelperPairIntro");
    public static string HelperServer => L("HelperServer");
    public static string HelperCode => L("HelperCode");
    public static string HelperCodeHint => L("HelperCodeHint");
    public static string HelperOwnName => L("HelperOwnName");
    public static string HelperConnect => L("HelperConnect");
    public static string HelperBeServer => L("HelperBeServer");
    public static string HelperNotRunning => L("HelperNotRunning");
    public static string HelperPace => L("HelperPace");
    public static string HelperPagesRead => L("HelperPagesRead");
    public static string HelperFromFolders => L("HelperFromFolders");
    public static string HelperTime => L("HelperTime");
    public static string HelperToDo => L("HelperToDo");
    public static string HelperNothingLeft => L("HelperNothingLeft");
    public static string HelperRightNow => L("HelperRightNow");
    public static string HelperPagesPerMinute => L("HelperPagesPerMinute");
    public static string HelperMegabytes(double megabytes) => F("HelperMegabytes", N((long)System.Math.Round(megabytes)));
    public static string HelperRate(double bytesPerSecond) => F("HelperRate", (bytesPerSecond / 1024 / 1024).ToString("0.0", CultureInfo.CurrentCulture));
    public static string HelperGraphEnd => L("HelperGraphEnd");
    public static string HelperGraphStart(int minutes) => F("HelperGraphStart", minutes);
    public static string HelperTextsLeft(int n) => F("HelperTextsLeft", N(n));
    public static string HelperTimeLeft(double seconds) => F("HelperTimeLeft", Duration(seconds));
    public static string HelperSeconds(double seconds) => F("HelperSeconds", seconds.ToString("0", CultureInfo.CurrentCulture));
    public static string HelperMinute(Contracts.Admin.HelperMinuteDto minute) => F("HelperMinute", LocalTime.ToLocal(minute.Start).ToString("HH:mm", CultureInfo.InvariantCulture),
        HelperMegabytes(Logic.HelperView.Megabytes(minute)), HelperBooks(minute.Books), HelperCodes(minute.Codes));
    public static string HelperStep(string step) => step switch
    {
        "READING" => L("HelperStep_READING"),
        "BARCODE" => L("HelperStep_BARCODE"),
        "TEXT" => L("HelperStep_TEXT"),
        _ => L("HelperStep_IDLE"),
    };
    public static string HelperLast => L("HelperLast");
    public static string HelperNoCode => L("HelperNoCode");
    public static string HelperThroughServer(string bytes) => F("HelperThroughServer", bytes);
    public static string HelperReadingShare(double share) => F("HelperReadingShare", Percent(Math.Round(100 * share)));
    public static string HelperSearchingShare(double share) => F("HelperSearchingShare", Percent(100 - Math.Round(100 * share)));
    public static string HelperFolders => L("HelperFolders");
    public static string HelperFoldersIntro => L("HelperFoldersIntro");
    public static string HelperFolderPlaceholder => L("HelperFolderPlaceholder");
    public static string HelperFolderMissing => L("HelperFolderMissing");
    public static string HelperFolderOther => L("HelperFolderOther");
    public static string HelperNoFolders => L("HelperNoFolders");
    public static string HelperStart => L("HelperStart");
    public static string HelperLeave => L("HelperLeave");
    public static string HelperLeaveConfirm => L("HelperLeaveConfirm");
    public static string HelperOf(string server) => F("HelperOf", server);
    public static string HelperLeft(long n) => F("HelperLeft", N(n));
    public static string HelperFolderOnServer(string path) => F("HelperFolderOnServer", path);
    public static string HelperVersionDiffers(string helper, string server, string? outdated) =>
        F("HelperVersionDiffers", helper, server, outdated == "SERVER" ? L("HelperModeUpdateServer") : L("HelperModeUpdateHelper"));
    public static string HelperPhase(string? phase) => phase switch
    {
        "WORKING" => L("HelperState_WORKING"),
        "WAITING" => L("HelperState_WAITING"),
        "OTHER_VERSION" => L("HelperState_OTHER_VERSION"),
        "UNREACHABLE" => L("HelperPhase_UNREACHABLE"),
        "PAUSED" => L("HelperPhase_PAUSED"),
        "SERVER_PAUSED" => L("HelperPhase_SERVER_PAUSED"),
        "SERVER_CONVERTING" => L("HelperPhase_SERVER_CONVERTING"),
        _ => L("HelperPhase_CONNECTING"),
    };
    public static string HelperServerPausedHint => L("HelperServerPausedHint");
    public static string HelperServerConvertingHint => L("HelperServerConvertingHint");
    public static string HelperProblem(string problem) => problem switch
    {
        "ADDRESS" => L("HelperProblem_ADDRESS"),
        "CODE" => L("HelperProblem_CODE"),
        "TOO_OLD" => L("HelperProblem_TOO_OLD"),
        "REMOVED" => L("HelperProblem_REMOVED"),
        _ => L("HelperProblem_UNREACHABLE"),
    };
    public static string HelperSpeedChoice(string speed) => speed switch
    {
        "QUIET" => L("SettingChoice_IdentificationSpeed_QUIET"),
        "FAST" => L("SettingChoice_IdentificationSpeed_FAST"),
        _ => L("SettingChoice_IdentificationSpeed_BALANCED"),
    };

    public static string AccessAttempts => L("AccessAttempts");
    public static string AccessIntro => L("AccessIntro");
    public static string AccessOff => L("AccessOff");
    public static string AccessDays => L("AccessDays");
    public static string AccessLastDays(int days) => days == 1 ? L("AccessLastDays_1") : F("AccessLastDays_2", days);
    public static string AccessFilter => L("AccessFilter");
    public static string AccessAllAddresses => L("AccessAllAddresses");
    public static string AccessStrangers => L("AccessStrangers");
    public static string AccessNone => L("AccessNone");
    public static string AccessAddress => L("AccessAddress");
    public static string AccessRequests => L("AccessRequests");
    public static string AccessTried => L("AccessTried");
    public static string AccessNetwork(string network) => network switch
    {
        "LOOPBACK" => L("AccessNetwork_LOOPBACK"),
        "DOCKER" => L("AccessNetwork_DOCKER"),
        "LOCAL" => L("AccessNetwork_LOCAL"),
        "SHARED" => L("AccessNetwork_SHARED"),
        "INTERNET" => L("AccessNetwork_INTERNET"),
        _ => network,
    };
    public static string AccessNetworkHint(string network) => network switch
    {
        "LOOPBACK" => L("AccessNetworkHint_LOOPBACK"),
        "DOCKER" => L("AccessNetworkHint_DOCKER"),
        "LOCAL" => L("AccessNetworkHint_LOCAL"),
        "SHARED" => L("AccessNetworkHint_SHARED"),
        "INTERNET" => L("AccessNetworkHint_INTERNET"),
        _ => "",
    };
    public static string AccessSignedIn => L("AccessSignedIn");
    public static string AccessSignedInHint => L("AccessSignedInHint");
    public static string AccessBlocked(int seconds) => F("AccessBlocked_1", Duration(seconds));
    public static string AccessRequestCount(long requests, long visits) =>
        (requests == 1 ? F("AccessRequestCount_1", N(requests)) : F("AccessRequestCount_2", N(requests)))
        + " · " + (visits == 1 ? F("AccessVisits_1", N(visits)) : F("AccessVisits_2", N(visits)));
    public static string AccessEvery(double seconds) => F("AccessEvery_1", Duration(seconds));
    public static string AccessFailedSignIns(long n, string? account) =>
        (n == 1 ? F("AccessFailedSignIns_1", N(n)) : F("AccessFailedSignIns_2", N(n))) + (account is null ? "" : " · " + F("AccessAccount_1", account));
    public static string AccessDeniedAndMissing(long denied, long notFound) => F("AccessDeniedAndMissing_1", N(denied), N(notFound));
    public static string AccessSeen(System.DateTime first, System.DateTime last, int days) =>
        days == 1 ? F("AccessSeen_1", DateAndTime(first), DateAndTime(last), days) : F("AccessSeen_2", DateAndTime(first), DateAndTime(last), days);
    public static string AccessMorePaths(int n) => F("AccessMorePaths_1", n);
    public static string AccessUnlisted(long n) => F("AccessUnlisted_1", N(n));
    public static string AccessForget => L("AccessForget");
    public static string AccessKept(int days) => F("AccessKept_1", days);
    public static string AccessClear => L("AccessClear");
    public static string AccessClearConfirm => L("AccessClearConfirm");
    public static string AccessCleared => L("AccessCleared");

    // backups (administration, docs/backup.md)
    public static string Backups => L("Backups");
    public static string BackupNeedsAttention => L("BackupNeedsAttention");
    public static string DatabaseDamagedBanner => L("DatabaseDamagedBanner");
    public static string BackupRestarting(System.DateTime created) => F("BackupRestarting", DateAndTime(created));
    public static string BackupNow => L("BackupNow");
    public static string BackupCheck => L("BackupCheck");
    public static string BackupIntro => L("BackupIntro");
    public static string BackupDamaged(System.DateTime since) => F("BackupDamaged", DateAndTime(since));
    public static string BackupDamagedHelp => L("BackupDamagedHelp");
    public static string BackupCheckFailed(System.DateTime time) => F("BackupCheckFailed", DateAndTime(time));
    public static string BackupCheckOk(System.DateTime time) => F("BackupCheckOk", DateAndTime(time));
    public static string BackupFailed(System.DateTime time, string error) => F("BackupFailed", DateAndTime(time), error);
    public static string BackupSameDisk => L("BackupSameDisk");
    public static string BackupOff => L("BackupOff");
    public static string BackupRestoredFrom(System.DateTime created, System.DateTime restored) => F("BackupRestoredFrom", DateAndTime(created), DateAndTime(restored));
    public static string BackupLastGood => L("BackupLastGood");
    public static string BackupNone => L("BackupNone");
    public static string BackupSchedule => L("BackupSchedule");
    public static string BackupEvery(int hours) => hours == 1 ? L("BackupEvery_1") : F("BackupEvery_2", hours);
    public static string BackupScheduleOff => L("BackupScheduleOff");
    public static string BackupKept => L("BackupKept");
    public static string BackupKeptCount(int count, string size) => count == 1 ? F("BackupKeptCount_1", size) : F("BackupKeptCount_2", N(count), size);
    public static string BackupFree => L("BackupFree");
    public static string BackupFolder => L("BackupFolder");
    public static string BackupRunning(string reason) => F("BackupRunning", reason);
    public static string BackupNoneYet => L("BackupNoneYet");
    public static string BackupTaken => L("BackupTaken");
    public static string BackupContents => L("BackupContents");
    public static string BackupSize => L("BackupSize");
    public static string BackupReason(string reason) => reason switch
    {
        "scheduled" => L("BackupReason_scheduled"),
        "manual" => L("BackupReason_manual"),
        "upgrade" => L("BackupReason_upgrade"),
        "before-delete" => L("BackupReason_before_delete"),
        "before-restore" => L("BackupReason_before_restore"),
        "uploaded" => L("BackupReason_uploaded"),
        _ => reason,
    };
    public static string BackupSuspicious => L("BackupSuspicious");
    public static string BackupSuspiciousHint => L("BackupSuspiciousHint");
    public static string BackupProtected => L("BackupProtected");
    public static string BackupProtectedHint => L("BackupProtectedHint");
    public static string BackupCounts(long books, long series, long users, long progress) => F("BackupCounts", N(books), N(series), N(users), N(progress));
    public static string BackupUnreadable => L("BackupUnreadable");
    public static string BackupNotRestorable => L("BackupNotRestorable");
    public static string BackupRestore => L("BackupRestore");
    public static string BackupRestoreTitle => L("BackupRestoreTitle");
    public static string BackupRestoreConfirm(System.DateTime created) => F("BackupRestoreConfirm", DateAndTime(created));
    public static string BackupDeleteConfirm(System.DateTime created) => F("BackupDeleteConfirm", DateAndTime(created));
    public static string BackupUpload => L("BackupUpload");
    public static string BackupUploadHint => L("BackupUploadHint");
    public static string BackupUploadButton => L("BackupUploadButton");
    public static string BackupUploaded => L("BackupUploaded");
    public static string BackupUploadFailed(string error) => F("BackupUploadFailed", error);
    public static string BackupStarted => L("BackupStarted");
    public static string BackupDocs => L("BackupDocs");
    public static string IdentificationFile => L("IdentificationFile");
    public static string IdentificationFileIntro => L("IdentificationFileIntro");
    public static string IdentificationFileDownload => L("IdentificationFileDownload");
    public static string IdentificationFileUploadHint => L("IdentificationFileUploadHint");
    public static string IdentificationFileUpload => L("IdentificationFileUpload");
    public static string IdentificationFileUploaded => L("IdentificationFileUploaded");
    public static string IdentificationFileUploadFailed(string error) => F("IdentificationFileUploadFailed", error);
    public static string IdentificationFileStored(int files, int books, System.DateTime? lastUpload) =>
        F("IdentificationFileStored", N(files), N(books), lastUpload is { } time ? DateAndTime(time) : "");
    public static string IdentificationFileForget => L("IdentificationFileForget");
    public static string IdentificationFileForgetConfirm => L("IdentificationFileForgetConfirm");

    // updates (docs/install.md, "Updating")
    public static string UpdateTitle => L("UpdateTitle");
    public static string UpdateCheckNow => L("UpdateCheckNow");
    public static string UpdateAvailable(string version) => F("UpdateAvailable", version);
    public static string UpdateUpToDate(string newest) => F("UpdateUpToDate", newest);
    public static string UpdateNoneFound => L("UpdateNoneFound");
    public static string UpdateNotChecked => L("UpdateNotChecked");
    public static string UpdateLastCheck(System.DateTimeOffset at) => F("UpdateLastCheck", DateAndTime(at.UtcDateTime));
    public static string UpdateCheckFailed(string problem) => F("UpdateCheckFailed", problem);
    public static string UpdateChecksOn => L("UpdateChecksOn");
    public static string UpdateChecksOff => L("UpdateChecksOff");
    public static string UpdatePreReleasesOn => L("UpdatePreReleasesOn");
    public static string UpdateStableOnly => L("UpdateStableOnly");
    public static string UpdatePreRelease => L("UpdatePreRelease");
    public static string UpdateInstall(string version) => F("UpdateInstall", version);
    public static string UpdateInstallTitle => L("UpdateInstallTitle");
    public static string UpdateInstallConfirm(string version, string current) => F("UpdateInstallConfirm", version, current);
    public static string UpdateDownloading(string version, long bytes, long total) => F("UpdateDownloading", version, Bytes(bytes), Bytes(total));
    public static string UpdatePreparing(string version) => F("UpdatePreparing", version);
    public static string UpdateRestarting(string version) => F("UpdateRestarting", version);
    public static string UpdateFailed(string version, string problem) => F("UpdateFailed", version, problem);
    public static string UpdateLastUpdate(string from, string to, System.DateTimeOffset at) => F("UpdateLastUpdate", from, to, DateAndTime(at.UtcDateTime));
    public static string UpdateLastUpdateFailed(string from, string to, System.DateTimeOffset at, string problem) =>
        F("UpdateLastUpdateFailed", from, to, DateAndTime(at.UtcDateTime), problem);
    public static string UpdateNewer => L("UpdateNewer");
    public static string UpdateOnGitHub => L("UpdateOnGitHub");

    /// <summary>Why the server cannot update itself (the problem codes of <c>GET admin/server/update</c>)</summary>
    public static string UpdateHint(string? problem, string? folder) => problem switch
    {
        "CONTAINER" => L("UpdateHintContainer"),
        "READ_ONLY" => F("UpdateHintReadOnly", folder ?? ""),
        "NOT_A_RELEASE" => L("UpdateHintNotARelease"),
        "DEVELOPMENT" => L("UpdateHintDevelopment"),
        "PLATFORM" => L("UpdateHintPlatform"),
        _ => "",
    };

    public static string SettingsSearch => L("SettingsSearch");
    public static string SettingsNoMatch(string search) => F("SettingsNoMatch", search);
    public static string SettingsUnsaved => L("SettingsUnsaved");
    public static string SettingsUnsavedCount(int n) => n == 1 ? L("SettingsUnsavedCount_1") : F("SettingsUnsavedCount_2", N(n));

    /// <summary>A tab of a library's page (<c>LibraryTabs.OfLibrary</c>)</summary>
    public static string LibraryTab(string tab) => tab switch
    {
        "cleanup" => L("LibraryTab_cleanup"),
        "series" => L("Series"),
        "conversions" => L("Conversions"),
        "import" => Import,
        _ => L("LibraryTab_overview"),
    };

    /// <summary>A view of a library's page or of the Libraries page (<c>LibraryTabs</c>)</summary>
    public static string LibraryView(string view) => view switch
    {
        LibraryTabs.Ignored => IgnoredFiles,
        LibraryTabs.Duplicates => Duplicates,
        LibraryTabs.RepeatedPages => RepeatedPages,
        LibraryTabs.Files => FilesOnDisk,
        LibraryTabs.LooseBooks => LooseBooks,
        LibraryTabs.MissingBooks => MissingBooks,
        LibraryTabs.Conversions => Conversions,
        LibraryTabs.Import => ImportFolder,
        LibraryTabs.RemoteImport => RemoteImportTitle,
        LibraryTabs.Sync => SyncTitle,
        LibraryTabs.RemoteServers => RemoteServersTitle,
        _ => LibraryTab("overview"),
    };

    /// <summary>What the number on a tab of these pages counts</summary>
    public static string WaitingForYou(int n) => n == 1 ? L("WaitingForYou_1") : F("WaitingForYou_2", n);

    /// <summary>A number the way the user writes it (thousands separated)</summary>
    public static string Count(long n) => N(n);

    public static string SettingsTab(string tab) => tab switch
    {
        "scanning" => L("SettingsTab_scanning"),
        "catalogues" => L("SettingsTab_catalogues"),
        "reading" => L("SettingsTab_reading"),
        "accounts" => L("SettingsTab_accounts"),
        "server" => L("SettingsTab_server"),
        "database" => L("SettingsTab_database"),
        _ => tab,
    };

    // database cleanup (Settings > Database and backups)
    public static string DatabaseCleanup => L("DatabaseCleanup");
    public static string DatabaseCleanupIntro => L("DatabaseCleanupIntro");
    public static string DatabaseFileSize => L("DatabaseFileSize");
    public static string DatabaseFree => L("DatabaseFree");
    public static string DatabaseLog => L("DatabaseLog");
    public static string DatabaseLastCleanup => L("DatabaseLastCleanup");
    public static string DatabaseNeverCleaned => L("DatabaseNeverCleaned");
    public static string DatabaseCleanUpNow => L("DatabaseCleanUpNow");
    public static string DatabaseCleaning => L("DatabaseCleaning");
    public static string DatabaseCleanupWaiting => L("DatabaseCleanupWaiting");
    public static string DatabaseCleanupStarted => L("DatabaseCleanupStarted");
    public static string DatabaseCleanupFailed(string at, string error) => F("DatabaseCleanupFailed", at, error);
    public static string DatabaseCleanupChanges(int n) => n == 0 ? L("DatabaseCleanupChanges_0") : n == 1 ? L("DatabaseCleanupChanges_1") : F("DatabaseCleanupChanges_2", N(n));
    public static string DatabaseCleanupShrunk(string at, string before, string after, string changes) => F("DatabaseCleanupShrunk", at, before, after, changes);
    public static string DatabaseCleanupNoDiskSpace(string at, string changes) => F("DatabaseCleanupNoDiskSpace", at, changes);
    public static string DatabaseCleanupNothingFree(string at, string changes) => F("DatabaseCleanupNothingFree", at, changes);

    public static string SettingsEnvironment(string key) => "StripWolf__" + key.Replace(":", "__", StringComparison.Ordinal);

    public static string SettingsGroup(string group) => group switch
    {
        "scanning" => L("SettingsGroup_scanning"),
        "temperature" => L("SettingsGroup_temperature"),
        "conversions" => L("SettingsGroup_conversions"),
        "reading" => L("SettingsGroup_reading"),
        "uploads" => L("SettingsGroup_uploads"),
        "accounts" => L("SettingsGroup_accounts"),
        "apps" => L("SettingsGroup_apps"),
        "memory" => L("SettingsGroup_memory"),
        "isbnLookup" => L("SettingsGroup_isbnLookup"),
        "ocr" => L("SettingsGroup_ocr"),
        "backups" => L("SettingsGroup_backups"),
        "updates" => L("SettingsGroup_updates"),
        _ => group,
    };

    /// <summary>The name of one value of a setting with fixed choices (the value itself when it has no name)</summary>
    public static string SettingChoice(string key, string value) => (key, value) switch
    {
        ("IdentificationSpeed", "QUIET") => L("SettingChoice_IdentificationSpeed_QUIET"),
        ("IdentificationSpeed", "BALANCED") => L("SettingChoice_IdentificationSpeed_BALANCED"),
        ("IdentificationSpeed", "FAST") => L("SettingChoice_IdentificationSpeed_FAST"),
        ("IdentificationSlotSpeed", "QUIET") => L("SettingChoice_IdentificationSpeed_QUIET"),
        ("IdentificationSlotSpeed", "BALANCED") => L("SettingChoice_IdentificationSpeed_BALANCED"),
        ("IdentificationSlotSpeed", "FAST") => L("SettingChoice_IdentificationSpeed_FAST"),
        _ => value,
    };

    public static string SettingLabel(string key) => key switch
    {
        "ScanOnStartup" => L("SettingLabel_ScanOnStartup"),
        "ScanWorkers" => L("SettingLabel_ScanWorkers"),
        "ScanDiskReads" => L("SettingLabel_ScanDiskReads"),
        "ScanReadKilobytes" => L("SettingLabel_ScanReadKilobytes"),
        "IdentificationSpeed" => L("SettingLabel_IdentificationSpeed"),
        "IdentificationSlot" => L("SettingLabel_IdentificationSlot"),
        "IdentificationSlotSpeed" => L("SettingLabel_IdentificationSlotSpeed"),
        "IdentificationReadAhead" => L("SettingLabel_IdentificationReadAhead"),
        "HelpersReplaceServer" => L("SettingLabel_HelpersReplaceServer"),
        "ImageWorkers" => L("SettingLabel_ImageWorkers"),
        "AnalysisTimeoutMinutes" => L("SettingLabel_AnalysisTimeoutMinutes"),
        "InteractiveQuietMilliseconds" => L("SettingLabel_InteractiveQuietMilliseconds"),
        "CpuLimitPercent" => L("SettingLabel_CpuLimitPercent"),
        "HeatGuard" => L("SettingLabel_HeatGuard"),
        "HeatSlowCelsius" => L("SettingLabel_HeatSlowCelsius"),
        "HeatPauseCelsius" => L("SettingLabel_HeatPauseCelsius"),
        "HeatCoolDownCelsius" => L("SettingLabel_HeatCoolDownCelsius"),
        "HeatSensor" => L("SettingLabel_HeatSensor"),
        "ConvertOnScan" => L("SettingLabel_ConvertOnScan"),
        "ConversionReserveBytes" => L("SettingLabel_ConversionReserveBytes"),
        "ConversionQueueMax" => L("SettingLabel_ConversionQueueMax"),
        "ConvertedCacheMaxBytes" => L("SettingLabel_ConvertedCacheMaxBytes"),
        "OpenArchives" => L("SettingLabel_OpenArchives"),
        "ArchiveIdleSeconds" => L("SettingLabel_ArchiveIdleSeconds"),
        "PdfRenderLongEdge" => L("SettingLabel_PdfRenderLongEdge"),
        "PdfJpegQuality" => L("SettingLabel_PdfJpegQuality"),
        "PdfMaxPages" => L("SettingLabel_PdfMaxPages"),
        "PdfRenderTimeoutSeconds" => L("SettingLabel_PdfRenderTimeoutSeconds"),
        "PdfConversionRenderTimeoutSeconds" => L("SettingLabel_PdfConversionRenderTimeoutSeconds"),
        "PageCacheMaxBytes" => L("SettingLabel_PageCacheMaxBytes"),
        "UploadMaxBytes" => L("SettingLabel_UploadMaxBytes"),
        "UploadReserveBytes" => L("SettingLabel_UploadReserveBytes"),
        "UploadSessionsPerUser" => L("SettingLabel_UploadSessionsPerUser"),
        "UploadSessionsTotal" => L("SettingLabel_UploadSessionsTotal"),
        "UploadWorkers" => L("SettingLabel_UploadWorkers"),
        "SessionHours" => L("SettingLabel_SessionHours"),
        "RememberMeDays" => L("SettingLabel_RememberMeDays"),
        "MinPasswordLength" => L("SettingLabel_MinPasswordLength"),
        "AccessLog:Enabled" => L("SettingLabel_AccessLog_Enabled"),
        "AccessLog:RetentionDays" => L("SettingLabel_AccessLog_RetentionDays"),
        "PublicUrl" => L("SettingLabel_PublicUrl"),
        "ServerName" => L("SettingLabel_ServerName"),
        "PairingMinutes" => L("SettingLabel_PairingMinutes"),
        "SetupLinkDays" => L("SettingLabel_SetupLinkDays"),
        "IdleTrimSeconds" => L("SettingLabel_IdleTrimSeconds"),
        "KeepDatabaseCached" => L("SettingLabel_KeepDatabaseCached"),
        "IsbnLookup:Sources" => L("SettingLabel_IsbnLookup_Sources"),
        "IsbnLookup:SourcesByGroup" => L("SettingLabel_IsbnLookup_SourcesByGroup"),
        "IsbnLookup:GoogleBooksApiKey" => L("SettingLabel_IsbnLookup_GoogleBooksApiKey"),
        "IsbnLookup:ContactEmail" => L("SettingLabel_IsbnLookup_ContactEmail"),
        "IsbnLookup:MetronApiToken" => L("SettingLabel_IsbnLookup_MetronApiToken"),
        "IsbnLookup:MetronUsername" => L("SettingLabel_IsbnLookup_MetronUsername"),
        "IsbnLookup:MetronPassword" => L("SettingLabel_IsbnLookup_MetronPassword"),
        "IsbnLookup:GcdUsername" => L("SettingLabel_IsbnLookup_GcdUsername"),
        "IsbnLookup:GcdPassword" => L("SettingLabel_IsbnLookup_GcdPassword"),
        "IsbnLookup:FindIssueLists" => L("SettingLabel_IsbnLookup_FindIssueLists"),
        "IsbnLookup:RequestIntervalMilliseconds" => L("SettingLabel_IsbnLookup_RequestIntervalMilliseconds"),
        "IsbnLookup:TimeoutSeconds" => L("SettingLabel_IsbnLookup_TimeoutSeconds"),
        "IsbnLookup:NotFoundRetryDays" => L("SettingLabel_IsbnLookup_NotFoundRetryDays"),
        "IsbnLookup:FailedRetryHours" => L("SettingLabel_IsbnLookup_FailedRetryHours"),
        "IsbnLookup:TitleMatchIntervalSeconds" => L("SettingLabel_IsbnLookup_TitleMatchIntervalSeconds"),
        "IsbnLookup:TitleMatchRetryDays" => L("SettingLabel_IsbnLookup_TitleMatchRetryDays"),
        "Ocr:MaxTextPages" => L("SettingLabel_Ocr_MaxTextPages"),
        "Ocr:Threads" => L("SettingLabel_Ocr_Threads"),
        "Ocr:DetectionSide" => L("SettingLabel_Ocr_DetectionSide"),
        "Backup:Enabled" => L("SettingLabel_Backup_Enabled"),
        "Update:Check" => L("SettingLabel_Update_Check"),
        "Update:PreReleases" => L("SettingLabel_Update_PreReleases"),
        "Backup:IntervalHours" => L("SettingLabel_Backup_IntervalHours"),
        "Backup:KeepHours" => L("SettingLabel_Backup_KeepHours"),
        "Backup:KeepDays" => L("SettingLabel_Backup_KeepDays"),
        "Backup:KeepWeeks" => L("SettingLabel_Backup_KeepWeeks"),
        "Backup:KeepMonths" => L("SettingLabel_Backup_KeepMonths"),
        "Backup:KeepUpgrades" => L("SettingLabel_Backup_KeepUpgrades"),
        _ => key,
    };

    public static string SettingHint(string key) => key switch
    {
        "ScanWorkers" => L("SettingHint_ScanWorkers"),
        "ScanDiskReads" => L("SettingHint_ScanDiskReads"),
        "ScanReadKilobytes" => L("SettingHint_ScanReadKilobytes"),
        "IdentificationSpeed" => L("SettingHint_IdentificationSpeed"),
        "IdentificationSlot" => L("SettingHint_IdentificationSlot"),
        "IdentificationReadAhead" => L("SettingHint_IdentificationReadAhead"),
        "HelpersReplaceServer" => L("SettingHint_HelpersReplaceServer"),
        "ImageWorkers" => L("SettingHint_ImageWorkers"),
        "AnalysisTimeoutMinutes" => L("SettingHint_AnalysisTimeoutMinutes"),
        "InteractiveQuietMilliseconds" => L("SettingHint_InteractiveQuietMilliseconds"),
        "CpuLimitPercent" => L("SettingHint_CpuLimitPercent"),
        "HeatGuard" => L("SettingHint_HeatGuard"),
        "HeatSlowCelsius" => L("SettingHint_HeatSlowCelsius"),
        "HeatCoolDownCelsius" => L("SettingHint_HeatCoolDownCelsius"),
        "HeatSensor" => L("SettingHint_HeatSensor"),
        "ConvertOnScan" => L("SettingHint_ConvertOnScan"),
        "ConversionReserveBytes" => L("SettingHint_ConversionReserveBytes"),
        "ConversionQueueMax" => L("SettingHint_ConversionQueueMax"),
        "OpenArchives" => L("SettingHint_OpenArchives"),
        "UploadReserveBytes" => L("SettingHint_UploadReserveBytes"),
        "SessionHours" => L("SettingHint_SessionHours"),
        "MinPasswordLength" => L("SettingHint_MinPasswordLength"),
        "SetupLinkDays" => L("SettingHint_SetupLinkDays"),
        "AccessLog:Enabled" => L("SettingHint_AccessLog_Enabled"),
        "AccessLog:RetentionDays" => L("SettingHint_AccessLog_RetentionDays"),
        "PublicUrl" => L("SettingHint_PublicUrl"),
        "IdleTrimSeconds" => L("SettingHint_IdleTrimSeconds"),
        "KeepDatabaseCached" => L("SettingHint_KeepDatabaseCached"),
        "IsbnLookup:Sources" => L("SettingHint_IsbnLookup_Sources"),
        "IsbnLookup:SourcesByGroup" => L("SettingHint_IsbnLookup_SourcesByGroup"),
        "IsbnLookup:GoogleBooksApiKey" => L("SettingHint_IsbnLookup_GoogleBooksApiKey"),
        "IsbnLookup:ContactEmail" => L("SettingHint_IsbnLookup_ContactEmail"),
        "IsbnLookup:MetronApiToken" => L("SettingHint_IsbnLookup_MetronApiToken"),
        "IsbnLookup:MetronUsername" => L("SettingHint_IsbnLookup_MetronUsername"),
        "IsbnLookup:MetronPassword" => L("SettingHint_IsbnLookup_MetronPassword"),
        "IsbnLookup:GcdUsername" => L("SettingHint_IsbnLookup_GcdUsername"),
        "IsbnLookup:GcdPassword" => L("SettingHint_IsbnLookup_GcdPassword"),
        "IsbnLookup:FindIssueLists" => L("SettingHint_IsbnLookup_FindIssueLists"),
        "IsbnLookup:TitleMatchIntervalSeconds" => L("SettingHint_IsbnLookup_TitleMatchIntervalSeconds"),
        "Ocr:Threads" => L("SettingHint_Ocr_Threads"),
        "Ocr:DetectionSide" => L("SettingHint_Ocr_DetectionSide"),
        "Backup:Enabled" => L("SettingHint_Backup_Enabled"),
        "Update:Check" => L("SettingHint_Update_Check"),
        "Update:PreReleases" => L("SettingHint_Update_PreReleases"),
        "Backup:IntervalHours" => L("SettingHint_Backup_IntervalHours"),
        "Backup:KeepHours" => L("SettingHint_Backup_KeepHours"),
        "Backup:KeepUpgrades" => L("SettingHint_Backup_KeepUpgrades"),
        _ => "",
    };

    /// <summary>What the server does while a setting that can be switched off is off</summary>
    public static string SettingOff(string key) => key switch
    {
        "ScanWorkers" => L("SettingOff_ScanWorkers"),
        "ScanDiskReads" => L("SettingOff_ScanDiskReads"),
        "AnalysisTimeoutMinutes" => L("SettingOff_AnalysisTimeoutMinutes"),
        "InteractiveQuietMilliseconds" => L("SettingOff_InteractiveQuietMilliseconds"),
        "CpuLimitPercent" => L("SettingOff_CpuLimitPercent"),
        "HeatSlowCelsius" => L("SettingOff_HeatSlowCelsius"),
        "HeatPauseCelsius" => L("SettingOff_HeatPauseCelsius"),
        "ConversionReserveBytes" => L("SettingOff_ConversionReserveBytes"),
        "ConvertedCacheMaxBytes" => L("SettingOff_ConvertedCacheMaxBytes"),
        "PageCacheMaxBytes" => L("SettingOff_PageCacheMaxBytes"),
        "UploadReserveBytes" => L("SettingOff_UploadReserveBytes"),
        "IdleTrimSeconds" => L("SettingOff_IdleTrimSeconds"),
        "IdentificationSlot" => L("SettingOff_IdentificationSlot"),
        "Backup:KeepHours" => L("SettingOff_Backup_KeepHours"),
        "Backup:KeepDays" => L("SettingOff_Backup_KeepDays"),
        "Backup:KeepWeeks" => L("SettingOff_Backup_KeepWeeks"),
        "Backup:KeepMonths" => L("SettingOff_Backup_KeepMonths"),
        "Backup:KeepUpgrades" => L("SettingOff_Backup_KeepUpgrades"),
        _ => "",
    };

    /// <summary>Why the number of a setting must be within its range</summary>
    public static string SettingWhy(string key) => key switch
    {
        "ScanWorkers" => L("SettingWhy_ScanWorkers"),
        "ScanDiskReads" => L("SettingWhy_ScanDiskReads"),
        "ScanReadKilobytes" => L("SettingWhy_ScanReadKilobytes"),
        "ImageWorkers" => L("SettingWhy_ImageWorkers"),
        "AnalysisTimeoutMinutes" => L("SettingWhy_AnalysisTimeoutMinutes"),
        "InteractiveQuietMilliseconds" => L("SettingWhy_InteractiveQuietMilliseconds"),
        "CpuLimitPercent" => L("SettingWhy_CpuLimitPercent"),
        "HeatSlowCelsius" => L("SettingWhy_HeatSlowCelsius"),
        "HeatPauseCelsius" => L("SettingWhy_HeatPauseCelsius"),
        "HeatCoolDownCelsius" => L("SettingWhy_HeatCoolDownCelsius"),
        "ConversionReserveBytes" => L("SettingWhy_ConversionReserveBytes"),
        "ConversionQueueMax" => L("SettingWhy_ConversionQueueMax"),
        "ConvertedCacheMaxBytes" => L("SettingWhy_ConvertedCacheMaxBytes"),
        "OpenArchives" => L("SettingWhy_OpenArchives"),
        "ArchiveIdleSeconds" => L("SettingWhy_ArchiveIdleSeconds"),
        "PdfRenderLongEdge" => L("SettingWhy_PdfRenderLongEdge"),
        "PdfJpegQuality" => L("SettingWhy_PdfJpegQuality"),
        "PdfMaxPages" => L("SettingWhy_PdfMaxPages"),
        "PdfRenderTimeoutSeconds" => L("SettingWhy_PdfRenderTimeoutSeconds"),
        "PdfConversionRenderTimeoutSeconds" => L("SettingWhy_PdfConversionRenderTimeoutSeconds"),
        "PageCacheMaxBytes" => L("SettingWhy_PageCacheMaxBytes"),
        "UploadMaxBytes" => L("SettingWhy_UploadMaxBytes"),
        "UploadReserveBytes" => L("SettingWhy_UploadReserveBytes"),
        "UploadSessionsPerUser" => L("SettingWhy_UploadSessionsPerUser"),
        "UploadSessionsTotal" => L("SettingWhy_UploadSessionsTotal"),
        "UploadWorkers" => L("SettingWhy_UploadWorkers"),
        "SessionHours" => L("SettingWhy_SessionHours"),
        "RememberMeDays" => L("SettingWhy_RememberMeDays"),
        "MinPasswordLength" => L("SettingWhy_MinPasswordLength"),
        "SetupLinkDays" => L("SettingWhy_SetupLinkDays"),
        "AccessLog:RetentionDays" => L("SettingWhy_AccessLog_RetentionDays"),
        "PairingMinutes" => L("SettingWhy_PairingMinutes"),
        "IdleTrimSeconds" => L("SettingWhy_IdleTrimSeconds"),
        "IsbnLookup:RequestIntervalMilliseconds" => L("SettingWhy_IsbnLookup_RequestIntervalMilliseconds"),
        "IsbnLookup:TimeoutSeconds" => L("SettingWhy_IsbnLookup_TimeoutSeconds"),
        "IsbnLookup:NotFoundRetryDays" => L("SettingWhy_IsbnLookup_NotFoundRetryDays"),
        "IsbnLookup:FailedRetryHours" => L("SettingWhy_IsbnLookup_FailedRetryHours"),
        "IsbnLookup:TitleMatchIntervalSeconds" => L("SettingWhy_IsbnLookup_TitleMatchIntervalSeconds"),
        "IsbnLookup:TitleMatchRetryDays" => L("SettingWhy_IsbnLookup_TitleMatchRetryDays"),
        "Ocr:MaxTextPages" => L("SettingWhy_Ocr_MaxTextPages"),
        "Ocr:Threads" => L("SettingWhy_Ocr_Threads"),
        "Ocr:DetectionSide" => L("SettingWhy_Ocr_DetectionSide"),
        "Backup:IntervalHours" => L("SettingWhy_Backup_IntervalHours"),
        "Backup:KeepHours" => L("SettingWhy_Backup_KeepHours"),
        "Backup:KeepDays" => L("SettingWhy_Backup_KeepDays"),
        "Backup:KeepWeeks" => L("SettingWhy_Backup_KeepWeeks"),
        "Backup:KeepMonths" => L("SettingWhy_Backup_KeepMonths"),
        "Backup:KeepUpgrades" => L("SettingWhy_Backup_KeepUpgrades"),
        _ => "",
    };

    /// <summary>What goes wrong when a setting is higher than the one it must not exceed</summary>
    private static string SettingNotAboveWhy(string key) => key switch
    {
        "HeatSlowCelsius" => L("SettingNotAboveWhy_HeatSlowCelsius"),
        "UploadSessionsPerUser" => L("SettingNotAboveWhy_UploadSessionsPerUser"),
        _ => "",
    };

    public static string SettingNotAbove(string key, string other, string value) => F("SettingsNotAbove_3", other, value, SettingNotAboveWhy(key)).TrimEnd(' ', ':');
    public static string SettingsNeeds(string other) => F("SettingsNeeds_1", other);
    public static string SettingsOnOff(bool on) => on ? L("SettingsOn") : L("SettingsOff");

    /// <summary>The short word for a setting that is switched off: some leave the choice to the server then</summary>
    public static string SettingsOffWord(string key) => key is "ScanWorkers" or "HeatSlowCelsius" or "HeatPauseCelsius" ? L("SettingsAutomatic") : L("SettingsOff");
    public static string SettingsBadTimeRange => L("SettingsBadTimeRange");
    public static string SettingsBadUrl => L("SettingsBadUrl");
    public static string SettingsUnknownSource(string name, IEnumerable<string> known) => F("SettingsUnknownSource_2", name, string.Join(", ", known));
    public static string SettingsUnknownSourceLine(string line, IEnumerable<string> known) => F("SettingsUnknownSourceLine_2", line, string.Join(", ", known));
    public static string SettingsToCorrect(int n) => n == 1 ? L("SettingsToCorrect_1") : F("SettingsToCorrect_2", N(n));

    // numbers with a unit and a range (Components/NumberField.razor)
    public static string UnitName(SettingUnit unit) => unit switch
    {
        SettingUnit.Seconds => L("SettingUnit_Seconds"),
        SettingUnit.Minutes => L("SettingUnit_Minutes"),
        SettingUnit.Hours => L("SettingUnit_Hours"),
        SettingUnit.Days => L("SettingUnit_Days"),
        SettingUnit.Weeks => L("SettingUnit_Weeks"),
        SettingUnit.Months => L("SettingUnit_Months"),
        SettingUnit.Pixels => L("SettingUnit_Pixels"),
        SettingUnit.Celsius => "°C",
        SettingUnit.Percent => "%",
        SettingUnit.Gigabytes => "GB",
        SettingUnit.Kilobytes => "KB",
        SettingUnit.KilobytesPerSecond => "KB/s",
        _ => "",
    };

    private static string Amount(decimal value) => value.ToString("#,##0.##", CultureInfo.CurrentCulture);
    public static string NumberRange(decimal min, decimal max) => F("NumberRange_2", Amount(min), Amount(max));
    public static string WithUnit(decimal value, SettingUnit unit) => WithUnit(Amount(value), unit);
    private static string WithUnit(string text, SettingUnit unit) => UnitName(unit) is { Length: > 0 } name ? text + " " + name : text;

    /// <summary>What is wrong with a number, what is allowed and why; empty when nothing is</summary>
    public static string NumberProblem(NumberEdit edit, SettingUnit unit, string why)
    {
        var range = WithUnit(NumberRange(edit.Min, edit.Max), unit);
        var problem = edit.Problem switch
        {
            Logic.NumberProblem.None => "",
            Logic.NumberProblem.NotANumber => edit.Whole && edit.Text.Trim().Length > 0 ? F("NumberProblem_Whole", range) : F("NumberProblem_Missing", range),
            Logic.NumberProblem.MeansOff => F("NumberProblem_Off", range),
            _ => F("NumberProblem_Range", range),
        };
        return problem.Length == 0 || why.Length == 0 ? problem : problem + " " + why;
    }

    public static string UsesServerSetting => L("UsesServerSetting");
    public static string WatchSettleWhy => L("WatchSettleWhy");
    public static string SyncNoLimit => L("SyncNoLimit");
    public static string SyncLimitWhy => L("SyncLimitWhy");

    // import folders (docs/imports.md)
    public static string Import => L("Import");
    public static string ImportIntro => L("ImportIntro");
    public static string ImportCheckNow => L("ImportCheckNow");
    public static string ImportLooking => L("ImportLooking");
    public static string ImportAddFolder => L("ImportAddFolder");
    public static string ImportNoFolders => L("ImportNoFolders");
    public static string ImportFolder => L("ImportFolder");
    public static string ImportFolderPlaceholder => L("ImportFolderPlaceholder");
    public static string ImportFolderHint => L("ImportFolderHint");
    public static string ImportMode => L("ImportMode");
    public static string ImportModeWhenSure => L("ImportModeWhenSure");
    public static string ImportModeAsk => L("ImportModeAsk");
    public static string ImportModeName(string mode) => mode == ImportModes.Ask ? ImportModeAsk : ImportModeWhenSure;
    public static string ImportFolderSaved => L("ImportFolderSaved");
    public static string ImportFolderRemoved => L("ImportFolderRemoved");
    public static string ImportRemoveFolder => L("ImportRemoveFolder");
    public static string ImportOriginals(int count, long bytes, int days) => count == 0
        ? F("ImportOriginals_1", days.ToString(CultureInfo.InvariantCulture))
        : F("ImportOriginals_2", count.ToString(CultureInfo.InvariantCulture), Bytes(bytes), days.ToString(CultureInfo.InvariantCulture));
    public static string ImportDeleteOriginals => L("ImportDeleteOriginals");
    public static string ImportDeleteOriginalsConfirm => L("ImportDeleteOriginalsConfirm");
    public static string ImportOriginalsDeleted(int count) => count == 1 ? L("ImportOriginalsDeleted_1") : F("ImportOriginalsDeleted_2", count.ToString(CultureInfo.InvariantCulture));
    public static string ImportTabDecide => L("ImportTabDecide");
    public static string ImportTabWaiting => L("ImportTabWaiting");
    public static string ImportTabPlaced => L("ImportTabPlaced");
    public static string ImportTabDiscarded => L("ImportTabDiscarded");
    public static string ImportTabRemoved => L("ImportTabRemoved");
    public static string ImportCleanUp => L("ImportCleanUp");
    public static string ImportCleanUpHint => L("ImportCleanUpHint");
    public static string ImportCleansUp(IReadOnlyList<string> endings) =>
        endings.Count == 0 ? L("ImportCleansUp_0") : F("ImportCleansUp_1", string.Join(' ', endings));
    public static string ImportNothing => L("ImportNothing");
    public static string ImportStateName(string state) => state switch
    {
        ImportStates.Waiting => L("ImportStateName_Waiting"),
        ImportStates.NeedsDecision => L("ImportStateName_NeedsDecision"),
        ImportStates.Ready => L("ImportStateName_Ready"),
        ImportStates.Duplicate => L("ImportStateName_Duplicate"),
        ImportStates.Failed => L("ImportStateName_Failed"),
        ImportStates.Placed => L("ImportStateName_Placed"),
        ImportStates.Discarded => L("ImportStateName_Discarded"),
        ImportStates.Removed => L("ImportStateName_Removed"),
        _ => state,
    };
    public static string ImportReasonText(string? reason) => reason switch
    {
        "NO_SERIES" => L("ImportReasonText_NO_SERIES"),
        "SEVERAL_SERIES" => L("ImportReasonText_SEVERAL_SERIES"),
        "ONE_SOURCE" => L("ImportReasonText_ONE_SOURCE"),
        "NO_NUMBER" => L("ImportReasonText_NO_NUMBER"),
        "NUMBER_TAKEN" => L("ImportReasonText_NUMBER_TAKEN"),
        "NAME_TAKEN" => L("ImportReasonText_NAME_TAKEN"),
        "SAME_FILE" => L("ImportReasonText_SAME_FILE"),
        "SAME_ISBN" => L("ImportReasonText_SAME_ISBN"),
        "SAME_NUMBER" => L("ImportReasonText_SAME_NUMBER"),
        "NO_FOLDER" => L("ImportReasonText_NO_FOLDER"),
        "NO_WRITE_FOLDER" => L("ImportReasonText_NO_WRITE_FOLDER"),
        "ASK_MODE" => L("ImportReasonText_ASK_MODE"),
        "BETTER_QUALITY" => L("ImportReasonText_BETTER_QUALITY"),
        "HELD" => L("ImportReasonText_HELD"),
        "NOT_A_BOOK" => L("ImportReasonText_NOT_A_BOOK"),
        "UNREADABLE" => L("ImportReasonText_UNREADABLE"),
        "PLACE_FAILED" => L("ImportReasonText_PLACE_FAILED"),
        null => "",
        _ => reason,
    };
    public static string ImportSourceName(string source) => source switch
    {
        "COMICINFO" => L("ImportSourceName_COMICINFO"),
        "EPUB" => L("ImportSourceName_EPUB"),
        "FILE_NAME" => L("ImportSourceName_FILE_NAME"),
        "FOLDER" => L("ImportSourceName_FOLDER"),
        "BARCODE" => L("ImportSourceName_BARCODE"),
        "OCR" => L("ImportSourceName_OCR"),
        "CATALOGUE" => L("ImportSourceName_CATALOGUE"),
        _ => source,
    };
    public static string ImportGoesTo => L("ImportGoesTo");
    public static string ImportConverted => L("ImportConverted");
    public static string ImportNewSeries => L("ImportNewSeries");
    public static string ImportAccept => L("ImportAccept");
    public static string ImportChoose => L("ImportChoose");
    public static string ImportDiscard => L("ImportDiscard");
    public static string ImportCheckAgain => L("ImportCheckAgain");
    public static string ImportUndo => L("ImportUndo");
    public static string ImportUndoConfirm => L("ImportUndoConfirm");
    public static string ImportDeleteFile => L("ImportDeleteFile");
    public static string ImportDeleteFileConfirm => L("ImportDeleteFileConfirm");
    public static string ImportFileDeleted => L("ImportFileDeleted");
    public static string SameNameSeriesTitle => L("SameNameSeriesTitle");
    public static string SameNameSeriesIntro => L("SameNameSeriesIntro");
    public static string SameNameSeriesNone => L("SameNameSeriesNone");
    public static string SameNameSeriesShared(string numbers) => F("SameNameSeriesShared", numbers);
    public static string SameNameSeriesBooks(int count) => count == 1 ? L("SameNameSeriesBooks_1") : F("SameNameSeriesBooks_2", count.ToString(CultureInfo.InvariantCulture));
    public static string ImportDeleteAll(string state, int count) =>
        state == ImportStates.Duplicate
            ? F("ImportDeleteAllDuplicates", count.ToString(CultureInfo.InvariantCulture))
            : F("ImportDeleteAllSetAside", count.ToString(CultureInfo.InvariantCulture));
    public static string ImportDeleteAllConfirm => L("ImportDeleteAllConfirm");
    public static string ImportFilesDeleted(int count) => count == 1 ? L("ImportFilesDeleted_1") : F("ImportFilesDeleted_2", count.ToString(CultureInfo.InvariantCulture));
    public static string ImportPlaced => L("ImportPlaced");
    public static string ImportDiscarded => L("ImportDiscarded");
    public static string ImportUndone => L("ImportUndone");
    public static string ImportSeriesSearch => L("ImportSeriesSearch");
    public static string ImportSeriesOneshot => L("ImportSeriesOneshot");
    public static string ImportSeriesSearchPlaceholder => L("ImportSeriesSearchPlaceholder");
    public static string ImportOrNewSeries => L("ImportOrNewSeries");
    public static string ImportNumber => L("ImportNumber");
    public static string ImportBookTitle => L("ImportBookTitle");
    public static string ImportShowBook => L("ImportShowBook");
    public static string ImportDuplicateOf => L("ImportDuplicateOf");

    // better copies replacing the library's (docs/imports.md, "Better copies")
    public static string ImportQualityCompare(string import, string library) => F("ImportQualityCompare_1", import, library);
    public static string ImportQualitySizes(int width, int height, int pages, long bytesPerPage) =>
        F("ImportQualitySizes_1", $"{width.ToString(CultureInfo.CurrentCulture)}×{height.ToString(CultureInfo.CurrentCulture)}", pages.ToString(CultureInfo.CurrentCulture), Bytes(bytesPerPage));
    public static string ImportQualityNoSizes(int pages) => F("ImportQualityNoSizes_1", pages.ToString(CultureInfo.CurrentCulture));
    public static string ImportQualityVerdict(string verdict) => verdict switch
    {
        "BETTER" => L("ImportQualityVerdict_BETTER"),
        "SAME" => L("ImportQualityVerdict_SAME"),
        "WORSE" => L("ImportQualityVerdict_WORSE"),
        _ => L("ImportQualityVerdict_UNKNOWN"),
    };
    public static string ImportQualityReason(string reason) => reason switch
    {
        "HIGHER_RESOLUTION" => L("ImportQualityReason_HIGHER_RESOLUTION"),
        "LESS_COMPRESSED" => L("ImportQualityReason_LESS_COMPRESSED"),
        "LOWER_RESOLUTION" => L("ImportQualityReason_LOWER_RESOLUTION"),
        "MORE_COMPRESSED" => L("ImportQualityReason_MORE_COMPRESSED"),
        "FEWER_PAGES" => L("ImportQualityReason_FEWER_PAGES"),
        "SAME_QUALITY" => L("ImportQualityReason_SAME_QUALITY"),
        "PDF" => L("ImportQualityReason_PDF"),
        _ => L("ImportQualityReason_NO_SIZES"),
    };
    public static string ImportReplace => L("ImportReplace");
    public static string ImportReplaceHint => L("ImportReplaceHint");
    public static string ImportReplacedToast => L("ImportReplacedToast");
    public static string ImportReplacesCopy => L("ImportReplacesCopy");
    public static string ImportShowReplaced => L("ImportShowReplaced");
    public static string ImportPlacedAt(string path) => F("ImportPlacedAt_1", path);

    // two comics side by side
    public static string Compare => L("Compare");
    public static string CompareSelectTwo => L("CompareSelectTwo");
    public static string CompareWith => L("CompareWith");
    public static string CompareWithBook(string name) => F("CompareWithBook", name);
    public static string CompareWithOriginal => L("CompareWithOriginal");
    public static string CompareWithHint => L("CompareWithHint");
    public static string CompareSearch => L("CompareSearch");
    public static string CompareOriginal => L("CompareOriginal");
    public static string CompareSmaller => L("CompareSmaller");
    public static string CompareTrial => L("CompareTrial");
    public static string CompareNoTrial => L("CompareNoTrial");
    public static string CompareNoOriginal => L("CompareNoOriginal");
    public static string CompareNotFound => L("CompareNotFound");
    public static string CompareNotReadable(string title) => F("CompareNotReadable", title);
    public static string CompareNoPage => L("CompareNoPage");
    public static string ComparePageFailed => L("ComparePageFailed");
    public static string CompareOnlyBack => L("CompareOnlyBack");
    public static string CompareOnlyForward => L("CompareOnlyForward");
    public static string CompareTooSmall => L("CompareTooSmall");
    public static string CompareSwap => L("CompareSwap");
    public static string CompareZoomIn => L("CompareZoomIn");
    public static string CompareZoomOut => L("CompareZoomOut");
    public static string ComparePixels(int width, int height) => F("ComparePixels", width, height);

    // selecting many series or books (bulk actions)
    public static string Select => L("Select");
    public static string SelectHint => L("SelectHint");
    public static string SelectItem(string title) => F("SelectItem", title);
    public static string SelectionBar => L("SelectionBar");
    public static string ExitSelection => L("ExitSelection");
    public static string SelectedCount(int n) => n == 0 ? L("SelectedCount_1") : F("SelectedCount_2", N(n));
    public static string SelectAllShown => L("SelectAllShown");
    public static string SelectAllCount(long n) => F("SelectAllCount_1", N(n));
    public static string SelectNone => L("SelectNone");
    public static string SelectLoading => L("SelectLoading");
    public static string MoreActions => L("MoreActions");
    public static string MarkedSeries(int n, bool read) => read ? F("MarkedRead", SeriesCount(n)) : F("MarkedUnread", SeriesCount(n));
    public static string MarkedBooks(int n, bool read) => read ? F("MarkedRead", BooksCount(n)) : F("MarkedUnread", BooksCount(n));
    public static string ConfirmUnreadTitle => L("ConfirmUnreadTitle");
    public static string ConfirmUnreadSeries(int n) => F("ConfirmUnreadSeries_1", SeriesCount(n));
    public static string ConfirmUnreadBooks(int n) => F("ConfirmUnreadBooks_1", BooksCount(n));
    public static string AddedSeriesTo(int n, string name) => F("AddedSeriesTo_1", SeriesCount(n), name);
    public static string AddedBooksTo(int n, string name) => F("AddedBooksTo_1", BooksCount(n), name);
    public static string AllAlreadyIn(string name) => F("AllAlreadyIn_1", name);
    public static string SomeAlreadyIn(int n, int of) => F("SomeAlreadyIn_1", N(n), N(of));
    public static string BulkEditSeriesTitle => L("BulkEditSeriesTitle");
    public static string BulkEditBooksTitle => L("BulkEditBooksTitle");
    public static string BulkEditFor(string what) => F("BulkEditFor_1", what);
    public static string AddTags => L("AddTags");
    public static string RemoveTags => L("RemoveTags");
    public static string AddGenres => L("AddGenres");
    public static string RemoveGenres => L("RemoveGenres");
    public static string AddLabels => L("AddLabels");
    public static string RemoveLabels => L("RemoveLabels");
    public static string KeepValue => L("KeepValue");
    public static string AddAuthor => L("AddAuthor");
    public static string RemoveAuthor => L("RemoveAuthor");
    public static string AuthorName => L("AuthorName");
    public static string AuthorRole => L("AuthorRole");
    public static string ShiftNumbers => L("ShiftNumbers");
    public static string ShiftNumbersHint => L("ShiftNumbersHint");
    public static string Apply => L("Apply");
    public static string BulkEdited(int changed, int unchanged, bool books) =>
        changed == 0 ? (books ? L("BulkEdited_NothingBooks") : L("BulkEdited_NothingSeries")) :
        unchanged == 0 ? F("BulkEdited_Changed", books ? BooksCount(changed) : SeriesCount(changed))
        : F("BulkEdited_Partly", books ? BooksCount(changed) : SeriesCount(changed), N(unchanged));
    public static string BulkEditNothing => L("BulkEditNothing");
    public static string BulkShelvesTitle => L("BulkShelvesTitle");
    public static string BulkShelvesHint => L("BulkShelvesHint");
    public static string PutOnShelf => L("PutOnShelf");
    public static string TakeOffShelves => L("TakeOffShelves");
    public static string PutOn(int n, string shelf) => F("PutOn_1", SeriesCount(n), shelf);
    public static string TakenOff(int n, string shelf) => F("TakenOff_1", SeriesCount(n), shelf);
    public static string NoShelvesYet => L("NoShelvesYet");
    // scan speed (admin/libraries/{id}/scan-speed)
    public static string ScanSpeed => L("ScanSpeed");
    // a library's statistics page
    public static string LibraryStatisticsHint => L("LibraryStatisticsHint");
    public static string DetailCountAgain => L("DetailCountAgain");
    public static string DetailIntro => L("DetailIntro");
    public static string DetailFailed => L("DetailFailed");
    public static string DetailCounting => L("DetailCounting");
    public static string DetailEmpty => L("DetailEmpty");
    public static string DetailAverageFile => L("DetailAverageFile");
    public static string DetailAveragePages => L("DetailAveragePages");
    public static string DetailFormats => L("DetailFormats");
    public static string DetailFormatsHint => L("DetailFormatsHint");
    public static string DetailColumnFormat => L("DetailColumnFormat");
    public static string DetailColumnBooks => L("DetailColumnBooks");
    public static string DetailColumnTotal => L("DetailColumnTotal");
    public static string DetailColumnSmallest => L("DetailColumnSmallest");
    public static string DetailColumnAverage => L("DetailColumnAverage");
    public static string DetailColumnLargest => L("DetailColumnLargest");
    public static string DetailColumnPages => L("DetailColumnPages");
    public static string DetailFileSizes => L("DetailFileSizes");
    public static string DetailPageCounts => L("DetailPageCounts");
    public static string DetailNotAnalyzed => L("DetailNotAnalyzed");
    public static string DetailPageCountsHint => L("DetailPageCountsHint");
    public static string DetailPageImages => L("DetailPageImages");
    public static string DetailPageImagesHint => L("DetailPageImagesHint");
    public static string DetailColumnImageType => L("DetailColumnImageType");
    public static string DetailColumnAverageDimensions => L("DetailColumnAverageDimensions");
    public static string DetailColumnLargestDimensions => L("DetailColumnLargestDimensions");
    public static string DetailColumnLandscape => L("DetailColumnLandscape");
    public static string DetailLandscapeHint => L("DetailLandscapeHint");
    public static string DetailContents => L("DetailContents");
    public static string DetailDetected => L("DetailDetected");
    public static string DetailAnalysis => L("DetailAnalysis");
    public static string DetailBooksPerSeries => L("DetailBooksPerSeries");
    public static string DetailMore => L("DetailMore");
    public static string DetailStandouts => L("DetailStandouts");
    public static string DetailLargestFiles => L("DetailLargestFiles");
    public static string DetailMostPages => L("DetailMostPages");
    public static string DetailFewestPages => L("DetailFewestPages");
    public static string DetailNone => L("DetailNone");
    public static string ScanSpeedIntro => L("ScanSpeedIntro");
    public static string ScanSettingsNow => L("ScanSettingsNow");
    public static string ScanSettingsLine(int workers, int diskReads, int readKilobytes) =>
        F("ScanSettingsLine_1", N(workers), N(diskReads > 0 ? diskReads : workers), ReadSize(readKilobytes));
    public static string ScanSettingsShort(int workers, int diskReads, int readKilobytes) =>
        F("ScanSettingsShort_1", N(workers), N(diskReads > 0 ? diskReads : workers), ReadSize(readKilobytes));
    public static string ReadSize(int kilobytes) => Bytes(kilobytes * 1024L);
    public static string ScanSettingsWhere => L("ScanSettingsWhere");
    public static string ScanTest => L("ScanTest");
    public static string ScanTestIntro => L("ScanTestIntro");
    public static string ScanTestQueued => L("ScanTestQueued");
    public static string ScanTestPreparing => L("ScanTestPreparing");
    public static string ScanTestMeasuring(string step, string settings, int done, int total) => F("ScanTestMeasuring_1", step, settings, N(done), N(total));
    public static string ScanTestStep(string step) => step switch
    {
        ScanTestSteps.DiskReads => L("ScanTestStep_DiskReads"),
        ScanTestSteps.Workers => L("ScanTestStep_Workers"),
        ScanTestSteps.ReadSize => L("ScanTestStep_ReadSize"),
        _ => L("ScanTestStep_Current"),
    };
    public static string ScanTestBooks => L("ScanTestBooks");
    public static string ScanTestBooksHint => L("ScanTestBooksHint");
    public static string ScanTestStart => L("ScanTestStart");
    public static string ScanTestKeep => L("ScanTestKeep");
    public static string ScanTestRecommended(string settings, double gainPercent) =>
        F("ScanTestRecommended_1", settings, gainPercent.ToString("0.#", CultureInfo.CurrentCulture));
    public static string ScanTestApply(string library) => F("ScanTestApply_1", library);
    public static string ScanTestApplied => L("ScanTestApplied");
    public static string ScanTestFailed(string? problem) => problem switch
    {
        ScanTestProblems.NoBooks => L("ScanTestFailed_NoBooks"),
        ScanTestProblems.Unavailable => L("ScanTestFailed_Unavailable"),
        _ => L("ScanTestFailed_Other"),
    };
    public static string ScanTestCancelled => L("ScanTestCancelled");
    public static string NewLibraryScanTestIntro => L("NewLibraryScanTestIntro");
    public static string NewLibraryScanTestNeedsRoot => L("NewLibraryScanTestNeedsRoot");
    public static string NewLibraryScanTestApply => L("NewLibraryScanTestApply");
    public static string NewLibraryScanTestApplied => L("NewLibraryScanTestApplied");
    public static string NewLibraryScanTestFailed(string? problem) =>
        problem == ScanTestProblems.NoBooks ? L("NewLibraryScanTestFailed_NoBooks") : ScanTestFailed(problem);
    public static string ScanTestCacheNotDropped => L("ScanTestCacheNotDropped");
    public static string IdentificationTest => L("IdentificationTest");
    public static string IdentificationTestIntro => L("IdentificationTestIntro");
    public static string IdentificationTestBooksHint => L("IdentificationTestBooksHint");
    public static string IdentificationSpeed(string speed) => speed switch
    {
        "QUIET" => L("IdentificationSpeed_QUIET"),
        "FAST" => L("IdentificationSpeed_FAST"),
        _ => L("IdentificationSpeed_BALANCED"),
    };
    /// <summary>A speed, with a note when the next book is read ahead</summary>
    public static string IdentificationTestSetting(string speed, bool readAhead) =>
        readAhead ? F("IdentificationWithReadAhead_1", IdentificationSpeed(speed)) : IdentificationSpeed(speed);
    public static string IdentificationTestMeasuring(string setting, string? phase, int done) =>
        phase == "OCR" ? F("IdentificationTestMeasuringOcr_2", setting, N(done)) : F("IdentificationTestMeasuringBarcodes_2", setting, N(done));
    public static string IdentificationTestRecommended(string setting, double gainPercent) => gainPercent > 0
        ? F("IdentificationTestRecommended_2", setting, gainPercent.ToString("0.#", CultureInfo.CurrentCulture))
        : F("IdentificationTestRecommendedSame_1", setting);
    public static string IdentificationTestApply => L("IdentificationTestApply");
    public static string IdentificationTestApplied => L("IdentificationTestApplied");
    public static string IdentificationTestFailed(string? problem) =>
        problem == ScanTestProblems.Interrupted ? L("IdentificationTestFailed_Interrupted") : ScanTestFailed(problem);
    public static string IdentificationTestSample(int books, bool ocr, bool readAhead) =>
        F("IdentificationTestSample_1", N(books)) + (ocr ? "" : " " + L("IdentificationTestNoOcr")) + (readAhead ? "" : " " + L("IdentificationTestNoReadAhead"));
    public static string IdentificationColumnWorkers => L("IdentificationColumnWorkers");
    public static string IdentificationColumnBarcodes => L("IdentificationColumnBarcodes");
    public static string IdentificationColumnOcr => L("IdentificationColumnOcr");
    public static string IdentificationColumnCpu => L("IdentificationColumnCpu");
    public static string IdentificationColumnMemory => L("IdentificationColumnMemory");
    public static string IdentificationWorkers(int workers, int ocrWorkers) =>
        ocrWorkers > 0 && ocrWorkers != workers ? F("IdentificationWorkersOcr_2", N(workers), N(ocrWorkers)) : N(workers);
    public static string BooksPerMinute(double? rate) => rate is { } value and > 0 ? F("BooksPerMinute_1", value.ToString("0.#", CultureInfo.CurrentCulture)) : "";
    public static string ScanTestSample(int books, long bytes) => F("ScanTestSample_1", N(books), Bytes(bytes));
    public static string ScanTestTried => L("ScanTestTried");
    public static string ScanColumnSettings => L("ScanColumnSettings");
    public static string ScanColumnTime => L("ScanColumnTime");
    public static string ScanColumnSpeed => L("ScanColumnSpeed");
    public static string ScanColumnCpu => L("ScanColumnCpu");
    public static string ScanColumnPhases => L("ScanColumnPhases");
    public static string ScanPhasesHint => L("ScanPhasesHint");
    /// <summary>The mean time per book of a test run's whole-file read, analysis and cover; empty from a server that does not measure them</summary>
    public static string ScanPhases(ScanTestRunDto run) => run.Books <= 0 || run.ReadSeconds + run.AnalysisSeconds + run.CoverSeconds <= 0
        ? ""
        : $"{ShortTime(run.ReadSeconds / run.Books)} · {ShortTime(run.AnalysisSeconds / run.Books)} · {ShortTime(run.CoverSeconds / run.Books)}";
    /// <summary>A test run's processor time, with the share spent in the operating system when the server reports it</summary>
    public static string ScanCpu(ScanTestRunDto run) => run.KernelSeconds > 0 && run.CpuSeconds > 0
        ? Duration(run.CpuSeconds) + " " + F("ScanCpuKernel_1", Math.Round(100 * run.KernelSeconds / run.CpuSeconds).ToString(CultureInfo.InvariantCulture))
        : Duration(run.CpuSeconds);
    public static string ScanColumnWhen => L("ScanColumnWhen");
    public static string ScanColumnKind => L("ScanColumnKind");
    public static string ScanColumnBooks => L("ScanColumnBooks");
    public static string ScanTestReused => L("ScanTestReused");
    public static string ScanTestReusedHint => L("ScanTestReusedHint");
    public static string ScanSlowed => L("ScanSlowed");
    public static string ScanSlowedHint => L("ScanSlowedHint");

    /// <summary>Megabytes (10^6 bytes, as disks and NAS monitors count them) per second</summary>
    public static string MegabytesPerSecond(double? bytesPerSecond) => bytesPerSecond is { } rate and > 0
        ? F("MegabytesPerSecond_1", (rate / 1_000_000).ToString(rate >= 10_000_000 ? "0" : "0.#", CultureInfo.CurrentCulture))
        : L("MegabytesPerSecond_None");
    public static string ScanHistory => L("ScanHistory");
    public static string ScanHistoryEmpty => L("ScanHistoryEmpty");
    public static string ScanHistoryKind(string kind, string? step) => kind switch
    {
        ScanKinds.DeepScan => L("ScanHistoryKind_DeepScan"),
        ScanKinds.Analyze => L("ScanHistoryKind_Analyze"),
        ScanKinds.Changes => L("ScanHistoryKind_Changes"),
        ScanKinds.Test => F("ScanHistoryKind_Test_1", ScanTestStep(step ?? "")),
        _ => L("ScanHistoryKind_Scan"),
    };
    public static string ScanOutcome(string outcome) => outcome == ScanOutcomes.Cancelled ? L("ScanOutcome_Cancelled") : L("ScanOutcome_Failed");
    public static string ScanHistoryBooks(int books, long bytes, int errors) =>
        F("ScanHistoryBooks_1", N(books), Bytes(bytes)) + (errors > 0 ? " · " + F("ScanHistoryErrors_1", N(errors)) : "");
    public static string ScanAnalysisTook(double seconds) => F("ScanAnalysisTook_1", Duration(seconds));
    public static string ScanWorkersLabel => L("ScanWorkersLabel");
    public static string ScanWorkersHint => L("ScanWorkersHint");
    public static string ScanReadKilobytesLabel => L("ScanReadKilobytesLabel");
    public static string ScanReadKilobytesHint => L("ScanReadKilobytesHint");
    public static string BackgroundPriority => L("BackgroundPriority");
    public static string BackgroundPriorityHint => L("BackgroundPriorityHint");
    public static string BackgroundPriorityName(int priority) => priority switch
    {
        > 0 => L("BackgroundPriority_High"),
        < 0 => L("BackgroundPriority_Low"),
        _ => L("BackgroundPriority_Normal"),
    };

    // ---------- missing books (admins) ----------
    public static string MissingBooks => L("MissingBooks");
    public static string MissingBooksIntro => L("MissingBooksIntro");
    public static string MissingFilterOpen => L("MissingFilterOpen");
    public static string MissingFilterFound => L("MissingFilterFound");
    public static string MissingFilterNotFound => L("MissingFilterNotFound");
    public static string MissingFilterDone => L("MissingFilterDone");
    public static string MissingNone => L("MissingNone");
    public static string MissingNoRemotes => L("MissingNoRemotes");
    public static string MissingNumbers => L("MissingNumbers");
    public static string MissingIgnored => L("MissingIgnored");
    public static string MissingComplete => L("MissingComplete");
    public static string MissingCompleteUndo => L("MissingCompleteUndo");
    public static string MissingIsComplete => L("MissingIsComplete");
    public static string MissingCheckNow => L("MissingCheckNow");
    public static string MissingChecking => L("MissingChecking");
    public static string MissingNotChecked => L("MissingNotChecked");
    public static string MissingNewer => L("MissingNewer");
    public static string MissingOtherCopy => L("MissingOtherCopy");
    public static string MissingSelectAll => L("MissingSelectAll");
    public static string MissingSelectSeries => L("MissingSelectSeries");
    public static string MissingSelectNone => L("MissingSelectNone");
    public static string MissingOnImportPage => L("MissingOnImportPage");
    public static string MissingSummary(int series, int numbers) => F("MissingSummary_2", N(series), N(numbers));
    public static string MissingToCheck(int n) => n == 1 ? L("MissingToCheck_1") : F("MissingToCheck_2", N(n));
    public static string MissingRemoteProblem(string remote, string problem) => F("MissingRemoteProblem_2", remote, problem);
    public static string MissingHave(int books, int first, int last) => F("MissingHave_3", N(books), first, last);
    public static string MissingIgnoreNumber(int number) => F("MissingIgnoreNumber_1", number);
    public static string MissingRestoreNumber(int number) => F("MissingRestoreNumber_1", number);
    public static string MissingChecked(string date) => F("MissingChecked_1", date);
    public static string MissingCheckedNone(string date) => F("MissingCheckedNone_1", date);
    public static string MissingRetrieve(int n) => n == 0 ? L("MissingRetrieve_0") : F("MissingRetrieve_1", N(n));
    public static string MissingRetrieveSeries(int n) => n == 0 ? L("MissingRetrieveSeries_0") : F("MissingRetrieveSeries_1", N(n));
    public static string MissingRetrieved(int n) => n == 1 ? L("MissingRetrieved_1") : F("MissingRetrieved_2", N(n));
    public static string MissingYourLibrary => L("MissingYourLibrary");
    public static string MissingOnServer(string server) => F("MissingOnServer_1", server);
    public static string MissingRemoteLibrary(string library) => F("MissingRemoteLibrary_1", library);
    /// <summary>Where a book on a remote server is; without the library while its name is not known</summary>
    public static string MissingFrom(string server, string library) => library.Length > 0 ? F("MissingFrom_2", server, library) : F("MissingFrom_1", server);
    public static string SeriesMissingNumbers => L("SeriesMissingNumbers");
    public static string SeriesMissingNoGaps(int first, int last) => F("SeriesMissingNoGaps_1", first, last);
    public static string SeriesMissingOnTheirWay => L("SeriesMissingOnTheirWay");
    public static string SeriesMissingAlso(bool hasGaps) => hasGaps ? L("SeriesMissingAlsoGaps") : L("SeriesMissingAlso");
    public static string SeriesMissingHaveAll => L("SeriesMissingHaveAll");
    public static string SeriesMissingNoMore => L("SeriesMissingNoMore");
    public static string SeriesMissingAnnounced => L("SeriesMissingAnnounced");
    public static string SeriesMissingNewer => L("SeriesMissingNewer");
    public static string SeriesMissingAutomatic => L("SeriesMissingAutomatic");
    public static string SeriesMissingCatalogue => L("SeriesMissingCatalogue");
    public static string SeriesMissingNoList => L("SeriesMissingNoList");
    public static string SeriesMissingFetching => L("SeriesMissingFetching");
    public static string SeriesMissingMore(int n) => F("SeriesMissingMore_1", N(n));
    public static string SeriesMissingChoose => L("SeriesMissingChoose");
    public static string SeriesMissingCheck => L("SeriesMissingCheck");
    public static string SeriesMissingCheckHint => L("SeriesMissingCheckHint");
    public static string SeriesMissingCompleteHint => L("SeriesMissingCompleteHint");
    public static string SeriesMissingChecked(string date) => F("SeriesMissingChecked_1", date);
    public static string SeriesMissingListChecked(string date) => F("SeriesMissingListChecked_1", date);
    public static string SeriesMissingCount(int n) => n == 1 ? L("SeriesMissingCountOne") : F("SeriesMissingCount_1", N(n));
    public static string SeriesMissingNothing => L("SeriesMissingNothing");
    public static string SeriesMissingUnchecked => L("SeriesMissingUnchecked");
    public static string SeriesMissingGapsOnly => L("SeriesMissingGapsOnly");
    public static string SeriesMissingRemoteNone => L("SeriesMissingRemoteNone");
    public static string SeriesMissingRemoteDown(string problem) => F("SeriesMissingRemoteDown_1", problem);
    public static string SeriesMissingUndoHint => L("SeriesMissingUndoHint");
    public static string SeriesMissingNotChecked => L("SeriesMissingNotChecked");
    public static string MissingShowAll => L("MissingShowAll");
    public static string MissingBackToSeries => L("MissingBackToSeries");
    /// <summary>"Batman (2016), 157 issues"</summary>
    public static string SeriesMissingVolume(string name, int? year, int? issues) =>
        name + (year is { } began ? string.Create(CultureInfo.InvariantCulture, $" ({began})") : "") + (issues is { } n ? ", " + F("SeriesMissingIssues_1", N(n)) : "");
    public static string MissingNoImportFolder(string library) => F("MissingNoImportFolder_1", library);

    // ---------- loose books (admins) ----------
    public static string MoveToSeries => L("MoveToSeries");
    public static string MoveHint => L("MoveHint");
    public static string MoveHintBooks(int n) => F("MoveHintBooks_1", N(n));
    public static string MoveHere => L("MoveHere");
    public static string MoveTo(string series) => F("MoveTo_1", series);
    public static string MoveBack => L("MoveBack");
    public static string MoveSeveralLibraries => L("MoveSeveralLibraries");
    public static string MoveMoreSeries(int n) => F("MoveMoreSeries_1", N(n));
    public static string MovedTo(int n, string series) => n == 1 ? F("MovedTo_1", series) : F("MovedTo_2", N(n), series);
    public static string MovedBack(int n) => n == 1 ? L("MovedBack_1") : F("MovedBack_2", N(n));
    public static string MoveSkipped(int n) => n == 1 ? L("MoveSkipped_1") : F("MoveSkipped_2", N(n));
    public static string LooseBooks => L("LooseBooks");
    public static string LooseBooksIntro => L("LooseBooksIntro");
    public static string LooseBooksNone => L("LooseBooksNone");
    public static string LooseBooksCount(long n) => n == 1 ? L("LooseBooksCount_1") : F("LooseBooksCount_2", N(n));
    public static string LooseBooksJoinSure(int n) => F("LooseBooksJoinSure_1", N(n));
    public static string LooseBooksJoin => L("LooseBooksJoin");
    public static string LooseBooksJoinTo(string series) => F("LooseBooksJoinTo_1", series);
    public static string LooseBooksOtherSeries => L("LooseBooksOtherSeries");
    public static string LooseBooksSeriesPlaceholder => L("LooseBooksSeriesPlaceholder");
    public static string LooseBooksUnknownSeries => L("LooseBooksUnknownSeries");
    public static string LooseBooksSuggested => L("LooseBooksSuggested");
    public static string LooseBooksState => L("LooseBooksState");
    public static string LooseBooksSure => L("LooseBooksSure");
    public static string LooseBooksNoSuggestion => L("LooseBooksNoSuggestion");
    public static string LooseBooksFilterAll => L("LooseBooksFilterAll");
    public static string LooseBooksFilterSure => L("LooseBooksFilterSure");
    public static string LooseBooksFilterCheck => L("LooseBooksFilterCheck");
    public static string LooseBooksFilterSame => L("LooseBooksFilterSame");
    public static string LooseBooksJoined(int n) => n == 1 ? L("LooseBooksJoined_1") : F("LooseBooksJoined_2", N(n));
    public static string LooseBooksJoinedTitle => L("LooseBooksJoinedTitle");
    public static string LooseBooksJoinedHint => L("LooseBooksJoinedHint");
    public static string LooseBooksUndo => L("LooseBooksUndo");
    public static string LooseBooksUndone => L("LooseBooksUndone");
    public static string LooseBooksFileGone => L("LooseBooksFileGone");
    public static string LooseBooksSeriesGone => L("LooseBooksSeriesGone");
    public static string LooseBooksShowMore => L("LooseBooksShowMore");
    public static string LooseBooksDuplicatesLink => L("LooseBooksDuplicatesLink");

    /// <summary>Why the server is not sure about a loose book (the server's reason codes)</summary>
    public static string LooseBookReason(string reason, string? number, string? twinName, string? twinSeries) => reason switch
    {
        "NO_SERIES" => L("LooseBookReason_NO_SERIES"),
        "SEVERAL_SERIES" => L("LooseBookReason_SEVERAL_SERIES"),
        "ONE_SOURCE" => L("LooseBookReason_ONE_SOURCE"),
        "NO_NUMBER" => L("LooseBookReason_NO_NUMBER"),
        "NUMBER_TAKEN" => F("LooseBookReason_NUMBER_TAKEN_1", number ?? ""),
        "SAME_FILE" => F("LooseBookReason_SAME_FILE_2", twinName ?? "", twinSeries ?? ""),
        "SAME_ISBN" => F("LooseBookReason_SAME_ISBN_2", twinName ?? "", twinSeries ?? ""),
        _ => reason,
    };

    /// <summary>Where a series name came from: "from file name, ComicInfo"</summary>
    public static string LooseBooksFrom(IEnumerable<string> sources) =>
        F("LooseBooksFrom_1", string.Join(", ", sources.Select(source => source switch
        {
            "FILE_NAME" => L("LooseBookSource_FILE_NAME"),
            "COMICINFO" => L("LooseBookSource_COMICINFO"),
            _ => source,
        })));

    // the library editor's sections and option hints
    public static string LibraryEditorIntro => L("LibraryEditorIntro");
    public static string ScanFormatsHint => L("ScanFormatsHint");
    public static string ScanIntervalHint => L("ScanIntervalHint");
    public static string SeriesCoverHint => L("SeriesCoverHint");
    public static string LibrarySectionDetails => L("LibrarySectionDetails");
    public static string LibrarySectionDetailsIntro => L("LibrarySectionDetailsIntro");
    public static string LibraryComicInfoLegend => L("LibraryComicInfoLegend");
    public static string LibraryComicInfoHint => L("LibraryComicInfoHint");
    public static string ImportComicInfoBookHint => L("ImportComicInfoBookHint");
    public static string ImportComicInfoSeriesHint => L("ImportComicInfoSeriesHint");
    public static string ImportComicInfoSeriesAppendVolumeHint => L("ImportComicInfoSeriesAppendVolumeHint");
    public static string ImportComicInfoCollectionHint => L("ImportComicInfoCollectionHint");
    public static string ImportComicInfoReadListHint => L("ImportComicInfoReadListHint");
    public static string LibraryOtherSourcesLegend => L("LibraryOtherSourcesLegend");
    public static string ImportEpubBookHint => L("ImportEpubBookHint");
    public static string ImportEpubSeriesHint => L("ImportEpubSeriesHint");
    public static string ImportLocalArtworkHint => L("ImportLocalArtworkHint");
    public static string LibraryIsbnLegend => L("LibraryIsbnLegend");
    public static string LibrarySectionFiles => L("LibrarySectionFiles");
    public static string LibrarySectionFilesIntro => L("LibrarySectionFilesIntro");
    public static string LibrarySectionScanning => L("LibrarySectionScanning");
    public static string LibrarySectionScanningIntro => L("LibrarySectionScanningIntro");
    public static string ScanOnStartupHint => L("ScanOnStartupHint");
    public static string EmptyTrashAfterScanHint => L("EmptyTrashAfterScanHint");
    public static string HashFilesHint => L("HashFilesHint");
    public static string AnalyzeDimensionsHint => L("AnalyzeDimensionsHint");
    public static string ScanForceModifiedTimeHint => L("ScanForceModifiedTimeHint");
    public static string ExclusionsHint => L("ExclusionsHint");
    public static string OneshotsDirectoryHint => L("OneshotsDirectoryHint");
    public static string LibrarySectionSpeed => L("LibrarySectionSpeed");
    public static string LibrarySectionAdvanced => L("LibrarySectionAdvanced");
    public static string LibrarySectionSpeedIntro => L("LibrarySectionSpeedIntro");

    // the setup wizard
    public static string WizardTitle => L("WizardTitle");
    public static string WizardStep(int number, int count) => F("WizardStep_2", number, count);
    public static string WizardSkipAll => L("WizardSkipAll");
    public static string WizardSkipStep => L("WizardSkipStep");
    public static string WizardStart => L("WizardStart");
    public static string WizardContinue => L("WizardContinue");
    public static string WizardSaveNext => L("WizardSaveNext");
    public static string WizardToComics => L("WizardToComics");
    public static string WizardOpen => L("WizardOpen");
    public static string WizardOpenHint => L("WizardOpenHint");
    public static string WizardUnfinished => L("WizardUnfinished");
    public static string WizardPointComics => L("WizardPointComics");
    public static string WizardPointDefaults => L("WizardPointDefaults");
    public static string WizardPointLater => L("WizardPointLater");
    public static string WizardLibraryMore => L("WizardLibraryMore");
    public static string WizardFolder => L("WizardFolder");
    public static string WizardFolderHint => L("WizardFolderHint");
    public static string WizardFolderNeeded => L("WizardFolderNeeded");
    public static string WizardNameHint => L("WizardNameHint");
    public static string WizardNameNeeded => L("WizardNameNeeded");
    public static string WizardLanguages => L("WizardLanguages");
    public static string WizardLanguagesHint => L("WizardLanguagesHint");
    public static string WizardAddAnother => L("WizardAddAnother");
    public static string WizardFilesReadOnly => L("WizardFilesReadOnly");
    public static string WizardFilesReadOnlyHint => L("WizardFilesReadOnlyHint");
    public static string WizardFilesExtra => L("WizardFilesExtra");
    public static string WizardFilesExtraHint => L("WizardFilesExtraHint");
    public static string WizardFilesExtraPlaceholder => L("WizardFilesExtraPlaceholder");
    public static string WizardFilesExtraNeeded => L("WizardFilesExtraNeeded");
    public static string WizardFilesWritable => L("WizardFilesWritable");
    public static string WizardFilesWritableHint => L("WizardFilesWritableHint");
    public static string WizardConvertHint => L("WizardConvertHint");
    public static string WizardDetailsAlways => L("WizardDetailsAlways");
    public static string WizardBarcode => L("WizardBarcode");
    public static string WizardBarcodeHint => L("WizardBarcodeHint");
    public static string WizardLookup => L("WizardLookup");
    public static string WizardLookupHint => L("WizardLookupHint");
    public static string WizardOcr => L("WizardOcr");
    public static string WizardOcrHint => L("WizardOcrHint");
    public static string WizardKeys => L("WizardKeys");
    public static string WizardKeysHint => L("WizardKeysHint");
    public static string WizardPeopleHint => L("WizardPeopleHint");
    public static string WizardNoLibrary => L("WizardNoLibrary");
    public static string WizardScanHint => L("WizardScanHint");
    public static string WizardChangeLater => L("WizardChangeLater");
    public static string WizardChangeLibraries => L("WizardChangeLibraries");
    public static string WizardChangeSettings => L("WizardChangeSettings");
    public static string WizardChangeUsers => L("WizardChangeUsers");
    public static string WizardServer => L("WizardServer");
    public static string WizardPartServer => L("WizardPartServer");
    public static string WizardPartLibraries => L("WizardPartLibraries");
    public static string WizardSaveFinish => L("WizardSaveFinish");
    public static string WizardToLibraries => L("WizardToLibraries");
    public static string WizardAllOptions => L("WizardAllOptions");
    public static string WizardFolderMissing => L("WizardFolderMissing");
    public static string WizardPeople => L("WizardPeople");
    public static string WizardAdded => L("WizardAdded");
    public static string WizardAddedIntro => L("WizardAddedIntro");

    /// <summary>The heading of a step of the setup wizard (<see cref="SetupSteps"/>)</summary>
    public static string WizardStepTitle(string step) => step switch
    {
        SetupSteps.Library => L("WizardTitle_library"),
        SetupSteps.Files => L("WizardTitle_files"),
        SetupSteps.Details => L("WizardTitle_details"),
        SetupSteps.Workload => L("WizardTitle_workload"),
        SetupSteps.Address => L("WizardTitle_address"),
        SetupSteps.Safety => L("WizardTitle_safety"),
        SetupSteps.Finish => L("WizardTitle_finish"),
        _ => L("WizardTitle_welcome"),
    };

    /// <summary>The introduction of a step of the setup wizard (<see cref="SetupSteps"/>)</summary>
    public static string WizardStepIntro(string step) => step switch
    {
        SetupSteps.Library => L("WizardIntro_library"),
        SetupSteps.Files => L("WizardIntro_files"),
        SetupSteps.Details => L("WizardIntro_details"),
        SetupSteps.Workload => L("WizardIntro_workload"),
        SetupSteps.Address => L("WizardIntro_address"),
        SetupSteps.Safety => L("WizardIntro_safety"),
        SetupSteps.Finish => L("WizardIntro_finish"),
        _ => L("WizardIntro_welcome"),
    };

    // The "Folder structure" page of a library, and browsing by folder

    public static string FolderRules => L("FolderRules");
    public static string FolderRulesHint => L("FolderRulesHint");
    public static string FolderRulesIntro => L("FolderRulesIntro");
    public static string FolderRulesFailed => L("FolderRulesFailed");
    public static string FolderRulesEmpty => L("FolderRulesEmpty");
    public static string FolderLevels => L("FolderLevels");
    public static string FolderLevelsHint => L("FolderLevelsHint");
    public static string FolderExample => L("FolderExample");
    public static string FolderUnmarkedVarious => L("FolderUnmarkedVarious");
    public static string FolderMarks => L("FolderMarks");
    public static string FolderMarksHint => L("FolderMarksHint");
    public static string FolderFind => L("FolderFind");
    public static string FolderUnusedRemove => L("FolderUnusedRemove");
    public static string FolderPreview => L("FolderPreview");
    public static string FolderPreviewNone => L("FolderPreviewNone");
    public static string FolderPreviewBusy => L("FolderPreviewBusy");
    public static string FolderPreviewFailed => L("FolderPreviewFailed");
    public static string FolderPreviewSame => L("FolderPreviewSame");
    public static string FolderSaveHint => L("FolderSaveHint");
    public static string FolderSave => L("FolderSave");
    public static string FolderDiscard => L("FolderDiscard");
    public static string FolderSaved => L("FolderSaved");
    public static string ByFolder => L("ByFolder");
    public static string ByFolderHint => L("ByFolderHint");
    /// <summary>What a folder stands for: <c>GROUP</c>, <c>AUTHOR</c> or <c>SERIES</c></summary>
    public static string FolderKind(string kind) => kind switch { "AUTHOR" => L("FolderKind_AUTHOR"), "SERIES" => L("FolderKind_SERIES"), _ => L("FolderKind_GROUP") };
    public static string FolderKindHint(string kind) => kind switch { "AUTHOR" => L("FolderKindHint_AUTHOR"), "SERIES" => L("FolderKindHint_SERIES"), _ => L("FolderKindHint_GROUP") };
    /// <summary>What a level of a folder stands for, short: null is a part of the series above it</summary>
    public static string FolderLevel(string? kind) => kind switch { "GROUP" => L("FolderLevel_GROUP"), "AUTHOR" => L("FolderKind_AUTHOR"), "SERIES" => L("FolderLevel_SERIES"), _ => L("FolderLevel_PART") };
    public static string FolderDepth(int levels) => levels == 1 ? L("FolderDepth_1") : F("FolderDepth_2", N(levels));
    public static string FolderCount(int n) => n == 0 ? L("FolderCount_0") : n == 1 ? L("FolderFolders_1") : F("FolderFolders_2", N(n));
    public static string FolderMarkedOnly(int n) => F("FolderMarkedOnly_1", N(n));
    public static string FolderUnused(int n) => F("FolderUnused_1", N(n));
    public static string FolderOpen(string name) => F("FolderOpen_1", name);
    public static string FolderIs(string name) => F("FolderIs_1", name);
    public static string FolderHolds(int folders, int books) => F("FolderHolds_2", folders == 1 ? L("FolderFolders_1") : F("FolderFolders_2", N(folders)), BooksCount(books));
    public static string FolderWithin(string series) => F("FolderWithin_1", series);
    public static string FolderUnmarked(string kind) => F("FolderUnmarked_1", FolderKind(kind));
    public static string FolderMoreRows(int n) => F("FolderMoreRows_1", N(n));
    public static string FolderPreviewCount(int before, int after) => F("FolderPreviewCount_2", N(before), N(after));
    public static string FolderPreviewMerged(int n) => F("FolderPreviewMerged_1", N(n));
    public static string FolderPreviewRetitled(int n) => F("FolderPreviewRetitled_1", N(n));
    public static string FolderPreviewAuthors(int n) => F("FolderPreviewAuthors_1", N(n));
    public static string FolderPreviewMore(int n) => F("FolderPreviewMore_1", N(n));
    public static string ArrangeFiles => L("ArrangeFiles");
    public static string ArrangeFilesHint => L("ArrangeFilesHint");
    public static string ArrangeIntro => L("ArrangeIntro");
    public static string ArrangeFailed => L("ArrangeFailed");
    public static string ArrangeReadOnly => L("ArrangeReadOnly");
    public static string ArrangeRunning => L("ArrangeRunning");
    public static string ArrangeStructure => L("ArrangeStructure");
    public static string ArrangeCurrent => L("ArrangeCurrent");
    public static string ArrangeNoAuthors => L("ArrangeNoAuthors");
    public static string ArrangeSaveTarget => L("ArrangeSaveTarget");
    public static string ArrangeSaveTargetHint => L("ArrangeSaveTargetHint");
    public static string ArrangeTargetSaved => L("ArrangeTargetSaved");
    public static string ArrangePlan => L("ArrangePlan");
    public static string ArrangePlanHint => L("ArrangePlanHint");
    public static string ArrangePlanBusy => L("ArrangePlanBusy");
    public static string ArrangePlanFailed => L("ArrangePlanFailed");
    public static string ArrangeNothing => L("ArrangeNothing");
    public static string ArrangeFind => L("ArrangeFind");
    public static string ArrangeTickAll => L("ArrangeTickAll");
    public static string ArrangeUntickAll => L("ArrangeUntickAll");
    public static string ArrangeKeeps => L("ArrangeKeeps");
    public static string ArrangeConfirm => L("ArrangeConfirm");
    public static string ArrangeStarted => L("ArrangeStarted");
    public static string ArrangeRuns => L("ArrangeRuns");
    public static string ArrangeUndoConfirm => L("ArrangeUndoConfirm");
    public static string ArrangeUndoStarted => L("ArrangeUndoStarted");
    /// <summary>A structure files are arranged in (<c>NONE</c>, <c>SERIES</c>, <c>AUTHOR_SERIES</c>)</summary>
    public static string ArrangeTarget(string target) => target switch { "SERIES" => L("ArrangeTarget_SERIES"), "AUTHOR_SERIES" => L("ArrangeTarget_AUTHOR_SERIES"), _ => L("ArrangeTarget_NONE") };
    public static string ArrangeTargetHint(string target) => target switch { "SERIES" => L("ArrangeTargetHint_SERIES"), "AUTHOR_SERIES" => L("ArrangeTargetHint_AUTHOR_SERIES"), _ => L("ArrangeTargetHint_NONE") };
    public static string ArrangeCount(int moves, int series) => F("ArrangeCount_2", N(moves), SeriesCount(series));
    public static string ArrangeMove(int n) => F("ArrangeMove_1", SeriesCount(n));
    public static string ArrangeJoins(string series) => F("ArrangeJoins_1", series);
    public static string ArrangeLoose(int n, string folder) => n == 1 ? F("ArrangeLoose_1", folder) : F("ArrangeLoose_2", N(n), folder);
    public static string ArrangeMoreRows(int n) => F("ArrangeMoreRows_1", N(n));
    public static string ArrangeStay(int n) => F("ArrangeStay_1", SeriesCount(n));
    public static string ArrangeConfirmMessage(int books) => F("ArrangeConfirmMessage_1", BooksCount(books));
    public static string ArrangeUndoMessage(int series) => F("ArrangeUndoMessage_1", SeriesCount(series));
    public static string ArrangeRunProblems(int n) => F("ArrangeRunProblems_1", SeriesCount(n));
    /// <summary>What became of a run; series that wait although nothing runs were left by a stop of the server</summary>
    public static string ArrangeRun(ArrangementRunDto run, bool running) =>
        (run.Undone > 0 ? F("ArrangeRunUndone_2", SeriesCount(run.Undone), N(run.Moved)) : F("ArrangeRunMoved_2", N(run.Moved), SeriesCount(run.Series)))
        + (run.Waiting == 0 ? "" : " " + (running ? F("ArrangeRunWaiting_1", SeriesCount(run.Waiting)) : F("ArrangeRunStopped_1", SeriesCount(run.Waiting))));
    /// <summary>Why a series stays where it is (the codes of docs/stripwolf-api.md)</summary>
    public static string ArrangeProblem(string code) => code switch
    {
        "SAME_NUMBERS" => L("ArrangeProblem_SAME_NUMBERS"),
        "SEVERAL_SERIES" => L("ArrangeProblem_SEVERAL_SERIES"),
        "NAME_TAKEN" => L("ArrangeProblem_NAME_TAKEN"),
        "OCCUPIED" => L("ArrangeProblem_OCCUPIED"),
        "WRITE_FOLDER" => L("ArrangeProblem_WRITE_FOLDER"),
        "FOLDER_RULE" => L("ArrangeProblem_FOLDER_RULE"),
        "BUSY" => L("ArrangeProblem_BUSY"),
        "GONE" => L("ArrangeProblem_GONE"),
        _ => L("ArrangeProblem_FAILED"),
    };
}
