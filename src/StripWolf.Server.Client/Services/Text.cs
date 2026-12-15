using System.Globalization;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Services;

/// <summary>
/// Every text the UI shows, in one place so the UI can be localized later (English for now).
/// Server data is always rendered as text, never as markup.
/// </summary>
public static class Text
{
    public const string AppName = "StripWolf";

    // shell
    public const string Home = "Home";
    public const string Libraries = "Libraries";
    public const string AllLibraries = "All libraries";
    public const string Collections = "Collections";
    public const string ReadLists = "Read lists";
    public const string Account = "Account";
    public const string Administration = "Administration";
    public const string AdminLibraries = "Manage libraries";
    public const string AdminUsers = "Users";
    public const string AdminServer = "Server";
    public const string AdminSettings = "Settings";
    public const string SignOut = "Sign out";
    public const string Menu = "Menu";
    public const string CloseMenu = "Close menu";
    public const string SearchPlaceholder = "Search series, books, lists";
    public const string Search = "Search";
    public const string ThemeToggle = "Switch light/dark theme";
    public const string SkipToContent = "Skip to content";
    public const string Dismiss = "Dismiss";
    public const string Loading = "Loading…";
    public const string NotFoundTitle = "Not found";
    public const string NotFoundText = "This page or item does not exist, or you do not have access to it.";
    public const string BackHome = "Back to home";
    public const string SomethingWrong = "Something went wrong while showing this page.";
    public const string Retry = "Retry";
    public const string NoLibraries = "No libraries yet.";
    public const string NoLibrariesAdmin = "Add a library to start reading.";

    // errors
    public const string ErrorForbidden = "You are not allowed to do that.";
    public const string ErrorNetwork = "The server cannot be reached. Check your connection.";
    public const string ErrorUnexpected = "Something unexpected went wrong.";
    public static string ErrorRequest(string message) => "Request failed: " + message;

    // sign-in and setup
    public const string SignIn = "Sign in";
    public const string Email = "Email";
    public const string Password = "Password";
    public const string PasswordRepeat = "Repeat password";
    public const string NewPassword = "New password";
    public const string WrongCredentials = "Wrong email or password.";
    public const string InsecureConnection =
        "This connection is not encrypted (plain HTTP): your password and everything you read travel readable for anyone on the network. " +
        "Fine at home; for access from outside use HTTPS.";
    public static string Throttled(TimeSpan? retry) =>
        retry is { } r && r > TimeSpan.Zero
            ? $"Too many attempts. Try again in {Math.Ceiling(r.TotalSeconds).ToString(CultureInfo.InvariantCulture)} seconds."
            : "Too many attempts. Try again in a moment.";
    public const string SetupTitle = "Welcome to StripWolf";
    public const string SetupIntro = "Create the administrator account. You can add more users and your libraries afterwards.";
    public const string CreateAdmin = "Create administrator";
    public const string AlreadyClaimed = "This server already has an administrator. Sign in instead.";
    public const string PasswordTooShort = "Use at least 8 characters.";
    public const string PasswordsDiffer = "The passwords do not match.";
    public const string EmailInvalid = "Enter a valid email address.";
    public static string Strength(int score) => score switch
    {
        <= 1 => "Weak password",
        2 => "Fair password",
        3 => "Good password",
        _ => "Strong password",
    };

    // home
    public const string KeepReading = "Keep reading";
    public const string OnDeck = "On deck";
    public const string RecentlyAddedBooks = "Recently added books";
    public const string RecentlyAddedSeries = "Recently added series";
    public const string RecentlyUpdatedSeries = "Recently updated series";
    public const string NothingHereYet = "Nothing here yet. Once a library is scanned, your comics show up here.";
    public const string ScrollLeft = "Scroll left";
    public const string ScrollRight = "Scroll right";

    // browse
    public const string Series = "Series";
    public const string Books = "Books";
    public const string Sort = "Sort";
    public const string Filter = "Filter";
    public const string Filters = "Filters";
    public const string ClearFilters = "Clear filters";
    public const string Ascending = "Ascending";
    public const string Descending = "Descending";
    public const string SortTitle = "Title";
    public const string SortDateAdded = "Date added";
    public const string SortDateUpdated = "Date updated";
    public const string SortReleaseDate = "Release date";
    public const string SortBooksCount = "Number of books";
    public const string ReadStatus = "Read status";
    public const string Unread = "Unread";
    public const string InProgress = "In progress";
    public const string Read = "Read";
    public const string Genre = "Genre";
    public const string Genres = "Genres";
    public const string Tag = "Tag";
    public const string Tags = "Tags";
    public const string Publisher = "Publisher";
    public const string Language = "Language";
    public const string AgeRating = "Age rating";
    public const string NoResults = "No results.";
    public const string LoadMore = "Load more";
    public const string LoadEarlier = "Show earlier series";
    public const string JumpTo = "Jump to letter";
    public static string SeriesCount(long n) => n == 1 ? "1 series" : $"{n.ToString("N0", CultureInfo.InvariantCulture)} series";
    public static string BooksCount(long n) => n == 1 ? "1 book" : $"{n.ToString("N0", CultureInfo.InvariantCulture)} books";
    public static string UnreadBadge(int n) => $"{n} unread";
    public static string PagesCount(int n) => n == 1 ? "1 page" : $"{n} pages";
    public static string CoverOf(string title) => "Cover of " + title;
    public static string SeriesOf(string title) => "Series: " + title;

    // series and book
    public const string Status = "Status";
    public const string Summary = "Summary";
    public const string Links = "Links";
    public const string AlternateTitles = "Alternate titles";
    public const string Authors = "Authors";
    public const string ReleaseDate = "Release date";
    public const string ReadingDirection = "Reading direction";
    public const string StartReading = "Read";
    public const string Continue = "Continue";
    public const string ReadAgain = "Read again";
    public const string ReadFromStart = "Read from start";
    public const string MarkRead = "Mark as read";
    public const string MarkUnread = "Mark as unread";
    public const string EditMetadata = "Edit metadata";
    public const string EditDetails = "Edit details";
    public const string AddToCollection = "Add to collection";
    public const string AddToReadList = "Add to read list";
    public const string Download = "Download";
    public const string PreviousBook = "Previous book";
    public const string NextBook = "Next book";
    public const string InCollections = "In collections";
    public const string InReadLists = "In read lists";
    public const string Pages = "Pages";
    public const string Size = "Size";
    public const string Format = "Format";
    public const string File = "File";
    public const string Number = "Number";
    public const string Progress = "Progress";
    public const string Isbn = "ISBN";
    public const string TotalBooks = "Total books";
    public const string Title = "Title";
    public const string SortTitleField = "Sort title";
    public const string GridView = "Grid view";
    public const string ListView = "List view";
    public static string ProgressText(int page, int pages) => $"Page {page} of {pages}";
    public static string ReadOf(int read, int total) => $"{read} of {total} read";
    public static string MediaStatus(string status) => status switch
    {
        "READY" => "Ready",
        "ERROR" => "Error",
        "UNSUPPORTED" => "Unsupported",
        "OUTDATED" => "Outdated",
        _ => "Not analyzed yet",
    };
    public static string SeriesStatus(string status) => status switch
    {
        "ENDED" => "Ended",
        "ABANDONED" => "Abandoned",
        "HIATUS" => "Hiatus",
        _ => "Ongoing",
    };
    public static string Direction(string komga) => komga switch
    {
        "LEFT_TO_RIGHT" => "Left to right",
        "RIGHT_TO_LEFT" => "Right to left (manga)",
        "VERTICAL" => "Vertical",
        "WEBTOON" => "Webtoon",
        _ => "Not set",
    };
    public static string Role(string role) => role.Length == 0 ? role : char.ToUpperInvariant(role[0]) + role[1..];
    public const string NotReadable = "This book cannot be read in the browser yet.";
    public const string NoPageStreaming = "Your account may not read pages (it lacks the page streaming role); ask an admin.";
    public static string NotReadableReason(string status) =>
        status != "READY" ? $"Media status: {MediaStatus(status)}." : "The book has no pages.";

    // PDF and EPUB
    public const string TextBookNote = "This is a text book; download it to read.";
    public const string TextPdfNote = "This PDF is mostly text. Its pages are shown as images, which suits comics better than text.";
    public const string DownloadCbz = "Download as CBZ";
    public const string PrepareCbz = "Prepare CBZ download";
    public const string CbzFailed = "The conversion to CBZ failed.";
    public const string ConvertedNote = "The server converted this book to CBZ and stored it in the library's write folder: pages and CBZ downloads come from it. The original file is unchanged.";

    /// <summary>The conversion state of a solid archive, shown in its format line: "Solid archive (converted)"</summary>
    public static string SolidState(string? state) => state switch
    {
        "ready" => "converted",
        "queued" => "waiting for conversion",
        "running" => "converting",
        "failed" => "conversion failed, read from the original",
        _ => "not converted",
    };
    public static string Converting(int done, int total) => total > 0 ? $"Converting to CBZ: {done} of {total} pages…" : "Converting to CBZ…";

    /// <summary>The format line of a book: "Comic archive", "PDF (comic)", "Book (text)" …</summary>
    public static string FormatName(MediaDto media) => (media.MediaProfile, media.ContentKind) switch
    {
        ("DIVINA", _) when media.MediaType == "application/x-acbf+xml" => "ACBF",
        ("DIVINA", _) when media.Solid => "Solid archive",
        ("DIVINA", _) => "Comic archive",
        ("PDF", "COMIC") => "PDF (comic)",
        ("PDF", "TEXT") => "PDF (text)",
        ("PDF", _) => "PDF",
        ("EPUB", "TEXT") => "Book (text)",
        ("EPUB", "COMIC") => "EPUB (comic)",
        ("EPUB", _) => "EPUB",
        _ => media.MediaType,
    };

    // editors
    public const string Save = "Save";
    public const string Cancel = "Cancel";
    public const string Close = "Close";
    public const string Delete = "Delete";
    public const string Create = "Create";
    public const string Edit = "Edit";
    public const string Rename = "Rename";
    public const string Name = "Name";
    public const string Locked = "Locked (keep on rescan)";
    public const string LockField = "Lock";
    public const string Saved = "Saved.";
    public const string OnePerLine = "One per line";
    public const string LinksHint = "One per line: label | https://…";
    public const string AlternateTitlesHint = "One per line: label | title";
    public const string AuthorsHint = "One per line: name | role (writer, penciller, inker, colorist, letterer, cover, editor, translator)";
    public const string ConfirmDelete = "Delete for good?";
    public const string Ordered = "Manual order";
    public const string MoveUp = "Move up";
    public const string MoveDown = "Move down";
    public const string Remove = "Remove";
    public const string NewCollection = "New collection";
    public const string NewReadList = "New read list";
    // Shelves and labels
    public const string Shelves = "Shelves";
    public const string ShelvesButton = "Shelves";
    public const string NewShelf = "New shelf";
    public const string NewShelfHint = "A new shelf shows every series with the shelf's name as a label.";
    public const string ShelfPickHint = "Put this series on a shelf. It gets the shelf's first label.";
    public const string ShelfLeftOut = "The series has a label this shelf leaves out, so it is still not on the shelf.";
    public const string Removed = "Removed.";
    public const string Deleted = "Deleted.";
    public const string Labels = "Labels";
    public const string LabelsHint = "One label per line or separated by commas. Shelves show series by their labels; labels also work in search filters.";
    public const string UserSees = "Sees";
    public const string SeesEverything = "Everything in the libraries above";
    public const string SeesOnlyShelves = "Only these shelves";
    public const string SeesOnlyShelvesHint = "The user sees only series on the ticked shelves, in the libraries above, also in the StripWolf app.";
    public const string NoShelvesYetHint = "No shelves yet. Make one on the Shelves page.";
    public const string PickAShelf = "Tick at least one shelf, or let the user see everything.";
    public const string ShelfLabelsAny = "Shows series with any of these labels";
    public const string ShelfLabelsAnyHint = "One label per line or separated by commas. Putting a series on the shelf gives it the first one.";
    public const string ShelfLabelsNone = "But not with these labels";
    public const string ShelfLabelsNoneHint = "Optional. A series with one of these labels stays off the shelf.";
    public const string ShelfLibrariesHint = "Only from these libraries. Tick none for all libraries.";
    public const string ShelfNeedsLabel = "A shelf needs at least one label to show.";
    public const string ShelfLabelBoth = "A label cannot be both shown and left out.";
    public const string NoShelves = "No shelves for you yet.";
    public const string NoShelvesAdmin = "No shelves yet. A shelf shows series by their labels; give it to users to limit what they see.";
    public const string TakeOffShelf = "Take off the shelf";
    public const string EmptyShelfAdmin = "Nothing on this shelf yet. Put series on it from their page, or give series one of its labels.";
    public const string GoneFromDisk = "Gone from disk";
    public const string GoneFromDiskHint = "Series of this shelf that were deleted for good. When one of their files is back on disk and hashed, the series gets its labels again by itself.";
    public const string Forget = "Forget";
    public static string GoneLine(string library, int books, DateTime gone) =>
        (library.Length > 0 ? library + " · " : "") + (books == 0 ? "no file known by hash, cannot come back by itself" : books == 1 ? "1 file known" : $"{books} files known") + " · gone " + Date(gone);
    public static string ShowAllSeries(int count) => $"Show all {count}";
    public static string ShelfGivenTo(int users) => users switch
    {
        0 => "Not given to any user.",
        1 => "Given to 1 user.",
        _ => $"Given to {users} users.",
    };
    public static string ShelfRule(IReadOnlyList<string> any, IReadOnlyList<string> none) =>
        none.Count == 0 ? $"Labels: {string.Join(", ", any)}." : $"Labels: {string.Join(", ", any)}, but not {string.Join(", ", none)}.";
    public const string NoCollections = "No collections yet. Add series from their page.";
    public const string NoReadLists = "No read lists yet. Add books from their page.";
    public const string Added = "Added.";
    public const string CreateAndAdd = "Create and add";
    public const string OrPickExisting = "Or add to an existing one:";
    public const string AlreadyContains = "already contains it";

    // reader
    public const string Reader = "Reader";
    public const string BackToSeries = "Back";
    public const string Back = "Back";
    public const string Settings = "Settings";
    public const string ReadingMode = "Reading mode";
    public const string ModeSingle = "Single page";
    public const string ModeDouble = "Double page";
    public const string ModeContinuous = "Continuous (webtoon)";
    public const string Direction_ = "Direction";
    public const string DirLtr = "Left to right";
    public const string DirRtl = "Right to left";
    public const string DirVertical = "Vertical";
    public const string Fit = "Fit";
    public const string FitScreen = "Screen";
    public const string FitWidth = "Width";
    public const string FitHeight = "Height";
    public const string FitOriginal = "Original";
    public const string Background = "Background";
    public const string BgBlack = "Black";
    public const string BgGray = "Gray";
    public const string BgWhite = "White";
    public const string CoverAlone = "Show cover alone";
    public const string SkipAds = "Skip advertisements";
    public const string Bookmarks = "Bookmarks";
    public const string ShowThumbnails = "Show page thumbnails";
    public const string Fullscreen = "Fullscreen";
    public const string GoToPage = "Go to page";
    public const string Go = "Go";
    public const string PageSlider = "Page";
    public const string Shortcuts = "Keyboard shortcuts";
    public static string ResetZoom(int percent) => $"Zoomed to {percent} %: show the whole page";
    public const string EndOfBook = "You finished this book.";
    public const string StartOfBook = "This is the first page.";
    public const string NoNextBook = "This was the last book.";
    public const string NoPreviousBook = "There is no previous book.";
    public const string ReadNext = "Read next";
    public const string ReadPrevious = "Read previous";
    public const string ImageFailed = "This page could not be loaded.";
    public static string PageAlt(int page) => $"Page {page}";
    public static string PageThumb(int page) => $"Go to page {page}";
    public static readonly (string Keys, string What)[] ShortcutList =
    [
        ("→ ← / Space, Shift+Space / PgDn, PgUp", "Next / previous page (arrows follow the reading direction)"),
        ("Home / End", "First / last page"),
        ("Tap or click left / right third", "Previous / next page"),
        ("Tap or click centre, M", "Show or hide the toolbar"),
        ("Double tap or double click", "Zoom in there / back to the whole page"),
        ("Pinch, Ctrl+wheel, + / −", "Zoom in or out (single and double page)"),
        ("Drag, wheel, ↓ ↑ / Space while zoomed", "Move around the page (a swipe at its edge turns it)"),
        ("0", "Whole page again"),
        ("F", "Fullscreen"),
        ("D", "Single / double page"),
        ("C", "Continuous scroll on/off"),
        ("R", "Change reading direction"),
        ("W", "Change fit"),
        ("G", "Go to page"),
        ("B", "Bookmarks"),
        ("Esc", "Close the reader"),
    ];

    /// <summary>Short label of a ComicInfo page type (thumbnail strip, details)</summary>
    public static string PageType(string type) => type switch
    {
        "FrontCover" => "Cover",
        "InnerCover" => "Inner cover",
        "Roundup" => "Recap",
        "Story" => "Story",
        "Advertisement" => "Ad",
        "Editorial" => "Editorial",
        "Letters" => "Letters",
        "Preview" => "Preview",
        "BackCover" => "Back cover",
        "Deleted" => "Deleted",
        _ => "Other",
    };

    // book details from ComicInfo
    public const string Details = "Details";
    public const string Characters = "Characters";
    public const string Teams = "Teams";
    public const string Locations = "Locations";
    public const string MainCharacterOrTeam = "Main character or team";
    public const string Imprint = "Imprint";
    public const string BookFormat = "Format (ComicInfo)";
    public const string StoryArc = "Story arc";
    public const string SeriesGroup = "Series group";
    public const string AlternateSeries = "Alternate series";
    public const string Volume = "Volume";
    public const string IssueCount = "Issues in series";
    public const string CommunityRating = "Community rating";
    public static string Rating(decimal rating) => rating.ToString("0.##", CultureInfo.InvariantCulture) + " / 5";
    public const string BlackAndWhite = "Black and white";
    public const string Manga = "Manga";
    public static string YesNo(string value) => value switch
    {
        "Yes" => "Yes",
        "No" => "No",
        "YesAndRightToLeft" => "Yes, right to left",
        _ => "Unknown",
    };
    public const string Notes = "Notes";
    public const string Review = "Review";
    public const string ScanInformation = "Scan information";
    public const string DeclaredPages = "Pages (ComicInfo)";
    public const string Gtin = "GTIN";
    public static string BooksWith(string kind, string value) => kind switch
    {
        "character" => $"Books with the character “{value}”",
        "team" => $"Books with the team “{value}”",
        _ => $"Books set in “{value}”",
    };

    // search
    public static string SearchResults(string q) => $"Results for “{q}”";
    public const string SearchHint = "Type at least two characters.";
    public const string SeeAllResults = "See all results";

    // account and admin
    public const string ChangePassword = "Change password";
    public const string PasswordChanged = "Password changed.";
    public const string ApiKeys = "API keys";
    public const string ApiKeysIntro = "API keys let apps such as the StripWolf client sign in without your password. Paste the key into StripWolf's server settings.";
    public const string ApiKeyComment = "Name (e.g. the device)";
    public const string CreateApiKey = "Create API key";
    public const string NewApiKey = "Your new API key";
    public const string NewApiKeyHint = "Copy it now: it is shown only once. StripWolf sends it as X-API-Key.";
    public const string Copy = "Copy";
    public const string Copied = "Copied.";
    public const string CopyFailed = "Copy failed; select the key and copy it manually.";
    public const string NoApiKeys = "No API keys yet.";
    public const string Created = "Created";
    public const string Roles = "Roles";
    public const string RoleAdmin = "Administrator";
    public const string RoleDownload = "Download files";
    public const string RoleStreaming = "Page streaming";
    public const string RoleKoboSync = "Kobo sync";
    public const string RoleKoreaderSync = "KOReader sync";
    public const string RoleUpload = "Upload comics";
    public const string RoleBookReplace = "Replace books";
    public const string RoleBookReplaceHint = "Upload a file that takes the place of an existing book. The original is never changed or deleted, only hidden. Needs Upload comics.";
    public const string RoleServerSync = "Sync to other servers";
    public const string RoleServerSyncHint = "Another StripWolf Server may copy book files from the libraries this user can see, with this user's API key, but only from libraries shared on the Sync page.";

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
        _ => role,
    };
    public const string LibraryAccess = "Library access";
    public const string AllLibrariesAccess = "All libraries (including future ones)";
    public const string NewUser = "New user";
    public const string ResetPassword = "Reset password";
    public const string You = "you";
    public const string NewLibrary = "New library";
    public const string Root = "Root folder";
    public const string RootHint = "A folder inside the server container, e.g. /comics";
    public const string BrowseFolders = "Browse";
    public const string BrowseFoldersLabel = "Pick the folder on the server";
    public const string FolderPickerTop = "Top level";
    public const string FolderPickerUp = "Up one folder";
    public const string FolderPickerUse = "Use this folder";
    public const string FolderPickerEmpty = "No folders here.";
    public const string FolderPickerLoading = "Loading folders…";
    public const string FolderPickerNoPermission = "no permission";
    public const string FolderPickerNoPermissionHint = "The server is not allowed to read this folder: give the user the server runs as read access (on a Synology: in the shared folder's permissions).";
    public const string FolderPickerTruncated = "Only the first 2,000 entries are shown.";
    public static string FolderPickerTitle(string what) => "Pick the " + what;
    public const string Scan = "Scan";
    public const string ScanDeep = "Deep scan";
    public const string Analyze = "Analyze";
    public const string RefreshMetadata = "Refresh metadata";
    public const string EmptyTrash = "Empty trash";
    public const string TaskQueued = "Task queued.";
    public const string ScanInterval = "Scan interval";
    public const string ScanOnStartup = "Scan on startup";
    public const string ScanFormats = "Formats";
    public const string ImportOptions = "Metadata import";
    public const string ImportComicInfoBook = "ComicInfo: book metadata";
    public const string ImportComicInfoSeries = "ComicInfo: series metadata";
    public const string ImportComicInfoCollection = "ComicInfo: collections (SeriesGroup)";
    public const string ImportComicInfoReadList = "ComicInfo: read lists (StoryArc, AlternateSeries)";
    public const string ImportComicInfoSeriesAppendVolume = "ComicInfo: append volume to series title";
    public const string ImportLocalArtwork = "Local artwork (cover files)";
    public const string ImportBarcodeIsbn = "ISBN from the barcode on the back cover";
    public const string ImportBarcodeIsbnHint = "Books without an ISBN in their ComicInfo.xml get the one printed as a barcode on their last page. Runs in the background after scans and conversions, one book at a time.";
    public const string ImportOcrIsbn = "ISBN from the imprint page (text recognition)";
    public const string ImportOcrIsbnHint = "Books still without an ISBN after the barcode search: the first pages after the cover and the last before the back cover that hold only text (the imprint, with publisher, credits and ISBN) are read by text recognition (OCR) on the server. Nothing is sent anywhere. Takes about a second per text page (longer on a small NAS) and about 200 MB of memory while it runs, in the background at the lowest priority.";
    public const string LookupIsbnMetadata = "Fill in book details by ISBN (online)";
    public const string LookupIsbnMetadataHint = "Books with an ISBN get their empty details (title, summary, number, date, authors, the series' publisher and language) from the national library of the ISBN's country (Germany, France, the Netherlands, the US), Open Library and Google Books. Sends only the ISBNs; details from ComicInfo.xml and your edits always win. Runs in the background.";
    public const string LookupIsbn = "Fill in by ISBN";
    public const string LookupIsbnHint = "Fill the empty details of this book by its ISBN from the national library of its country (Germany, France, the Netherlands, the US), Open Library and Google Books. Details that are already there stay.";

    /// <summary>The toast after looking up one book by its ISBN; <paramref name="unavailable"/> replaces "a catalogue could not be reached" by which one and why</summary>
    public static string IsbnLookupResult(string? result, IReadOnlyList<string> fields,
        IReadOnlyList<StripWolf.Server.Contracts.StripWolf.IsbnUnavailableCatalogueDto>? unavailable = null)
    {
        var text = IsbnLookupResultText(result, fields);
        if (result is "PARTIAL" or "FAILED" && unavailable is { Count: > 0 })
        {
            var cut = text.IndexOf("A catalogue could not be reached", StringComparison.Ordinal);
            text = (cut >= 0 ? text[..cut] : text + ". ") + IsbnUnavailable(unavailable);
        }
        return text.Trim();
    }

    private static string IsbnLookupResultText(string? result, IReadOnlyList<string> fields) => result switch
    {
        "APPLIED" when fields.Count > 0 => "Filled in: " + string.Join(", ", fields.Select(IsbnLookupField)),
        "APPLIED" => "Found, but every detail it knows is already filled in",
        "NONE" => "No catalogue knows this ISBN",
        "FAILED" => "A catalogue could not be reached; it is tried again later",
        "PARTIAL" when fields.Count > 0 => "Filled in: " + string.Join(", ", fields.Select(IsbnLookupField)) + ". A catalogue could not be reached; it is tried again later",
        "PARTIAL" => "Found, but every detail it knows is already filled in. A catalogue could not be reached; it is tried again later",
        _ => "This book has no ISBN",
    };

    public const string FromCatalogues = "From catalogues";
    public const string FromCataloguesHint = "Which online catalogue each detail came from, by the book's ISBN";

    /// <summary>"Title, summary: Google Books · Authors: Deutsche Nationalbibliothek (2026-12-12)"</summary>
    public static string IsbnLookupOrigin(StripWolf.Server.Contracts.StripWolf.BookIsbnLookupDto lookup)
    {
        var groups = lookup.Fields.Where(f => f.Field != "links")
            .GroupBy(f => f.Sources.Count == 0 ? "" : string.Join(" + ", f.Sources.Select(CatalogueName)))
            .Select(g => (g.Key.Length == 0 ? "" : g.Key + ": ") + Capitalized(string.Join(", ", g.Select(f => IsbnLookupField(f.Field)))))
            .ToList();
        var text = lookup.Result switch
        {
            "NONE" => "No catalogue knows this ISBN",
            "FAILED" => "A catalogue could not be reached; tried again later",
            _ when groups.Count == 0 => "Nothing filled in (the details were already there)",
            _ => string.Join(" · ", groups),
        };
        if (lookup.Result is "PARTIAL" or "FAILED" && lookup.Unavailable.Count > 0)
        {
            text = (lookup.Result == "FAILED" ? "" : text + " (" + Date(lookup.LookedUpDate) + ") · ") + IsbnUnavailable(lookup.Unavailable);
            return text;
        }
        if (lookup.Result == "PARTIAL")
        {
            text += " · a catalogue could not be reached; tried again later";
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
                CatalogueName(u.Source) + " used up its daily quota (an API key raises it, see docs/isbn-lookup.md); asked again" + After(u.Until),
            "RATE_LIMITED" => CatalogueName(u.Source) + " asked to wait; asked again" + After(u.Until),
            _ => CatalogueName(u.Source) + " could not be reached" + (string.IsNullOrWhiteSpace(u.Problem) ? "" : " (" + u.Problem + ")") + "; tried again later",
        }));

    private static string After(DateTimeOffset? until) =>
        until is { } at ? " after " + at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : " later";

    private static string Capitalized(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The name of an online catalogue of the ISBN lookup</summary>
    public static string CatalogueName(string source) => source switch
    {
        "DNB" => "Deutsche Nationalbibliothek",
        "BNF" => "Bibliothèque nationale de France",
        "KB" => "KB (Netherlands)",
        "LOC" => "Library of Congress",
        "OPENLIBRARY" => "Open Library",
        "GOOGLEBOOKS" => "Google Books",
        _ => source,
    };

    public const string OnlineCatalogues = "Online catalogues (ISBN lookup)";
    public const string OnlineCataloguesHint = "How each catalogue has answered since the server started. A catalogue that keeps failing or gives unreadable answers may have changed its interface: see docs/isbn-lookup.md.";
    public const string Catalogue = "Catalogue";
    public const string IsbnPrefixes = "ISBNs";
    public const string Answers = "Answers";
    public const string LastFound = "Last found";
    public const string LastProblem = "Last problem";

    public static string CatalogueStatus(string status, DateTimeOffset? blockedUntil) => status switch
    {
        "OK" => "OK",
        "NOT_ASKED" => "Not asked yet",
        "RATE_LIMITED" => "Asked us to wait" + (blockedUntil is { } until ? " until " + DateAndTime(until.UtcDateTime) : ""),
        "FAILING" => "Failing",
        "UNREADABLE" => "Unreadable answers: interface changed?",
        "NOTHING_FOUND" => "Never found anything: worth a look",
        _ => status,
    };

    public static string CatalogueAnswers(StripWolf.Server.Contracts.StripWolf.IsbnCatalogueDto c) =>
        $"{c.Asked} asked: {c.Found} found, {c.NotFound} unknown, {c.Failed} failed{(c.Unreadable > 0 ? $" ({c.Unreadable} unreadable)" : "")}, {c.RateLimited} rate-limited";

    public static string IsbnPrefixList(IReadOnlyList<string> prefixes) => string.Join(", ", prefixes.Select(p => p == "*" ? "others" : p));

    private static string IsbnLookupField(string field) => field switch
    {
        "title" => "title",
        "summary" => "summary",
        "number" => "number",
        "releaseDate" => "release date",
        "authors" => "authors",
        "links" => "links",
        "seriesPublisher" => "series publisher",
        "seriesLanguage" => "series language",
        _ => field,
    };

    public const string ImportEpubBook = "EPUB: book metadata";
    public const string ImportEpubSeries = "EPUB: series metadata";
    public const string EmptyTrashAfterScan = "Empty trash after scan";
    public const string WatchForChanges = "Watch for changes";
    public const string WatchForChangesHint = "New, changed, moved and deleted files are picked up by themselves, without a full scan. "
        + "Changes wait until the folder has been quiet for the settle time, so copies and renames in progress are not imported half-way. "
        + "Keep a scan interval as a safety net: changes made over a network share by another computer may not be noticed.";
    public const string WatchSettleSeconds = "Settle time (seconds)";
    public const string WatchSettleSecondsHint = "How long nothing may change in a folder before its changes are imported (2 to 3600).";
    public const string WatchSettleSecondsRange = "The settle time must be 2 to 3600 seconds.";
    public const string ScanDiskReads = "Books read from disk at once";
    public const string ScanDiskReadsHint = "How many books a scan reads from the disk at the same time (0 to 16). 0 uses the server setting, "
        + "which reads as many as the scan analyzes. Spinning disks can be faster with fewer: try 2 or 1 for a two-disk mirror, and compare the MB/s while a scan runs.";
    public const string ScanDiskReadsRange = "Books read from disk at once must be 0 to 16.";
    public const string ScanForceModifiedTime = "Series time from its newest file";
    public const string SeriesCover = "Series cover";
    public const string HashFiles = "Hash files";
    public const string HashPages = "Find repeated pages";
    public const string HashPagesHint = "Finds pages that recur in many books, such as a scanner's credit page or a publisher's advert, from the checksums the archives store (no extra reading). On the Repeated pages page you mark one once and readers skip it in every book. Files are never changed.";
    public const string AnalyzeDimensions = "Analyze page dimensions";
    public const string Exclusions = "Excluded folder names";
    public const string OneshotsDirectory = "One-shots folder";
    public const string NamingLanguages = "Languages of the file names";
    public const string NamingLanguagesFitsMost = "None ticked: fits most. Names, numbers (Band, Tome, Vol.) and spellings (ue for ü) of every language are recognized. Tick the languages this library uses to avoid mix-ups.";
    public const string NamingLanguagesHint = "Only these languages' number words (Band, Tome, Vol.) and spellings are recognized when names are read from files without ComicInfo.xml.";

    /// <summary>The language codes of <c>LibraryDto.NamingLanguages</c>, in display order (the server's NamingLanguages.All)</summary>
    public static readonly IReadOnlyList<string> NamingLanguageCodes = ["de", "en", "fr", "nl"];

    public static string NamingLanguage(string code) => code switch
    {
        "de" => "German",
        "en" => "English",
        "fr" => "French",
        "nl" => "Dutch",
        _ => code,
    };
    public const string Unavailable = "Unavailable";
    public const string Version = "Version";
    public const string ServerFeatures = "StripWolf features";
    public const string KomgaApi = "Komga-compatible API";
    public const string ServerProcess = "Server";
    public const string ServerMemory = "Memory (RAM)";
    public const string ServerStorage = "Data folder";
    public const string ServerRefresh = "Refresh";
    public const string ServerTrim = "Free memory now";
    public const string ServerTrimmed = "Memory given back.";
    public const string ServerIntro = "What the server uses right now. Looking at this page does not slow a scan down.";
    public const string Uptime = "Running for";
    public const string Runtime = "Runtime";
    public const string Processor = "Processor";
    public const string WorkingSet = "In use";
    public const string WorkingSetHint = "RAM the server process occupies now (resident set: .NET heap, native memory, code)";
    public const string PeakWorkingSet = "Highest so far";
    public const string ManagedHeap = ".NET heap";
    public const string ManagedHeapHint = "Live objects, and in brackets what the garbage collector holds from the system";
    public const string SqliteMemory = "Database cache";
    public const string SqliteMemoryHint = "Memory SQLite holds for its page caches";
    public const string MemoryAvailable = "Available to the server";
    public const string MemoryAvailableHint = "The container's memory limit, else the machine's RAM";
    public const string AfterTrim = "After giving memory back";
    public const string AfterTrimHint = "The working set right after the server last gave memory back: what it needs when idle";
    public const string Threads = "Threads";
    public const string DataFolder = "Location";
    public const string DatabaseFile = "Database";
    public const string DatabaseWalHint = "The database file; in brackets its write-ahead log, which is written back into it regularly";
    public const string ThumbnailsFolder = "Covers";
    public const string PageCacheFolder = "Rendered PDF pages";
    public const string ConvertedCacheFolder = "Converted CBZs";
    public const string UploadsFolder = "Uploads in progress";
    public const string DiskFree = "Free on this disk";
    public static string WithWal(long db, long wal) => wal > 0 ? $"{Bytes(db)} (+ {Bytes(wal)} log)" : Bytes(db);
    public static string HeapAndCommitted(long heap, long committed) => committed > heap ? $"{Bytes(heap)} ({Bytes(committed)} held)" : Bytes(heap);
    public static string CoversSize(long bytes, int files) => $"{Bytes(bytes)} · {files.ToString("N0", CultureInfo.InvariantCulture)} files";
    public static string FreeOf(long free, long total) => total > 0 ? $"{Bytes(free)} of {Bytes(total)}" : "unknown";
    public static string Percent(double value) => value.ToString(value < 10 ? "0.#" : "0", CultureInfo.InvariantCulture) + " %";
    public static string CpuUse(int processors, double average, double? recent, double? recentSeconds) =>
        $"{processors.ToString(CultureInfo.InvariantCulture)} cores · {Percent(average)} on average"
        + (recent is { } r && recentSeconds is { } window ? $" · {Percent(r)} over the last {Duration(window)}" : "");
    public static string RunningSince(double seconds, DateTime startedAt) => $"{UptimeText(seconds)} (since {DateAndTime(startedAt)})";
    public static string UptimeText(double seconds) => seconds >= 86400
        ? $"{Math.Floor(seconds / 86400).ToString(CultureInfo.InvariantCulture)} d {Math.Floor(seconds % 86400 / 3600).ToString(CultureInfo.InvariantCulture)} h"
        : Duration(seconds);
    public static string TrimmedAt(long bytes, DateTime at, int trims) => $"{Bytes(bytes)} ({DateAndTime(at)}, {trims.ToString(CultureInfo.InvariantCulture)}× so far)";
    public const string NotTrimmedYet = "not yet";
    public static string IdleTrimEvery(int seconds) => seconds > 0 ? $"The server gives memory back after {Duration(seconds)} without work." : "Giving memory back when idle is off (StripWolf:IdleTrimSeconds).";
    public static string SizesMeasured(DateTime at) => $"Folder sizes measured {DateAndTime(at)}; they are kept for a minute.";
    public static string Interval(string v) => v switch
    {
        "DISABLED" => "Manual only",
        "HOURLY" => "Every hour",
        "EVERY_12H" => "Every 12 hours",
        "DAILY" => "Daily",
        "WEEKLY" => "Weekly",
        _ => "Every 6 hours",
    };
    public static string Cover(string v) => v switch
    {
        "FIRST_UNREAD_OR_FIRST" => "First unread, else first",
        "FIRST_UNREAD_OR_LAST" => "First unread, else last",
        "LAST" => "Last book",
        _ => "First book",
    };

    // writable libraries and uploads
    public const string Writable = "Root is writable";
    public const string WritableHint = "StripWolf may change files in the root folder itself: without a write folder, uploads and converted CBZ files go into the root, and the Duplicates page may delete copies there. Leave it off for folders it must never change; the server then only reads them.";
    public const string WritePath = "Write folder";
    public const string WritePathPlaceholder = "/library-extra/comics (optional)";
    public const string WritePathHint = "An extension of this library outside its root, for read-only libraries: uploads and the CBZ files the server converts are stored here, and the root is never touched. Uploaded books appear in this library (a folder with the same path as a series folder joins that series); converted CBZ files stay hidden in .stripwolf-converted and are used for the book they were made from. The server must be able to write there (in Docker, a writable volume).";
    public const string ReadOnly = "Read-only";
    public const string ReadOnlyHint = "StripWolf never changes files in this library";
    public const string WritableBadge = "Writable";
    public const string ConvertLegend = "PDF, EPUB and solid archives";
    public const string ConvertToCbz = "Convert PDFs and comic EPUBs to CBZ";
    public const string ConvertToCbzHint = "After each scan the server converts them, one at a time in the background, and stores each CBZ in the write folder. The book stays the same book in its series (same read progress, metadata and collections); its pages and CBZ downloads then come from the CBZ. Originals are never changed or deleted.";
    /// <summary>Where the CBZs of the library being edited go (write folder as typed, writable root)</summary>
    public static string ConvertPlace(string writePath, bool writable) =>
        writePath.Length > 0 ? $"The CBZ files are stored in {writePath}/.stripwolf-converted."
        : writable ? "The CBZ files are stored in the root, in its hidden .stripwolf-converted folder."
        : "Set a write folder above to store the CBZ files. Without one the server converts only into its conversion cache (when a book is read, or after each scan when it converts on scan).";
    public const string ConvertTextBooks = "Convert text PDFs too";
    public const string ConvertTextBooksHint = "PDFs that are mostly text become images of their pages. Text EPUBs are never converted.";
    public const string ConvertSolidArchives = "Convert solid CBR and CB7 archives to CBZ";
    public const string ConvertSolidArchivesHint = "Solid RAR and 7z archives must be unpacked from the start for every page, which is slow; the server converts them once in the background (in the write folder with the option above, otherwise in its conversion cache). Originals are never changed.";
    public const string ConvertNeedsTarget = "Converting to CBZ needs a place for the CBZ files: set a write folder, or make the root writable.";
    public const string Upload = "Upload";
    public const string UploadTitle = "Upload comics";
    public const string UploadIntro = "Add CBZ, CBR, CB7, CBT, PDF or EPUB files to a library. They are stored in its write folder (or its root, when that is writable). Uploads keep running while you browse; do not close the tab until they are done.";
    public const string UploadNoLibrary = "There is no library you can upload to. An administrator can give a library a write folder in Manage libraries.";
    public const string UploadNotAllowed = "Uploading needs the Upload role. Ask an administrator.";
    public const string UploadLibrary = "Library";
    public const string UploadSeries = "Series folder";
    public const string UploadSeriesHint = "An existing folder or a new name. Empty: the files become one-shots.";
    public const string UploadSeriesKeep = "Empty: the series folder of the original";
    public const string UploadDrop = "Drop comic files here";
    public const string UploadPick = "Choose files…";
    public const string UploadPickOne = "Choose the new file…";
    public const string QueueHeading = "Queue";
    public const string UploadQueueEmpty = "No uploads yet.";
    public const string ClearFinished = "Clear finished";
    public const string Pause = "Pause";
    public const string Resume = "Resume";
    public static string UploadStateName(UploadState state) => state switch
    {
        Services.UploadState.Queued => "Waiting",
        Services.UploadState.Uploading => "Uploading",
        Services.UploadState.Paused => "Paused",
        Services.UploadState.Verifying => "Checking the file…",
        Services.UploadState.Done => "Done",
        _ => "Failed",
    };
    public static string UploadProgress(long sent, long size) => $"{Bytes(sent)} of {Bytes(size)}";
    public const string OpenBook = "Open book";
    public const string UploadUnsupported = "Unsupported format: only CBZ, CBR, CB7, CBT, PDF and EPUB files can be uploaded.";
    public const string UploadEmpty = "The file is empty.";
    public static string UploadLimit(long max) => $"Up to {Bytes(max)} per file.";
    public static string UploadTooLarge(long max) => $"Too large: files are limited to {Bytes(max)}.";
    public const string UploadFileGone = "The file is no longer available in this tab (the page was reloaded). Choose it again.";
    public const string UploadExpired = "The upload expired on the server. Retry starts it again.";
    public const string UploadLeaving = "Uploads are still running.";

    /// <summary>A clear reason for a refused upload; the server's message adds the details</summary>
    public static string UploadError(System.Net.HttpStatusCode status, string message)
    {
        var reason = (int)status switch
        {
            0 => ErrorNetwork,
            400 => "The request was refused",
            401 => "You are signed out",
            403 => "Not allowed",
            404 => "Not found (the library, book or upload no longer exists)",
            409 => "Conflict",
            411 or 413 => "Too large",
            415 => "Unsupported format",
            422 => "The file is damaged or unsafe",
            429 => "Too many uploads at once; retry when one is done",
            507 => "Not enough free space on the server",
            >= 500 => "Server error",
            _ => "Refused",
        };
        return string.IsNullOrWhiteSpace(message) || message.StartsWith(((int)status).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            ? reason.TrimEnd('.') + "."
            : reason.TrimEnd('.') + ": " + message.TrimEnd('.') + ".";
    }

    public static string Bytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
        < 1024L * 1024 * 1024 => (bytes / 1024d / 1024).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
        _ => (bytes / 1024d / 1024 / 1024).ToString("0.##", CultureInfo.InvariantCulture) + " GB",
    };

    // book files
    public const string ReplaceFile = "Replace with another file…";
    public const string DeleteFile = "Delete file";
    public const string DeleteFileTitle = "Delete this file?";
    public static string DeleteFileMessage(string file) => $"{file} is deleted from the server's disk, with its read progress. This cannot be undone.";
    public const string FileDeleted = "File deleted.";
    public const string ReplaceTitle = "Replace with another file?";

    /// <summary>What replacing does, in one place for the confirm dialog and the upload page</summary>
    public const string ReplaceExplained = "The original file is never changed or deleted: it is only hidden, and the new file takes its place in the series with its details and read progress. Deleting the new file brings the original back.";
    public static string ReplaceMessage(string title, string file) => $"{file} takes the place of “{title}”. {ReplaceExplained}";
    public const string ReplaceConfirm = "Replace";
    public static string Replacing(string title) => $"Replacing “{title}” with another file";
    public const string SupersedesNote = "Replaces";
    public const string SupersedesHiddenNote = "which is hidden while this book exists; its file is unchanged.";
    public const string ShowOriginal = "Show the original";
    public const string SupersededNote = "This book is hidden: it was replaced by";
    public const string SupersededFileNote = "Its file is unchanged.";
    public const string ShowReplacement = "Show the replacement";
    public const string UploadedOn = "Uploaded";

    public static string Date(DateTime value) => value == default ? "" : value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    // connecting the StripWolf app (account)
    public const string ConnectApp = "Connect the StripWolf app";
    public const string ConnectAppIntro = "Scan the QR code with the StripWolf app, or type the short code in the app. The app gets its own API key for this account; you can revoke it below at any time.";
    public const string ServerAddress = "Server address for the app";
    public const string ServerAddressHint = "The address your phone uses to reach this server. Change it if the app connects from elsewhere, e.g. through a VPN or a domain.";
    public const string DeviceNameOptional = "Device name (optional)";
    public const string DeviceNamePlaceholder = "e.g. Pixel 9";
    public const string ShowQrCode = "Show QR code";
    public const string NewCode = "New code";
    public const string QrCodeLabel = "QR code for the StripWolf app";
    public const string ScanWithApp = "Scan this code with your phone's camera to open the StripWolf app.";
    public const string OrTypeCode = "Or type this code in the app:";
    public static string PairingFor(string url) => $"Connects to {url}";
    public static string ExpiresIn(TimeSpan left) => left <= TimeSpan.Zero
        ? "Expired"
        : $"Expires in {(int)left.TotalMinutes}:{left.Seconds.ToString("00", CultureInfo.InvariantCulture)}";
    public const string CodeExpired = "This code has expired or was replaced. Make a new one.";
    public static string Connected(string? device) => $"Connected: StripWolf on {device ?? "your device"}";
    public static string PairingWarning(string code) => code switch
    {
        "LOCALHOST" => "This address only works on this computer. Enter the address your phone uses.",
        "PRIVATE_NETWORK" => "A home-network address: the app connects only from that network or through your VPN.",
        "PLAIN_HTTP" => "Not encrypted (http): the app's key would travel in clear text. Prefer https.",
        _ => code,
    };
    // signing in a browser on another device with a code (account, /code)
    public const string SignInOtherDevice = "Sign in on another device";
    public const string SignInOtherDeviceIntro = "Sign in a tablet or another computer in its browser without typing your password: show a QR code here and scan it with the other device's camera, or type the short code there. The code works once and only for a few minutes.";
    public const string OtherDeviceAddress = "Server address for the other device";
    public const string OtherDeviceAddressHint = "The address the other device uses to reach this server, as it would type it in its browser.";
    public const string OtherDevicePlaceholder = "e.g. Living-room tablet";
    public const string SignInQrCodeLabel = "QR code to sign in on another device";
    public const string ScanWithCamera = "Scan this code with the other device's camera and open the link.";
    public static string OrOpenAndType(string url) => $"Or open {url}/{StripWolf.Server.Contracts.StripWolf.PairingAddress.SignInPath} there and type:";
    public static string SignedInOn(string? device) => $"Signed in on {device ?? "the other device"}";
    public const string SignOutOtherDeviceHint = "To sign that device out again, use \"Sign out everywhere\" below or change your password.";
    public static string BrowserPairingWarning(string code) => code switch
    {
        "LOCALHOST" => "This address only works on this computer. Enter the address the other device uses.",
        "PRIVATE_NETWORK" => "A home-network address: the other device signs in only from that network or through your VPN.",
        "PLAIN_HTTP" => "Not encrypted (http): the sign-in and everything you read travel in clear text. Fine at home, prefer https elsewhere.",
        _ => code,
    };
    public const string SignOutEverywhere = "Sign out everywhere";
    public const string SignOutEverywhereIntro = "Ends every browser session of your account, on this and every other device, and cancels unused sign-in codes. API keys (the StripWolf app) keep working; revoke them above.";
    public const string SignOutEverywhereConfirm = "Sign out of every browser and device, this one included?";
    public const string SignInWithCode = "Sign in with a code";
    public const string SignInWithCodeIntro = "On a device where you are signed in, open Account › \"Sign in on another device\" and show a code. Scan its QR code with this device's camera, or type the short code here.";
    public const string SignInWithCodeLink = "Sign in with a code from another device";
    public const string CodeFromQr = "Code from the QR code";
    public const string ShortCodeLabel = "Code";
    public const string ShortCodePlaceholder = "XXXX-XXXX";
    public const string KeepSignedIn = "Keep me signed in on this device";
    public const string InvalidSignInCode = "This code is wrong, was already used or has expired. Show a new one on the other device.";
    public const string SignInWithPassword = "Sign in with email and password";
    public const string LastUsed = "Last used";
    public const string Never = "never";

    // conversions (administration)
    public const string Conversions = "Conversions";
    public const string ConversionsIntro = "PDFs, comic EPUBs and solid RAR and 7z archives are converted to CBZ in the background, one at a time, after each scan: into the library's write folder when it has one, otherwise ahead of time into the server's conversion cache. Readers always come first.";
    public const string ConvertOnScanOff = "Conversion after scans is off (StripWolf:ConvertOnScan); books are converted when they are first read or downloaded as CBZ.";
    public static string NotPreConverted(int n) => (n == 1 ? "1 book" : $"{n} books") + " not pre-converted: the conversion cache is full; raise ConvertedCacheMaxBytes or give the library a write folder. They are converted when first read.";
    public static string ConversionsPaused(string folder, long free, long needed) =>
        $"Conversions are paused: not enough free disk space in {folder} ({Bytes(free)} free, the next book needs {Bytes(needed)} including the reserve, StripWolf:ConversionReserveBytes). Nothing fails meanwhile; they go on by themselves once there is room again.";
    // pausing the background work (administration)
    public const string PauseBackground = "Pause scans and conversions";
    public const string PauseBackgroundHint = "Stops library scans, imports (hashing, barcodes, OCR, ISBN lookups) and conversions to CBZ before their next book, until you resume them, also across restarts. Reading is not paused.";
    public const string ResumeBackground = "Resume";
    public const string BackgroundPausedToast = "Scans, imports and conversions are paused.";
    public const string BackgroundResumedToast = "Scans, imports and conversions go on.";
    public static string BackgroundPaused(DateTime since) =>
        $"Scans, imports and conversions are paused since {DateAndTime(since)}. New work waits in the queue and everything goes on where it stopped once you resume; reading is not affected.";
    public const string ConversionNow = "Now";
    public const string ConversionIdle = "Nothing to convert right now.";
    public static string ConversionWaiting(int n) => n switch { 0 => "No book is waiting.", 1 => "1 book is waiting.", _ => $"{n} books are waiting." };
    public static string PagesOf(int done, int total) => $"{done} of {total} pages";
    public const string ConvertedCache = "Conversion cache";
    public const string ConvertedAhead = "Converted ahead of time";
    public const string ConvertedCacheHint = "CBZs made for reading PDFs, EPUBs and solid RAR/7z archives of libraries without a write folder (StripWolf:ConvertedCacheMaxBytes; the least recently used go first). CBZs stored in a library's write folder are not in it";
    public const string ConvertedAheadHint = "The part of the cache made right after a scan (StripWolf:ConvertOnScan): kept until the book changes, at most this share of the cache";
    public static string BytesOf(long used, long max) => $"{Bytes(used)} of {Bytes(max)}";
    public const string ConversionNext = "Up next";
    public const string ConvertNow = "Convert now";
    public const string ConversionFailures = "Failed conversions";
    public const string ConversionNoFailures = "No conversion failed.";
    public const string UnknownBook = "(book gone)";
    public static string ConversionQueuedToast(string name) => $"{name} is converted next";
    public static string ConversionSource(string source) => source switch
    {
        "SOLID_RAR" => "Solid RAR",
        "SOLID_7Z" => "Solid 7z",
        "ACBF" => "ACBF",
        _ => source,
    };
    public static string ConversionKind(string kind) => kind switch
    {
        "LIBRARY" => "Into the library",
        "AHEAD_OF_TIME" => "Ahead of time",
        "ON_DEMAND" => "On request",
        _ => kind,
    };
    public const string ConversionHistory = "History";
    public const string ConversionHistoryEmpty = "No book was converted yet.";
    public const string ConversionHistoryHint = "The latest 2,000 finished conversions: what was converted, why, where the CBZ went and how long it took";
    public static string ConversionReason(string reason) => reason switch
    {
        "SCAN" => "After a scan",
        "READER" => "Opened in the reader",
        "REQUESTED" => "Requested",
        _ => reason,
    };
    public static string ConversionDestination(string destination, string? targetFile) => destination switch
    {
        "LIBRARY" => "Stored in the write folder" + (targetFile is null ? "" : $": {targetFile}"),
        "CACHE_PINNED" => "Conversion cache, kept until the book changes",
        "CACHE" => "Conversion cache, removed first when it is full",
        _ => "Not stored",
    };
    public static string ConversionTook(double seconds, int pages, long bytes) =>
        $"took {Duration(seconds)} · {PagesCount(pages)}" + (bytes > 0 ? $" · {Bytes(bytes)}" : "");
    public static string DateAndTime(System.DateTime value) => value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    // scan progress (administration)
    public static string ScanKind(string kind) => kind switch
    {
        "DEEP_SCAN" => "Deep scan",
        "ANALYZE" => "Analysis",
        "CHANGES" => "Scan of changed folders",
        "BARCODES" => "Reading barcodes",
        _ => "Scan",
    };
    public static string ScanPhase(string phase) => phase switch
    {
        "DISCOVERING" => "Looking for files",
        "COMPARING" => "Comparing with the database",
        "ANALYZING" => "Analyzing books and making covers",
        "FINISHING" => "Finishing",
        "DONE" => "Done",
        "FAILED" => "Failed",
        "CANCELLED" => "Stopped",
        _ => phase,
    };
    private static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
    public static string FilesFound(int n) => n == 1 ? "1 file found" : $"{N(n)} files found";
    public static string FilesCompared(int done, int total) => $"{N(done)} of {N(total)} files compared";
    public static string BooksOf(int done, int total) => $"{N(done)} of {N(total)} books";
    public static string BooksAnalyzed(int n) => n == 1 ? "1 book analyzed" : $"{N(n)} books analyzed";
    public const string TotalUnknown = "total not known yet";
    public static string Speed(double? booksPerSecond, double? bytesPerSecond) => booksPerSecond is not { } books
        ? "measuring speed…"
        : (books >= 10 ? books.ToString("0", CultureInfo.InvariantCulture) : books.ToString("0.#", CultureInfo.InvariantCulture)) + " books/s"
          + (bytesPerSecond is { } bytes and > 0 ? " · " + Bytes((long)bytes) + "/s" : "");
    public static string Duration(double seconds) => Math.Round(seconds) switch
    {
        < 1 => "under a second",
        < 60 and var s => $"{s.ToString(CultureInfo.InvariantCulture)} s",
        < 3600 and var s => $"{Math.Floor(s / 60).ToString(CultureInfo.InvariantCulture)} min {(s % 60).ToString("00", CultureInfo.InvariantCulture)} s",
        var s => $"{Math.Floor(s / 3600).ToString(CultureInfo.InvariantCulture)} h {Math.Floor(s % 3600 / 60).ToString("00", CultureInfo.InvariantCulture)} min",
    };
    public static string TimeLeft(double seconds) => seconds < 5 ? "almost done" : $"about {Duration(seconds)} left";
    public static string Elapsed(double seconds) => $"running for {Duration(seconds)}";
    public static string FinishedIn(string phase, double seconds) => $"{ScanPhase(phase)} in {Duration(seconds)}";
    public const string ScanThrottled = "Slowed down while someone reads";
    public const string ScanThrottledHint = "Someone is reading, so the scan analyzes one book at a time; it speeds up again when they pause.";
    public static string ScanAdded(int n) => $"{N(n)} new";
    public static string ScanChanged(int n) => $"{N(n)} changed";
    public static string ScanRemoved(int n) => $"{N(n)} removed";
    public static string ScanSeriesRemoved(int n) => n == 1 ? "1 series removed" : $"{N(n)} series removed";
    public static string ScanErrors(int n) => n == 1 ? "1 error" : $"{N(n)} errors";
    public static string ConversionsPending(int waiting, bool running) => (waiting + (running ? 1 : 0)) switch
    {
        0 => "",
        1 => "1 book is being converted to CBZ.",
        var n => $"{N(n)} books are converted to CBZ, one at a time.",
    };
    public const string LastScan = "Last scan";
    public const string ScanningNow = "Scanning now";

    // library cards (Manage libraries)
    public const string LibraryLocation = "Location";
    public const string LibraryFiles = "Files";
    public const string WritableHintShort = "StripWolf may change files in the root";
    public const string WriteFolderBadge = "Write folder";
    public static string WriteFolderHintShort(string path) => path.Length > 0 ? $"uploads and converted CBZ files go to {path}" : "uploads and converted CBZ files go to its write folder";
    public const string ReadOnlyHintShort = "StripWolf never changes files here";
    public const string ScanSchedule = "Scan schedule";
    public const string WatchingForChanges = "Watching for changes";
    public const string LibraryFormats = "Formats";
    public const string LibraryMetadata = "Metadata import";
    public const string ConversionToCbz = "Conversion to CBZ";
    public const string ExcludedFolders = "Excluded folders";
    public const string YourReading = "Your reading";
    public const string NeedsAttention = "Needs attention";
    public const string StatSeries = "Series";
    public const string StatBooks = "Books";
    public const string StatPages = "Pages";
    public const string StatOnDisk = "On disk";
    public const string StatSize = "Size";
    public const string StatOnDiskHint = "All files of this library the server knows, from the last scan (also ignored files and originals hidden by a replacement)";
    public const string LibraryStatistics = "Statistics";
    public const string TrashHint = "Books whose file is gone; Empty trash removes them";
    public static string ScanIgnored(int n) => $"{N(n)} ignored";
    public const string ScanIgnoredHint = "Books this scan kept out of the catalogue (text books); see the ignored files list";
    public static string ScanConversions(int done, int total) => $"{N(done)} of {N(total)} converted to CBZ";
    public static string ConversionCurrent(string? name, int pagesDone, int pagesTotal) =>
        (string.IsNullOrEmpty(name) ? "Converting" : $"Converting {name}") + (pagesTotal > 0 ? $": page {N(pagesDone)} of {N(pagesTotal)}" : "");
    public static string ConversionsTook(double seconds, double? perBook) =>
        $"took {Duration(seconds)}" + (perBook is { } average ? $" · {Duration(average)} per book" : "");
    public static string ConversionsRunningFor(double seconds, double? perBook) =>
        $"converting for {Duration(seconds)}" + (perBook is { } average ? $" · {Duration(average)} per book" : "");
    public static string ReadingBarcodes(int done, int total) => $"Reading barcodes: {N(done)} of {N(total)}";
    public static string BarcodesRead(int done) => done == 1 ? "1 back cover read" : $"{N(done)} back covers read";
    public static string ReadingImprints(int done, int total) => $"Reading imprint pages (OCR): {N(done)} of {N(total)} books";
    public static string ImprintsRead(int done) => done == 1 ? "imprint pages of 1 book read" : $"imprint pages of {N(done)} books read";
    public const string OcrHint = "Books still without an ISBN after the barcode search: the first and last pages that hold only text (the imprint, with publisher, credits and ISBN) are read by text recognition, at the lowest priority.";
    public static string BarcodesFound(int n) => n == 1 ? "1 ISBN found" : $"{N(n)} ISBNs found";
    public const string BarcodesHint = "The last pages of books without an ISBN are searched for the barcode printed on the back cover, after the scan and its conversions";
    public const string LibraryIsbn = "ISBN";
    public const string IsbnCountsHint = "Where the ISBNs of this library's books come from: the file's ComicInfo.xml (or EPUB metadata), the barcode on the last page, or an edit";
    public const string ScanConversionsHint = "Conversions to CBZ queued after this scan (and those still waiting from before)";
    public static string ConversionsWaiting(int n) => $"{N(n)} waiting";
    public const string ConversionRunning = "1 converting";
    public static string ConversionsFailed(int n) => $"{N(n)} failed";
    public const string LibraryConversions = "CBZ conversions";
    public static string LibraryConverted(int converted, int convertible) => $"{N(converted)} of {N(convertible)} books converted";
    public const string LibraryConvertedHint = "Comic PDFs and EPUBs and solid RAR/7z archives of this library that the server converts to CBZ, and how many of them have a CBZ of their current file";
    public static string ConversionsStartAfter(string after) => after == Contracts.StripWolf.ConversionStartsAfter.Hashing
        ? "starts after file hashing" : "starts after the tasks ahead";
    public const string ConversionsStartAfterHint = "The conversions are queued automatically once the scan's other work is done: hashing the files (it reads every file in full) and other tasks come first";
    public static string LibraryNotPreConverted(int n) => $"{N(n)} not pre-converted (cache full)";
    public static string LibraryIgnored(int n) => $"{N(n)} kept out of the catalogue";
    public static string LibraryNeedsALook(int n) => n == 1 ? "1 needs a look" : $"{N(n)} need a look";
    public static string LibraryUnreadable(int n) => $"{N(n)} unreadable or unsupported";

    // duplicates (administration)
    public const string Duplicates = "Duplicates";
    public const string RepeatedPages = "Repeated pages";
    public const string RepeatedPagesIntro = "Pages whose image is in several books, such as a scanner's credit page or a publisher's advert. Skip one and the browser reader and the StripWolf app leave it out of every book that has it, also books added later. Files are never changed: the page keeps its number and Undo brings it back.";
    public const string RepeatedPagesNoLibrary = "No library looks for repeated pages yet. Turn on \"Find repeated pages\" in a library's settings (Manage libraries, Edit, Scan).";
    public const string RepeatedPagesHowFound = "Found from the checksums that CBZ, CBR, CB7 and EPUB files store for every page; such pages are read once to confirm they are the same image. PDF pages are not compared.";
    public const string RepeatedPagesToDecide = "To decide";
    public const string RepeatedPagesSkipped = "Skipped";
    public const string RepeatedPagesKept = "Kept";
    public const string RepeatedPagesNone = "No repeated pages found yet. They appear after a scan of a library with \"Find repeated pages\" once the background work is done.";
    public const string RepeatedPagesNoneDecided = "Nothing here yet.";
    public const string RepeatedPageSkip = "Skip everywhere";
    public const string RepeatedPageKeep = "Keep";
    public const string RepeatedPageUndo = "Undo";
    public const string RepeatedPageBooks = "Show books";
    public const string RepeatedPageHideBooks = "Hide books";
    public const string RepeatedPageSkippedToast = "Readers now skip this page.";
    public const string RepeatedPageKeptToast = "The page stays and leaves the list.";
    public const string RepeatedPageUndoneToast = "Decision undone.";
    public static string RepeatedPageCounts(int books, int series) =>
        (books == 1 ? "1 book" : $"{N(books)} books") + " in " + (series == 1 ? "1 series" : $"{N(series)} series");
    public static string RepeatedPageMatches(int pages) => pages == 1 ? "1 page" : $"{N(pages)} pages";
    public static string RepeatedPageAt(int page) => $"page {page}";
    public static string RepeatedPagesMoreBooks(long more) => more == 1 ? "and 1 more" : $"and {N(more)} more";
    public const string DuplicatesIntro = "Books that are the same comic: identical files (the same file hash), or different files with the same ISBN or the same other barcode number (EAN or UPC, for example a CBZ and a PDF of one album, or a copy in two libraries). Pick the copy you keep in each group, then download the list of the other copies to clean them up.";
    public const string DuplicatesWhatHappens = "What the server does with duplicates: nothing by itself. Every copy stays in its series and in the apps, and your choice of the copy to keep is only remembered for the cleanup list. A CBZ the server converted from a PDF, EPUB or solid archive replaces its source and is never listed here; the source file stays where it is.";
    public static string DuplicateWhy(string reason, string key, IEnumerable<string?> isbnSources, IEnumerable<string?>? gtinSources = null)
    {
        if (reason == "GTIN")
        {
            var sources = (gtinSources ?? []).ToList();
            var from = sources.Contains("BARCODE") && sources.Contains("COMICINFO") ? "from ComicInfo.xml and back-cover barcodes"
                : sources.Contains("BARCODE") ? "read from the back-cover barcodes" : "from ComicInfo.xml";
            return $"Why: the books carry the same barcode number {GtinDisplay(key)} ({from}). It is not an ISBN but a shop code (EAN or UPC) of one edition, and the files differ: compare pages and quality before you choose."
                + " Codes that every issue of a magazine or US comic series shares are never grouped; if two different albums ended up here anyway, their publisher reused the code.";
        }
        if (reason != "ISBN")
        {
            return "Why: the files have the same content hash, so they are byte for byte the same file under another name or in another folder or library. Keeping any one of them loses nothing.";
        }
        var barcode = isbnSources.Contains("BARCODE");
        var ocr = isbnSources.Contains("OCR");
        return $"Why: the books have the same ISBN {key}, but the files differ: the same edition in another scan, size or format. Compare pages and quality before you choose."
            + (barcode ? " At least one ISBN was read from a back-cover barcode; if two different albums ended up here, correct the ISBN on the book page." : "")
            + (ocr ? " At least one ISBN was read by text recognition from an imprint page; check it on the book page if the albums differ." : "");
    }
    public const string DuplicatesDecided = "Decided";
    public const string DuplicatesUndecided = "Not decided";
    public const string DuplicateKeep = "Keep";
    public const string DuplicateKeepColumn = "Keep";
    public static string DuplicateKeepThis(string title) => $"Keep {title}";
    public const string DuplicateKept = "kept";
    public const string DuplicateToCleanUp = "to clean up";
    public static string DuplicateGroupState(int toCleanUp) => toCleanUp == 1 ? "Keeping one · 1 copy to clean up" : $"Keeping one · {N(toCleanUp)} copies to clean up";
    public const string DuplicateChooseHint = "Choose the copy to keep";
    public const string DuplicateUndo = "Undo choice";
    public const string DuplicateChoiceSaved = "Choice saved.";
    public const string DuplicateConverted = "CBZ stored in the write folder";
    public const string DuplicateWritable = "can be deleted";
    public const string DuplicateReadOnly = "read-only";
    public const string DuplicateDeleteOthers = "Delete the other copies";
    public const string DuplicateDeleteOthersTitle = "Delete the other copies?";
    public static string DuplicateDeleteOthersMessage(IEnumerable<string> files) =>
        $"These files are deleted from the server's disk, with their read progress: {string.Join(", ", files)}. This cannot be undone.";
    public static string DuplicatesDeleted(int n) => n == 1 ? "1 file deleted." : $"{N(n)} files deleted.";
    public const string DuplicatesCleanupList = "Cleanup list";
    public const string DuplicatesCleanupCsv = "Download CSV";
    public const string DuplicatesCleanupText = "Download paths (text)";
    public const string DuplicatesCleanupHint = "The copies of decided groups that you do not keep, with their full paths as the server sees them (in Docker: the paths inside the container). Read-only libraries are never changed by the server: delete or move those files yourself, then scan the library.";
    public const string DuplicatesNone = "No duplicates: every book is a different file and no ISBN or barcode number appears twice.";
    public const string DuplicatesHashHint = "Identical files are found by their hash; libraries with \"Hash files\" turned off are not compared.";
    public static string DuplicateReasonName(string reason) => reason switch
    {
        "FILE" => "Identical files",
        "ISBN" => "Same ISBN",
        "GTIN" => "Same barcode",
        _ => reason,
    };
    public static string DuplicateGroupTitle(string reason, string key, int books) => reason switch
    {
        "ISBN" => $"ISBN {key} · {N(books)} books",
        "GTIN" => $"Barcode {GtinDisplay(key)} · {N(books)} books",
        _ => $"{N(books)} identical files",
    };
    /// <summary>A GTIN duplicate key as printed under a barcode: <c>main+addon</c> becomes "main addon"</summary>
    public static string GtinDisplay(string key) => key.Replace('+', ' ');
    public static string GtinFromShort(string? source) => source switch
    {
        "BARCODE" => "from barcode",
        "COMICINFO" => "from ComicInfo",
        _ => "",
    };
    public const string AllDuplicates = "All";
    public static string DuplicatesCount(long n) => n == 1 ? "1 group" : $"{N(n)} groups";
    public const string ReadState = "Read";
    public const string StateRead = "Read";
    public const string StateUnread = "Unread";
    public static string StateAtPage(int page) => $"At page {N(page)}";
    /// <summary>Where an ISBN came from, short (a column of the duplicates page)</summary>
    public static string IsbnFromShort(string? source) => source switch
    {
        "COMICINFO" => "from ComicInfo",
        "BARCODE" => "from barcode",
        "OCR" => "from imprint (OCR)",
        "USER" => "edited",
        _ => "",
    };

    public static string IsbnFrom(string? source) => source switch
    {
        "COMICINFO" => "from ComicInfo",
        "BARCODE" => "from the barcode on the back cover",
        "OCR" => "read by text recognition on the imprint page",
        "USER" => "edited",
        _ => "",
    };
    public const string Book = "Book";

    // ignored files (administration)
    public const string IgnoredFiles = "Ignored files";
    public static string TasksRunning(int n) => n == 1 ? "1 background task (scan, analysis) queued or running" : $"{n} background tasks (scan, analysis) queued or running";
    public static string IgnoredAttention(int n) => n == 1 ? "1 file needs a look" : $"{n} files need a look";
    public const string IgnoredIntro = "Files the server keeps out of the comic catalogue (text books, files an admin ignored), and files that need a decision: PDFs it could not classify and files it could not read. Readers never see the ignored ones.";
    public const string Library = "Library";
    public const string SearchByName = "Search by name or path";
    public const string IgnoredSearchPlaceholder = "File name or folder";
    public const string IgnoredReason = "Reason";
    public const string AllReasons = "All";
    public const string IgnoredNone = "No ignored files: everything the scanner found is in the catalogue.";
    public const string NothingFound = "Nothing matches these filters.";
    public const string Seen = "Seen";
    public const string Actions = "Actions";
    public const string Include = "Treat as comic";
    public const string Keep = "Keep";
    public const string KeepHint = "Keep it in the catalogue as it is and stop asking";
    public const string IgnoreFile = "Ignore";
    public const string UndoDecision = "Undo";
    public const string UndoDecisionHint = "Forget the decision for this file: the server classifies it again";
    public const string CheckAgain = "Check again";
    public const string CheckAgainHint = "Read this file again, e.g. after you repaired or replaced it (a scan only does that when its size or date changed)";
    public const string Checking = "Checking…";
    public static string CheckAgainToast(string name) => $"Reading {name} again; the list updates when it is done.";
    public const string Previous = "Previous";
    public const string Next = "Next";
    public static string PageOf(int page, int total) => $"Page {page} of {total}";
    public static string IncludedToast(string name) => $"{name} is now part of the catalogue.";
    public static string IgnoredToast(string name) => $"{name} is now on the ignored files list.";
    public static string UndoneToast(string name) => $"The decision for {name} was undone.";
    public const string IgnoreThisFile = "Ignore this file";
    public const string IgnoreThisFileHint = "Keep this file out of the catalogue (Administration, Ignored files can bring it back).";
    public static string IgnoredReasonName(string reason) => reason switch
    {
        "TEXT_BOOK" => "Text book",
        "IGNORED_BY_ADMIN" => "Ignored by an admin",
        "NEEDS_A_LOOK" => "Needs a look",
        "UNREADABLE" => "Unreadable",
        "ENCRYPTED" => "Encrypted",
        "UNSUPPORTED" => "Unsupported",
        "INCLUDED" => "Treated as comic",
        _ => reason,
    };
    public const string IncludeTextBooks = "List text books";
    public const string IncludeTextBooksHint = "Text PDFs and EPUBs (novels, manuals) are kept out of the comic catalogue and shown under Administration, Ignored files. Turn this on to list them here as \"Book (text)\", for download only.";
    public const string ConvertTextBooksNeedsInclude = "Needs \"List text books\": text books that are not listed are never converted.";

    // book search (find books by file, metadata, ISBN, pages)
    public const string FindBooks = "Find books";
    public const string CoverColumn = "Cover";
    public const string FindBooksIntro = "Combine any of these filters: a book is listed when it matches all of them. The address of this page keeps the search, so you can bookmark or share it.";
    public const string SearchAction = "Search";
    public const string Any = "Any";
    public const string Yes = "Yes";
    public const string No = "No";
    public const string FilterTextGroup = "Names and text";
    public const string FilterMetadataGroup = "Metadata and ISBN";
    public const string FilterFileGroup = "File";
    public const string FilterPagesGroup = "Pages";
    public const string FullTextField = "Words (title, series, authors…)";
    public const string TitleContains = "Title contains";
    public const string FileNameContains = "File name contains";
    public const string PathContains = "Folder or path contains";
    public const string AuthorContains = "Author contains";
    public const string HasIsbn = "Has an ISBN";
    public const string IsbnSourceField = "ISBN from";
    public const string BarcodeField = "Barcode search";
    public const string HasComicInfo = "Has ComicInfo.xml";
    public const string FileFormatField = "Format";
    public const string MediaStatusField = "File status";
    public const string SolidField = "Solid RAR/7z archive";
    public const string ConvertedField = "Converted by the server";
    public const string UploadedField = "Uploaded";
    public const string DoublePageField = "Has double pages";
    public const string InTrashField = "In the trash";
    public const string PageCountField = "Number of pages";
    public const string PageHeightField = "Height of the largest page (px)";
    public const string PageWidthField = "Width of the largest page (px)";
    public const string FileSizeField = "File size (MB)";
    public const string AtLeast = "at least";
    public const string AtMost = "at most";
    public const string PresetNoIsbn = "Without ISBN";
    public const string PresetNoComicInfo = "Without ComicInfo.xml";
    public const string PresetLowResolution = "Low resolution (under 1200 px)";
    public const string PresetErrors = "Unreadable files";
    public const string PresetBarcodeNone = "No ISBN, barcode not found";
    public const string Presets = "Quick searches";
    public const string ResultFile = "File";
    public const string ResultIsbn = "ISBN";
    public const string ResultAdded = "Added";
    public const string NoIsbn = "none";
    public const string SortedAscending = "sorted ascending";
    public const string SortedDescending = "sorted descending";
    public static string BooksFound(long n) => n == 1 ? "1 book" : $"{N(n)} books";
    public static string FilterValueName(string value) => value switch
    {
        "COMICINFO" => "ComicInfo.xml",
        "BARCODE" => "Barcode",
        "OCR" => "Imprint page (OCR)",
        "USER" => "Edited",
        "FOUND" => "Found an ISBN",
        "NONE" => "Found nothing",
        "FAILED" => "Failed",
        "NOT_SCANNED" => "Not run",
        "READY" => "Readable",
        "ERROR" => "Error",
        "UNSUPPORTED" => "Unsupported",
        "UNKNOWN" => "Not analyzed yet",
        "OUTDATED" => "Changed, analysis pending",
        "UNREAD" => Unread,
        "IN_PROGRESS" => InProgress,
        "READ" => Read,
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

    // syncing from other servers (Pages/Admin/Sync*.razor)
    public const string Sync = "Sync";
    public const string SyncTitle = "Sync from other servers";
    public const string SyncIntro = "Copy the comics another Komga or StripWolf Server has and this one lacks. Map each of its libraries to one of yours (Dutch to Dutch, English to English); every series is synced by default, new ones too, so exclude only what you don't want. Books this server already has in any library (the same file, the same ISBN, or copied before) are never copied again.";
    public const string SyncAddServer = "Add server";
    public const string SyncNoRemotes = "No server added yet.";
    public const string SyncRemoteName = "Name";
    public const string SyncRemoteNameHint = "For you, e.g. \"Tom's comics\".";
    public const string SyncKind = "Server type";
    public const string SyncKindKomga = "Komga";
    public const string SyncKindStripWolf = "StripWolf Server";
    public const string SyncKindKomgaHint = "The API key's user needs the \"File download\" role on the Komga server.";
    public const string SyncKindStripWolfHint = "The API key's user needs the \"Sync to other servers\" role there, and its admin shares the libraries on their Sync page.";
    public static string SyncKindName(string kind) => kind == RemoteKinds.Komga ? SyncKindKomga : SyncKindStripWolf;
    public const string SyncUrl = "Address";
    public const string SyncUrlHint = "The address you open the server with, e.g. https://comics.example.org";
    public const string SyncApiKey = "API key";
    public const string SyncApiKeyHint = "An API key of a user on that server (created on its Account page).";
    public static string SyncApiKeyKeep(string hint) => hint.Length > 0 ? $"Leave empty to keep the stored key (…{hint})." : "Leave empty to keep the stored key.";
    public const string SyncTargetLibrary = "Copy into";
    public const string SyncTargetLibraryHint = "Copied comics go into the write folder of the library each remote library is mapped to.";
    public const string SyncMapping = "Where each library goes";
    public const string SyncMappingHint = "Choose one of your libraries for each library on that server (suggested by name or language), or \"Don't sync\".";
    public const string SyncMappingTestFirst = "Test the connection to see the server's libraries.";
    public const string SyncDontSync = "Don't sync";
    public const string SyncNewLibraries = "Libraries the server adds later";
    public const string SyncNewLibrariesSkip = "Don't sync until I map them";
    public static string SyncNewLibrariesInto(string library) => $"Copy into {library}";
    public const string SyncNewLibrariesHint = "A run lists new libraries on its report; map them here when you want them.";
    public const string SyncNewLibrary = "new";
    public const string SyncSuggested = "suggested";
    public const string SyncPlacementOptions = "Series";
    public const string SyncKeepInTarget = "Keep everything in the mapped library";
    public const string SyncKeepInTargetHint = "Copied books never join a series in your other libraries and no series waits for a decision because of one: for a separate library like \"From Tom\". Books you have in any library are still never copied.";
    public const string SyncReviewAll = "Ask me about every new series";
    public const string SyncReviewAllHint = "Otherwise only unclear series wait for you: a series you have in another library, or several series of that name.";
    public const string SyncLabels = "Labels";
    public const string SyncSkipLabels = "Skip their series with these labels";
    public const string SyncSkipLabelsHint = "Comma separated. Series with one of these labels on that server are not synced (for example its kids shelf).";
    public const string SyncTagLabel = "Label new series with";
    public const string SyncTagLabelHint = "Series a sync creates here get this label, so a shelf can show or hide them. Empty: none.";
    public static string SyncMappedTo(SyncRemoteDto remote, Func<string, string> libraryName)
    {
        var mapped = (remote.Libraries ?? []).Where(map => map.LocalLibraryId is not null).Select(map => libraryName(map.LocalLibraryId!)).Distinct().ToList();
        return mapped.Count == 0 ? (remote.LibraryId is { } fallback ? libraryName(fallback) : "nothing mapped") : string.Join(", ", mapped);
    }
    public static string SyncWaiting(int series) => series == 1 ? "1 series needs a decision" : $"{series.ToString(CultureInfo.InvariantCulture)} series need a decision";
    public static string SyncNewOnRemote(IReadOnlyList<string> names) => names.Count == 1 ? $"New library on the server, not synced until mapped: {names[0]}" : $"New libraries on the server, not synced until mapped: {string.Join(", ", names)}";
    public const string SyncReviewTitle = "Needs a decision";
    public const string SyncReviewHint = "These series could join a series you already have elsewhere, or several fit. Their books wait until you decide; your choice is remembered. Everything else syncs by itself.";
    public const string SyncReviewEmpty = "Nothing waits for a decision.";
    public static string SyncReviewReason(string reason) => reason switch
    {
        SyncReviewReasons.OtherLibrary => "You have a series of that name in another library",
        SyncReviewReasons.Several => "Several of your series have that name",
        _ => "New series",
    };
    public const string SyncApprove = "Approve";
    public const string SyncApproveAll = "Approve all suggestions";
    public const string SyncIgnore = "Ignore";
    public static string SyncJoin(string title, string library) => $"Add to {title} ({library})";
    public static string SyncNewSeriesIn(string library) => $"New series in {library}";
    public const string SyncDecided = "Saved. The next sync copies these books.";
    public const string SyncPlacements = "Remembered places";
    public const string SyncPlacementsHint = "Where the books of a series go, chosen by you or remembered from the first copy. Forget one to place the series again on the next sync.";
    public const string SyncPlacementsEmpty = "Nothing remembered yet.";
    public const string SyncForget = "Forget";
    public const string SyncChosen = "your choice";
    public const string SyncAutomatic = "first copy";
    public const string SyncWaitingCount = "Waiting";
    public const string SyncNoTargetLibrary = "No library can take copies yet: give a library a write folder on Manage libraries first.";
    public const string SyncSchedule = "Sync automatically";
    public static string SyncScheduleName(int hours) => hours switch
    {
        0 => "Never (only by hand)",
        1 => "Every hour",
        6 => "Every 6 hours",
        12 => "Every 12 hours",
        24 => "Every day",
        168 => "Every week",
        _ => $"Every {hours.ToString(CultureInfo.InvariantCulture)} hours",
    };
    public const string SyncTest = "Test connection";
    public static string SyncTestOk(int libraries) => libraries == 1 ? "Connected: 1 library is offered." : $"Connected: {libraries.ToString(CultureInfo.InvariantCulture)} libraries are offered.";
    public const string SyncTestOkNone = "Connected, but no library is offered: on a StripWolf Server its admin has to share libraries on the Sync page.";
    public static string SyncError(string? code, string? message) => code switch
    {
        "UNREACHABLE" => "The server cannot be reached: check the address. " + message,
        "UNAUTHORIZED" => "The server refused the API key.",
        "FORBIDDEN" => "The API key's user lacks the permission (Komga: File download; StripWolf: Sync to other servers).",
        "NOT_STRIPWOLF" => "This is not a StripWolf Server (or an older one without sync). Choose Komga if it is a Komga server.",
        "IS_STRIPWOLF" => "This is a StripWolf Server: choose \"StripWolf Server\", so its sharing settings and permissions apply.",
        _ => message ?? "The server answered something unexpected.",
    };
    public const string SyncNow = "Sync now";
    public const string SyncCheckOnly = "Check only";
    public const string SyncCheckOnlyHint = "Compare without copying: the report lists what a sync would copy.";
    public const string SyncCancel = "Stop";
    public static string SyncStarted(string name) => $"Sync of {name} started.";
    public static string SyncCheckStarted(string name) => $"Checking {name}…";
    public const string SyncStopped = "The sync stops after the current request.";
    public const string SyncLastRun = "Last run";
    public const string SyncNextRun = "Next run";
    public const string SyncNever = "Not run yet";
    public static string SyncRunState(string state) => state switch
    {
        SyncRunStates.Queued => "Waiting",
        SyncRunStates.Running => "Running",
        SyncRunStates.Done => "Done",
        SyncRunStates.Partial => "Done with failures",
        SyncRunStates.Failed => "Failed",
        SyncRunStates.Cancelled => "Stopped",
        _ => state,
    };
    public static string SyncRunSummary(SyncRunDto run) => run.DryRun
        ? $"{Count(run.BooksMissing - run.BooksWaiting, "book")} to copy, {Count(run.BooksPresent, "book")} already here, {Count(run.BooksExcluded, "book")} excluded"
          + (run.BooksWaiting > 0 ? $", {Count(run.BooksWaiting, "book")} waiting for a decision" : "")
        : $"{Count(run.BooksCopied, "book")} copied ({Bytes(run.BytesCopied)})" + (run.BooksFailed > 0 ? $", {run.BooksFailed.ToString(CultureInfo.InvariantCulture)} failed" : "")
          + $", {Count(run.BooksPresent, "book")} already here" + (run.BooksExcluded > 0 ? $", {Count(run.BooksExcluded, "book")} excluded" : "")
          + (run.BooksWaiting > 0 ? $", {Count(run.BooksWaiting, "book")} waiting for a decision" : "");
    public static string SyncRunProgress(SyncRunDto run) => run.State == SyncRunStates.Queued
        ? run.WaitingFor switch
        {
            SyncWaitReasons.LocalWork => "Waiting for this server's scans, hashing, conversions and ISBN searches to finish",
            SyncWaitReasons.Paused => "Waiting: background work is paused",
            _ => "Waiting for another sync to end",
        }
        : run.BooksMissing == 0 && run.Current is null
            ? $"Comparing: {Count(run.BooksSeen, "book")} seen"
            : $"{run.BooksCopied.ToString(CultureInfo.InvariantCulture)} of {Count(run.BooksMissing, "book")} copied ({Bytes(run.BytesCopied)} of {Bytes(run.BytesMissing)})";
    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n.ToString(CultureInfo.InvariantCulture)} {noun}s";
    public const string SyncCheckRun = "Check";
    public const string SyncTriggerScheduled = "scheduled";
    public const string SyncTriggerManual = "by hand";
    public const string SyncReports = "Reports";
    public const string SyncReportsHint = "Every sync and check: how long it took and what it copied (the latest 500).";
    public const string SyncNoReports = "No sync has run yet.";
    public const string SyncStartedAt = "Started";
    public const string SyncServer = "Server";
    public const string SyncResult = "Result";
    public const string SyncTook = "Took";
    public const string SyncSettings = "Settings";
    public const string SyncDownloadLimit = "Download speed limit (KB/s)";
    public const string SyncDownloadLimitHint = "How fast syncs of this server may download, all together. 0: no limit. Keeps a sync from filling your internet connection.";
    public const string SyncUploadLimit = "Upload speed limit (KB/s)";
    public const string SyncUploadLimitHint = "How fast other servers may copy from this one, all together. 0: no limit.";
    public const string SyncShared = "Libraries other servers may copy from";
    public const string SyncSharedHint = "Another StripWolf Server copies with the API key of a user who has the role \"Sync to other servers\", and only from these libraries, as far as that user can see them. None by default.";
    public const string SyncSettingsSaved = "Sync settings saved.";
    public const string SyncSeriesExclusions = "Excluded series";
    public const string SyncSeriesExclusionsHint = "Find series you don't want and exclude them; the choice is remembered for every future sync.";
    public const string SyncNoExclusions = "Nothing is excluded: every series is synced.";
    public const string SyncFindSeries = "Find a series on the server";
    public const string SyncExclude = "Exclude";
    public const string SyncInclude = "Include again";
    public const string SyncExcluded = "excluded";
    public const string SyncRemoteLoadFailed = "The server's libraries could not be read.";
    public const string SyncBack = "Back to Sync";
    public const string SyncRunTitle = "Sync report";
    public const string SyncRunBooks = "Books";
    public const string SyncRunBooksHint = "Copied and failed books (for a check: the books a sync would copy).";
    public const string SyncRunNoBooks = "No book was copied.";
    public static string SyncBookResult(string result) => result switch
    {
        SyncBookResults.Copied => "Copied",
        SyncBookResults.Missing => "To copy",
        SyncBookResults.Failed => "Failed",
        _ => result,
    };
    public const string SyncSeen = "Offered";
    public const string SyncPresent = "Already here";
    public const string SyncExcludedCount = "Excluded";
    public const string SyncMissing = "Missing";
    public const string SyncCopied = "Copied";
    public const string SyncFailed = "Failed";
    public const string SyncRemoteDeleted = "Server removed.";
    public const string SyncSaved = "Server saved.";
    public const string SyncDeleteRemote = "Remove this server? Copied comics stay, the reports too.";
    public static string SyncDownloading(string name, long bytes, long size) => $"{name}: {Bytes(bytes)} of {Bytes(size)}";
    public static string SyncExclusionCount(int n) => n == 0 ? "everything" : n == 1 ? "all but 1 series" : $"all but {n.ToString(CultureInfo.InvariantCulture)} series";

    // server settings (admin page /admin/settings)
    public const string SettingsIntro = "Settings of the whole server. The container's configuration is the starting point; a value saved here wins over it until you reset it. Where the data lives, the first admin, the allowed library folders, the network address and other security settings stay in the container's configuration.";
    public const string SettingsRestartNeeded = "Some saved values take effect only after a restart. Restart the container (or the server) when it suits you.";
    public const string SettingsSave = "Save changes";
    public const string SettingsSaved = "Settings saved";
    public const string SettingsNoChanges = "Nothing changed";
    public const string SettingsReset = "Use the container's value";
    public const string SettingsWasReset = "Back to the container's value";
    public const string SettingsAfterRestart = "after a restart";
    public const string SettingsAfterRestartHint = "This value is used to set something up when the server starts, so a change waits for the next start.";
    public const string SettingsSourceDefault = "Built-in default";
    public const string SettingsSourceContainer = "From the container";
    public const string SettingsSourceOverride = "Saved here";
    public const string SettingsSecretSet = "A key is saved (it is never shown again). Type a new one to replace it.";
    public const string SettingsSecretUnset = "No key saved.";
    public const string SettingsSecretClear = "Remove the key";
    public const string SettingsMiB = "MiB";
    public static string SettingsContainerValue(string value) => $"Container: {(value.Length == 0 ? "(none)" : value)}";
    public static string SettingsRunning(string running, string saved) => $"Running with {(running.Length == 0 ? "(none)" : running)}; {(saved.Length == 0 ? "(none)" : saved)} after a restart";
    public static string SettingsEnvironment(string key) => "StripWolf__" + key.Replace(":", "__", StringComparison.Ordinal);

    public static string SettingsGroup(string group) => group switch
    {
        "scanning" => "Scanning",
        "conversions" => "Conversions to CBZ",
        "reading" => "Reading and PDFs",
        "uploads" => "Uploads",
        "accounts" => "Sign-in and passwords",
        "apps" => "Apps and pairing",
        "memory" => "Memory",
        "isbnLookup" => "ISBN lookup",
        "ocr" => "Text recognition (OCR)",
        _ => group,
    };

    public static string SettingLabel(string key) => key switch
    {
        "ScanOnStartup" => "Scan all libraries when the server starts",
        "ScanWorkers" => "Books analyzed at the same time",
        "ScanDiskReads" => "Books read from disk at the same time",
        "ImageWorkers" => "Images decoded at the same time",
        "AnalysisTimeoutMinutes" => "Longest analysis of one book (minutes)",
        "InteractiveQuietMilliseconds" => "Make way for readers (milliseconds)",
        "ConvertOnScan" => "Convert PDFs and EPUBs right after a scan",
        "ConversionReserveBytes" => "Free space to keep while converting",
        "ConversionQueueMax" => "Conversions readers may wait for",
        "ConvertedCacheMaxBytes" => "Size of the converted-books cache",
        "OpenArchives" => "Archives kept open",
        "ArchiveIdleSeconds" => "Close an unused archive after (seconds)",
        "PdfRenderLongEdge" => "Long edge of a rendered PDF page (pixels)",
        "PdfJpegQuality" => "JPEG quality of PDF pages",
        "PdfMaxPages" => "Most pages of a PDF",
        "PdfRenderTimeoutSeconds" => "Longest rendering of a PDF page (seconds)",
        "PageCacheMaxBytes" => "Size of the PDF page cache",
        "UploadMaxBytes" => "Largest uploaded file",
        "UploadReserveBytes" => "Free space to keep after an upload",
        "UploadSessionsPerUser" => "Uploads per user at a time",
        "UploadSessionsTotal" => "Uploads on the server at a time",
        "UploadWorkers" => "Uploads checked at the same time",
        "SessionHours" => "Browser sign-in lasts (hours)",
        "RememberMeDays" => "\"Remember me\" lasts (days)",
        "MinPasswordLength" => "Shortest new password",
        "PublicUrl" => "Public address of the server",
        "ServerName" => "Server name shown in apps",
        "PairingMinutes" => "Pairing codes work for (minutes)",
        "IdleTrimSeconds" => "Give memory back after idle (seconds)",
        "IsbnLookup:Sources" => "Catalogues for other ISBNs",
        "IsbnLookup:SourcesByGroup" => "Catalogues per ISBN group",
        "IsbnLookup:GoogleBooksApiKey" => "Google Books API key",
        "IsbnLookup:ContactEmail" => "Contact address for catalogues",
        "IsbnLookup:RequestIntervalMilliseconds" => "Pause between requests to one catalogue (milliseconds)",
        "IsbnLookup:TimeoutSeconds" => "Longest request (seconds)",
        "IsbnLookup:NotFoundRetryDays" => "Ask again about unknown ISBNs after (days)",
        "IsbnLookup:FailedRetryHours" => "Retry failed lookups after (hours)",
        "Ocr:MaxTextPages" => "Text pages read per book",
        "Ocr:Threads" => "Threads per page",
        "Ocr:DetectionSide" => "Page size for finding lines (pixels)",
        _ => key,
    };

    public static string SettingHint(string key) => key switch
    {
        "ScanWorkers" => "0: the number of processors, at most 4. Fewer keep a small NAS responsive during a scan.",
        "ScanDiskReads" => "0: no limit. 1 or 2 can help spinning disks; on SSDs and most NAS volumes a limit makes scans slower.",
        "ImageWorkers" => "Covers, thumbnails and page conversions. Each one needs memory for a whole page.",
        "AnalysisTimeoutMinutes" => "Guards against a stalled network share. 0: no limit.",
        "InteractiveQuietMilliseconds" => "After a page is read, scans slow down for this long so reading stays fast. 0: off.",
        "ConvertOnScan" => "Off: PDFs and EPUBs are converted only when first read, and new libraries do not convert by default.",
        "ConversionReserveBytes" => "Below this, conversions pause instead of failing.",
        "ConversionQueueMax" => "More requests are refused until some are done (background conversions do not count).",
        "OpenArchives" => "Comic files kept open so turning pages is fast.",
        "PdfJpegQuality" => "1 to 100.",
        "UploadReserveBytes" => "Uploads are refused when less space would be left.",
        "SessionHours" => "Without \"remember me\".",
        "MinPasswordLength" => "Only for new passwords.",
        "PublicUrl" => "The address apps should use, e.g. https://comics.example.org. Empty: the address the browser used.",
        "IdleTrimSeconds" => "Without requests or background work for this long, the server frees caches and memory. 0: off.",
        "IsbnLookup:Sources" => "Comma separated, in order: DNB, BNF, KB, LOC, OPENLIBRARY, GOOGLEBOOKS. Empty: OPENLIBRARY, GOOGLEBOOKS.",
        "IsbnLookup:SourcesByGroup" => "One line per ISBN prefix, e.g. 978-90: KB, OPENLIBRARY. Replaces the built-in list of that prefix; NONE asks nobody.",
        "IsbnLookup:GoogleBooksApiKey" => "Without a key, Google's small anonymous daily quota applies.",
        "IsbnLookup:ContactEmail" => "Sent along so Open Library allows more requests.",
        "Ocr:Threads" => "1 keeps the work on one low-priority thread; more read a page faster at normal priority.",
        "Ocr:DetectionSide" => "Memory grows with its square; small print may need more, a small NAS may want less.",
        _ => "",
    };

    // import folders (docs/imports.md)
    public const string Import = "Import";
    public const string ImportTitle = "Import folders";
    public const string ImportIntro = "Put new comics (a Humble Bundle download, a new album) into a library's import folder. The server checks each file, finds out which series it belongs to (ComicInfo.xml, file and folder name, the ISBN of its barcode and the online catalogues, when the library allows them) and places it into the library's write folder, under the series' naming. When it is not sure, the file waits here for you. The original stays in the import folder's hidden .imported folder for a while, so a placement can be undone.";
    public const string ImportCheckNow = "Look now";
    public const string ImportLooking = "Looking at the import folders.";
    public const string ImportFolders = "Folders";
    public const string ImportAddFolder = "Add an import folder";
    public const string ImportNoFolders = "No library has an import folder yet.";
    public const string ImportFolder = "Import folder";
    public const string ImportFolderPlaceholder = "/import/comics";
    public const string ImportFolderHint = "A folder outside every library and write folder; the server needs write access there (it moves the originals aside). Files go into the library's write folder.";
    public const string ImportMode = "When the server is sure";
    public const string ImportModeWhenSure = "Place the file right away";
    public const string ImportModeAsk = "Ask me first";
    public static string ImportModeName(string mode) => mode == ImportModes.Ask ? ImportModeAsk : ImportModeWhenSure;
    public const string ImportFolderSaved = "Import folder saved.";
    public const string ImportFolderRemoved = "Import folder removed. Its files stay where they are.";
    public const string ImportRemoveFolder = "Remove this import folder? Its files stay where they are; the list and history are forgotten.";
    public static string ImportOriginals(int count, long bytes, int days) => count == 0
        ? $"No originals kept (kept {days.ToString(CultureInfo.InvariantCulture)} days)"
        : $"{count.ToString(CultureInfo.InvariantCulture)} originals kept ({Bytes(bytes)}), each for {days.ToString(CultureInfo.InvariantCulture)} days";
    public const string ImportDeleteOriginals = "Delete originals now";
    public const string ImportDeleteOriginalsConfirm = "Delete the kept originals of placed files now? Placements can still be undone afterwards (the placed file goes back).";
    public static string ImportOriginalsDeleted(int count) => count == 1 ? "1 original deleted." : $"{count.ToString(CultureInfo.InvariantCulture)} originals deleted.";
    public const string ImportTabDecide = "Needs a decision";
    public const string ImportTabWaiting = "Arriving";
    public const string ImportTabPlaced = "Placed";
    public const string ImportTabDiscarded = "Set aside";
    public const string ImportNothing = "Nothing here.";
    public static string ImportStateName(string state) => state switch
    {
        ImportStates.Waiting => "Arriving",
        ImportStates.NeedsDecision => "Needs a decision",
        ImportStates.Ready => "Ready to place",
        ImportStates.Duplicate => "Already in the library",
        ImportStates.Failed => "Cannot be read",
        ImportStates.Placed => "Placed",
        ImportStates.Discarded => "Set aside",
        _ => state,
    };
    public static string ImportReasonText(string? reason) => reason switch
    {
        "NO_SERIES" => "No series name was found.",
        "SEVERAL_SERIES" => "The names found point at more than one series.",
        "ONE_SOURCE" => "A new series, but only one source names it.",
        "NO_NUMBER" => "The book's number is unknown.",
        "NUMBER_TAKEN" => "The series has a book with this number already.",
        "NAME_TAKEN" => "The series folder has a file with this name already.",
        "SAME_FILE" => "The library has this very file already.",
        "SAME_ISBN" => "The library has a book with this ISBN already.",
        "NO_FOLDER" => "The series' folder has a name the server cannot write next to.",
        "NO_WRITE_FOLDER" => "The library has no write folder.",
        "ASK_MODE" => "Waiting for your OK.",
        "HELD" => "You undid its placement.",
        "NOT_A_BOOK" => "Not a comic file the server can read.",
        "UNREADABLE" => "The file cannot be read.",
        "PLACE_FAILED" => "Placing it failed.",
        null => "",
        _ => reason,
    };
    public static string ImportSourceName(string source) => source switch
    {
        "COMICINFO" => "ComicInfo.xml",
        "EPUB" => "EPUB",
        "FILE_NAME" => "File name",
        "FOLDER" => "Folder",
        "BARCODE" => "Barcode",
        "CATALOGUE" => "Catalogue",
        _ => source,
    };
    public const string ImportGoesTo = "Goes to";
    public const string ImportNewSeries = "new series";
    public const string ImportAccept = "Place";
    public const string ImportChoose = "Choose…";
    public const string ImportDiscard = "Set aside";
    public const string ImportCheckAgain = "Check again";
    public const string ImportUndo = "Undo";
    public const string ImportUndoConfirm = "Undo this placement? The book is removed from the library and the file goes back into the import folder, where it waits for you.";
    public const string ImportPlaced = "Placed.";
    public const string ImportDiscarded = "Set aside in the folder's .rejected folder.";
    public const string ImportUndone = "Placement undone; the file is back in the import folder.";
    public const string ImportSeriesSearch = "Existing series";
    public const string ImportSeriesSearchPlaceholder = "Type to search the library's series";
    public const string ImportOrNewSeries = "or a new series";
    public const string ImportNumber = "Number";
    public const string ImportBookTitle = "Title";
    public const string ImportShowBook = "Show the book";
    public const string ImportDuplicateOf = "Show the copy in the library";
    public static string ImportPlacedAt(string path) => $"Placed as {path}";

    // selecting many series or books (bulk actions)
    public const string Select = "Select";
    public const string SelectHint = "Select (Shift: everything since the last one)";
    public static string SelectItem(string title) => "Select " + title;
    public const string SelectionBar = "Selection";
    public const string ExitSelection = "Leave selection";
    public static string SelectedCount(int n) => n == 0 ? "Tap covers to select" : $"{N(n)} selected";
    public const string SelectAllShown = "Select all";
    public static string SelectAllCount(long n) => $"Select all {N(n)}";
    public const string SelectNone = "Select none";
    public const string SelectLoading = "Selecting…";
    public const string MoreActions = "More";
    public static string MarkedSeries(int n, bool read) => $"{SeriesCount(n)} marked as {(read ? "read" : "unread")}.";
    public static string MarkedBooks(int n, bool read) => $"{BooksCount(n)} marked as {(read ? "read" : "unread")}.";
    public const string ConfirmUnreadTitle = "Mark as unread?";
    public static string ConfirmUnreadSeries(int n) => $"The reading progress of every book in {SeriesCount(n)} is removed.";
    public static string ConfirmUnreadBooks(int n) => $"The reading progress of {BooksCount(n)} is removed.";
    public static string AddedSeriesTo(int n, string name) => $"{SeriesCount(n)} added to {name}.";
    public static string AddedBooksTo(int n, string name) => $"{BooksCount(n)} added to {name}.";
    public static string AllAlreadyIn(string name) => $"Everything selected is already in {name}.";
    public static string SomeAlreadyIn(int n, int of) => $"{N(n)} of {N(of)} already in it";
    public const string BulkEditSeriesTitle = "Edit selected series";
    public const string BulkEditBooksTitle = "Edit selected books";
    public static string BulkEditFor(string what) => $"Changes apply to {what}. Empty fields change nothing; values not listed stay as they are.";
    public const string AddTags = "Add tags";
    public const string RemoveTags = "Remove tags";
    public const string AddGenres = "Add genres";
    public const string RemoveGenres = "Remove genres";
    public const string AddLabels = "Add labels";
    public const string RemoveLabels = "Remove labels";
    public const string CommaSeparated = "Separate several with commas";
    public const string KeepValue = "Keep as is";
    public const string AddAuthor = "Add author";
    public const string RemoveAuthor = "Remove author";
    public const string AuthorName = "Name";
    public const string AuthorRole = "Role";
    public const string ShiftNumbers = "Shift numbers by";
    public const string ShiftNumbersHint = "1 turns 3 into 4, -1 turns it into 2. Numbers like 3a keep their text; only their order moves.";
    public const string Apply = "Apply";
    public static string BulkEdited(int changed, int unchanged, string kind) =>
        changed == 0 ? $"Nothing to change: every selected {kind} has these values already." :
        unchanged == 0 ? $"{N(changed)} {kind} changed." : $"{N(changed)} {kind} changed, {N(unchanged)} had these values already.";
    public const string BulkEditNothing = "Fill in at least one change.";
    public const string BulkShelvesTitle = "Shelves for the selected series";
    public const string BulkShelvesHint = "Put on adds the shelf's label to every selected series; Take off removes the shelf's labels.";
    public const string PutOnShelf = "Put on";
    public const string TakeOffShelves = "Take off";
    public static string PutOn(int n, string shelf) => $"{SeriesCount(n)} put on {shelf}.";
    public static string TakenOff(int n, string shelf) => $"{SeriesCount(n)} taken off {shelf}.";
    public const string NoShelvesYet = "No shelves yet: create one on the Shelves page.";
}
