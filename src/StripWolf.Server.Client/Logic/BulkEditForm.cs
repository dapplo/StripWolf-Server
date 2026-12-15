using System.Globalization;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The fields of the bulk edit dialog as typed (picked values, "" or none for "keep as is") and the request they make. Only what
/// was filled in goes into the request, so an empty field never changes anything.
/// </summary>
public sealed class BulkEditForm
{
    public IReadOnlyList<string> AddTags { get; set; } = [];
    public IReadOnlyList<string> RemoveTags { get; set; } = [];
    public IReadOnlyList<string> AddGenres { get; set; } = [];
    public IReadOnlyList<string> RemoveGenres { get; set; } = [];
    public IReadOnlyList<string> AddLabels { get; set; } = [];
    public IReadOnlyList<string> RemoveLabels { get; set; } = [];
    /// <summary>A Komga status name (ENDED ...) or "" to keep</summary>
    public string Status { get; set; } = "";
    /// <summary>A Komga reading direction name or "" to keep</summary>
    public string Direction { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Language { get; set; } = "";
    public string AgeRating { get; set; } = "";
    public string AddAuthorName { get; set; } = "";
    public string AddAuthorRole { get; set; } = "writer";
    public string RemoveAuthorName { get; set; } = "";
    public string RemoveAuthorRole { get; set; } = "writer";
    public string NumberShift { get; set; } = "";

    /// <summary>The roles offered for authors (Komga's)</summary>
    public static readonly IReadOnlyList<string> Roles = ["writer", "penciller", "inker", "colorist", "letterer", "cover", "editor", "translator"];

    /// <summary>["Kids", " Fantasy ", "", "kids"] → ["kids", "fantasy"]; each picked value stays whole, whatever characters it holds</summary>
    public static IReadOnlyList<string> Values(IEnumerable<string> picked) =>
        picked.Select(v => v.Trim()).Where(v => v.Length > 0)
            .Select(v => v.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The series request, or null when nothing was filled in or a value is invalid (<paramref name="error"/>)</summary>
    public SeriesBulkEditDto? ForSeries(IReadOnlyList<string> ids, out string? error)
    {
        error = null;
        int? age = null;
        if (AgeRating.Trim().Length > 0)
        {
            if (!int.TryParse(AgeRating.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed > 99)
            {
                error = "ageRating";
                return null;
            }
            age = parsed;
        }
        var dto = new SeriesBulkEditDto(ids,
            OrNull(Values(AddTags)), OrNull(Values(RemoveTags)),
            OrNull(Values(AddGenres)), OrNull(Values(RemoveGenres)),
            OrNull(Values(AddLabels)), OrNull(Values(RemoveLabels)),
            ParseStatus(Status), Blank(Publisher), Blank(Language), age, ParseDirection(Direction));
        return dto is { AddTags: null, RemoveTags: null, AddGenres: null, RemoveGenres: null, AddSharingLabels: null, RemoveSharingLabels: null,
            Status: null, Publisher: null, Language: null, AgeRating: null, ReadingDirection: null } ? null : dto;
    }

    /// <summary>The books request, or null when nothing was filled in or a value is invalid (<paramref name="error"/>)</summary>
    public BookBulkEditDto? ForBooks(IReadOnlyList<string> ids, out string? error)
    {
        error = null;
        float? shift = null;
        if (NumberShift.Trim().Length > 0)
        {
            if (!float.TryParse(NumberShift.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) || !float.IsFinite(parsed)
                || Math.Abs(parsed) > 100_000)
            {
                error = "numberShift";
                return null;
            }
            shift = parsed == 0 ? null : parsed;
        }
        IReadOnlyList<AuthorDto>? add = AddAuthorName.Trim().Length > 0 ? [new AuthorDto(AddAuthorName.Trim(), Role(AddAuthorRole))] : null;
        IReadOnlyList<AuthorDto>? remove = RemoveAuthorName.Trim().Length > 0 ? [new AuthorDto(RemoveAuthorName.Trim(), Role(RemoveAuthorRole))] : null;
        var dto = new BookBulkEditDto(ids, OrNull(Values(AddTags)), OrNull(Values(RemoveTags)), add, remove, shift);
        return dto is { AddTags: null, RemoveTags: null, AddAuthors: null, RemoveAuthors: null, NumberShift: null } ? null : dto;
    }

    private static string Role(string role) => role.Trim().Length == 0 ? "writer" : role.Trim().ToLowerInvariant();

    private static IReadOnlyList<string>? OrNull(IReadOnlyList<string> values) => values.Count == 0 ? null : values;

    private static string? Blank(string text) => text.Trim().Length == 0 ? null : text.Trim();

    private static SeriesStatus? ParseStatus(string value) => value switch
    {
        "ENDED" => SeriesStatus.Ended,
        "ONGOING" => SeriesStatus.Ongoing,
        "ABANDONED" => SeriesStatus.Abandoned,
        "HIATUS" => SeriesStatus.Hiatus,
        _ => null,
    };

    private static ReadingDirection? ParseDirection(string value) => value switch
    {
        "LEFT_TO_RIGHT" => ReadingDirection.LeftToRight,
        "RIGHT_TO_LEFT" => ReadingDirection.RightToLeft,
        "VERTICAL" => ReadingDirection.Vertical,
        "WEBTOON" => ReadingDirection.Webtoon,
        _ => null,
    };
}
