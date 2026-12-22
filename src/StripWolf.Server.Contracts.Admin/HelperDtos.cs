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
public sealed record HelperDto(string Id, string Name, DateTime CreatedDate, DateTime? LastSeenDate, string State, string? Version, int Holding, long Books, long Codes, double? BooksPerMinute);

/// <summary>A code for pairing a helper (<c>POST admin/helpers/code</c>); a new one replaces the one before</summary>
/// <param name="Code">The code to type on the other computer, as <c>ABCD-EFGH</c></param>
/// <param name="ExpiresDate">When it stops working (UTC); it also does once it was used</param>
public sealed record HelperCodeDto(string Code, DateTime ExpiresDate);
