namespace StripWolf.Server.Contracts.Admin;

/// <summary>A computer that helps with the barcode and text searches (<c>GET admin/helpers</c>, docs/helpers.md)</summary>
/// <param name="Id">Its id</param>
/// <param name="Name">The name it was paired with</param>
/// <param name="CreatedDate">When it was paired (UTC)</param>
/// <param name="LastSeenDate">When it last reported (UTC), null when it never did</param>
/// <param name="State"><c>WORKING</c> (it has books), <c>WAITING</c> (connected, nothing to do now), <c>OTHER_VERSION</c> (it finds codes in another way than this server: one of the two needs an update) or <c>AWAY</c></param>
/// <param name="Version">Its program version, null until it reported since the server started</param>
/// <param name="Holding">The books it has at the moment</param>
/// <param name="Books">Books it searched in all</param>
/// <param name="Codes">Of those, books it found an ISBN or an issue UPC in</param>
/// <param name="BooksPerMinute">Its speed over the last ten minutes, null while it does not work</param>
public sealed record HelperDto(string Id, string Name, DateTime CreatedDate, DateTime? LastSeenDate, string State, string? Version, int Holding, long Books, long Codes, double? BooksPerMinute)
{
    /// <summary>While <c>WORKING</c>: the libraries of the books it has, the one with the most books first; else empty</summary>
    public IReadOnlyList<string> LibraryIds { get; init; } = [];

    /// <summary>While <c>OTHER_VERSION</c>: which of the two is the older one and needs an update, <c>HELPER</c> or <c>SERVER</c>; else null</summary>
    public string? Outdated { get; init; }

    /// <summary>While <c>WAITING</c>: <c>CONVERSIONS</c> when it gets no books until the server's conversions to CBZ are done; else null</summary>
    public string? WaitingFor { get; init; }
}

/// <summary>A code for pairing a helper (<c>POST admin/helpers/code</c>); a new one replaces the one before</summary>
/// <param name="Code">The code to type on the other computer, as <c>ABCD-EFGH</c></param>
/// <param name="ExpiresDate">When it stops working (UTC); it also does once it was used</param>
public sealed record HelperCodeDto(string Code, DateTime ExpiresDate);

/// <summary>What this program is (<c>GET helper-mode</c>, docs/helpers.md)</summary>
/// <param name="Active">It is a helper of another server; false: it is a server</param>
/// <param name="CanChoose">A new server that may still become a helper</param>
/// <param name="Helper">What the helper does, null for a server</param>
public sealed record HelperModeDto(bool Active, bool CanChoose, HelperStatusDto? Helper);

/// <summary>What a helper shows on its own page</summary>
/// <param name="Step"><c>PAIR</c> (it has no server yet), <c>FOLDERS</c> (it does not know where the comics are) or <c>RUN</c></param>
/// <param name="Server">The address of its server (after it was removed there: of the last one)</param>
/// <param name="Name">The name of this computer</param>
/// <param name="Version">The version of this program</param>
/// <param name="Phase">In the step <c>RUN</c>: <c>CONNECTING</c>, <c>WORKING</c>, <c>WAITING</c>, <c>SERVER_PAUSED</c> (its background work), <c>UNREACHABLE</c>, <c>OTHER_VERSION</c> or <c>PAUSED</c></param>
/// <param name="ServerVersion">With <c>OTHER_VERSION</c>: the version of the server</param>
/// <param name="Problem">What went wrong: <c>ADDRESS</c>, <c>CODE</c>, <c>UNREACHABLE</c>, <c>TOO_OLD</c> or <c>REMOVED</c>; null when nothing did</param>
/// <param name="Speed"><c>QUIET</c>, <c>BALANCED</c> or <c>FAST</c></param>
/// <param name="Holding">Books it works on or has waiting</param>
/// <param name="Books">Books searched since the program started</param>
/// <param name="Codes">Of those, books with a code</param>
/// <param name="LeftToServer">Books it could not read</param>
/// <param name="Bytes">Bytes of the pages read</param>
/// <param name="BytesFromServer">Of those, the bytes that came through the server instead of from a folder of this computer</param>
/// <param name="BooksPerMinute">Over the last minutes, null when it searched none</param>
/// <param name="BytesPerSecond">The pages read, over the same minutes; null when it read none</param>
/// <param name="ReadingShare">The part (0 to 1) of the search time of the last minutes that was spent waiting for pages (reading and unpacking them), the rest is the search itself; null when it searched none</param>
/// <param name="Last">The books searched last, the latest first</param>
/// <param name="Searches">The searches running side by side, each always in the same place; empty while none run</param>
/// <param name="Libraries">What the server has left to search, in the order it is searched; null when it has not said yet</param>
/// <param name="Minutes">The books of each of the last 30 minutes, the oldest first; the last one is not over</param>
public sealed record HelperStatusDto(string Step, string? Server, string Name, string Version, string? Phase, string? ServerVersion, string? Problem, string Speed,
    int Holding, int Books, int Codes, int LeftToServer, long Bytes, long BytesFromServer, double? BooksPerMinute, double? BytesPerSecond, double? ReadingShare,
    HelperSearchedDto[] Last, HelperSearchDto[] Searches, HelperLibraryDto[]? Libraries, HelperMinuteDto[] Minutes)
{
    /// <summary>With <c>OTHER_VERSION</c>: which of the two is the older one and needs an update, <c>HELPER</c> or <c>SERVER</c>; else null</summary>
    public string? Outdated { get; init; }
}

/// <summary>One of the searches of a helper</summary>
/// <param name="Step"><c>READING</c> (it waits for a page), <c>BARCODE</c> (it looks for a barcode), <c>TEXT</c> (it reads the text) or <c>IDLE</c> (it has no book)</param>
/// <param name="File">The file name of its book</param>
/// <param name="Library">The library of the book, null when the server has not said yet</param>
/// <param name="Seconds">How long the book has been searched</param>
public sealed record HelperSearchDto(string Step, string? File, string? Library, double Seconds);

/// <summary>What a library has left to search</summary>
/// <param name="Name">The library</param>
/// <param name="Barcodes">Books not searched for a barcode yet; one without gets its text read in the same go</param>
/// <param name="Texts">Books of which only the text is left to read</param>
public sealed record HelperLibraryDto(string Name, int Barcodes, int Texts);

/// <summary>A minute of a helper</summary>
/// <param name="Start">When it began (UTC)</param>
/// <param name="Books">Books searched</param>
/// <param name="Codes">Of those, books with a code</param>
/// <param name="Bytes">Their pages, encoded as in the comics</param>
public sealed record HelperMinuteDto(DateTime Start, int Books, int Codes, long Bytes);

/// <summary>A book a helper searched</summary>
/// <param name="File">Its file name</param>
/// <param name="Code">The code read in it, null when it has none that could be read</param>
public sealed record HelperSearchedDto(string File, string? Code);

/// <summary>Body of <c>POST helper-mode/pair</c></summary>
public sealed record HelperModePairDto(string? Server, string? Code, string? Name);

/// <summary>Body of <c>PUT helper-mode/speed</c></summary>
public sealed record HelperModeSpeedDto(string? Speed);

/// <summary>A folder of the server and where it is on the helper's computer</summary>
/// <param name="Library">The library</param>
/// <param name="Server">The folder on the server</param>
/// <param name="Local">The same folder here; empty: its pages are read through the server</param>
/// <param name="Found">The folder is there and may be the server's</param>
/// <param name="Other">The folder is there, but it has none of the server's comics (<paramref name="Found"/> is false)</param>
public sealed record HelperFolderDto(string? Library, string Server, string? Local, bool Found, bool Other = false);
