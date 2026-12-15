namespace StripWolf.Server.Web.Security;

/// <summary>Authorization policy names (Komga's roles)</summary>
public static class Policies
{
    public const string Admin = "admin";
    public const string FileDownload = "file-download";
    public const string PageStreaming = "page-streaming";

    /// <summary>The UPLOAD role or ADMIN</summary>
    public const string Upload = "upload";

    /// <summary>The SERVER_SYNC role or ADMIN: another server copies books through the sync source API</summary>
    public const string ServerSync = "server-sync";
}
