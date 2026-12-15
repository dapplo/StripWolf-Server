using System.Text.Json.Serialization;
using StripWolf.Server.Contracts.Json;

namespace StripWolf.Server.Contracts.Komga;

/// <summary>Komga's user roles (USER is implicit and always reported)</summary>
public static class UserRoles
{
    public const string Admin = "ADMIN";
    public const string FileDownload = "FILE_DOWNLOAD";
    public const string PageStreaming = "PAGE_STREAMING";
    public const string KoboSync = "KOBO_SYNC";
    public const string KoreaderSync = "KOREADER_SYNC";
    public const string User = "USER";

    /// <summary>StripWolf addition: may upload books into writable libraries (admins always may)</summary>
    public const string Upload = "UPLOAD";

    /// <summary>
    /// StripWolf addition: may name a book an upload replaces (<c>replacesBookId</c>: the upload becomes a new book that takes its
    /// place; the original is only hidden, never changed or deleted), on top of <see cref="Upload"/>. Not granted by default;
    /// admins always may.
    /// </summary>
    public const string BookReplace = "BOOK_REPLACE";

    /// <summary>
    /// StripWolf addition: another server may copy book files from this one with this user's API key (the sync source API,
    /// docs/remote-sync.md), only from the libraries the user can see that an admin shares for syncing. Not granted by default; admins
    /// always may.
    /// </summary>
    public const string ServerSync = "SERVER_SYNC";

    /// <summary>
    /// StripWolf addition: may draw and correct the panels of book pages in the panel editor (<c>PUT books/{id}/panels/{number}</c>,
    /// docs/panels.md), in the books the user can see. Not granted by default; admins always may.
    /// </summary>
    public const string PanelEdit = "PANEL_EDIT";

    /// <summary>Roles that can be stored (USER is implied)</summary>
    public static readonly IReadOnlyList<string> Assignable = [Admin, FileDownload, PageStreaming, KoboSync, KoreaderSync, Upload, BookReplace, ServerSync, PanelEdit];
}

/// <summary>Komga's <c>UserDto</c> (v2). <see cref="AgeRestriction"/> is omitted when null (Komga: <c>NON_NULL</c>).</summary>
public sealed record UserDto
{
    public string Id { get; init; } = "";
    public string Email { get; init; } = "";
    public IReadOnlyList<string> Roles { get; init; } = [];
    public bool SharedAllLibraries { get; init; }
    public IReadOnlyList<string> SharedLibrariesIds { get; init; } = [];
    public IReadOnlyList<string> LabelsAllow { get; init; } = [];
    public IReadOnlyList<string> LabelsExclude { get; init; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AgeRestrictionDto? AgeRestriction { get; init; }
}

/// <summary>Age restriction of a user: <c>ALLOW_ONLY</c> (only series rated at most <see cref="Age"/>) or <c>EXCLUDE</c> (no series rated <see cref="Age"/> or more)</summary>
public sealed record AgeRestrictionDto(int Age, string Restriction);

/// <summary>Body of <c>PATCH /api/v2/users/{id}/password</c> and <c>/api/v2/users/me/password</c></summary>
public sealed record PasswordUpdateDto(string Password);

/// <summary>An API key. <see cref="Key"/> holds the secret only in the creation response, otherwise <c>******</c>.</summary>
public sealed record ApiKeyDto
{
    public string Id { get; init; } = "";
    public string UserId { get; init; } = "";
    public string Key { get; init; } = "";
    public string Comment { get; init; } = "";
    public DateTime CreatedDate { get; init; }
    public DateTime LastModifiedDate { get; init; }

    /// <summary>StripWolf addition (last field): when the key was last used (recorded at most hourly), null when never</summary>
    public DateTime? LastUsedDate { get; init; }
}

/// <summary>Body of <c>POST /api/v2/users/me/api-keys</c></summary>
public sealed record ApiKeyRequestDto(string Comment);
