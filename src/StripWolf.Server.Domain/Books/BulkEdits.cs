using System.Globalization;

namespace StripWolf.Server.Domain;

/// <summary>
/// <c>POST /api/stripwolf/v1/series/metadata/bulk</c>: one change for many series. The lists add or remove single values and keep
/// the others (a tag added to a series keeps its other tags); a set field replaces the value. Null or empty: unchanged. Values of
/// genres, tags and sharing labels are compared and stored lower case, as Komga stores them. Every field the edit changes is
/// locked, as an edit in the metadata editor locks it, so a rescan keeps it.
/// </summary>
public sealed record SeriesBulkEdit(
    IReadOnlyList<string> SeriesIds,
    IReadOnlyList<string>? AddTags = null,
    IReadOnlyList<string>? RemoveTags = null,
    IReadOnlyList<string>? AddGenres = null,
    IReadOnlyList<string>? RemoveGenres = null,
    IReadOnlyList<string>? AddSharingLabels = null,
    IReadOnlyList<string>? RemoveSharingLabels = null,
    SeriesStatus? Status = null,
    string? Publisher = null,
    string? Language = null,
    int? AgeRating = null,
    ReadingDirection? ReadingDirection = null)
{
    /// <summary>True when the edit changes nothing at all</summary>
    public bool IsEmpty =>
        BulkValues.IsEmpty(AddTags) && BulkValues.IsEmpty(RemoveTags) && BulkValues.IsEmpty(AddGenres) && BulkValues.IsEmpty(RemoveGenres)
        && BulkValues.IsEmpty(AddSharingLabels) && BulkValues.IsEmpty(RemoveSharingLabels)
        && Status is null && Publisher is null && Language is null && AgeRating is null && ReadingDirection is null;

    /// <summary>The patch that applies this edit to one series, null when that series already has every value</summary>
    public SeriesMetadataUpdate? PatchFor(SeriesMetadata current)
    {
        var patch = new SeriesMetadataUpdate();
        var changed = false;
        if (BulkValues.Apply(current.Tags, AddTags, RemoveTags) is { } tags)
        {
            patch = patch with { Tags = new Optional<IReadOnlyList<string>?>(tags), TagsLock = true };
            changed = true;
        }
        if (BulkValues.Apply(current.Genres, AddGenres, RemoveGenres) is { } genres)
        {
            patch = patch with { Genres = new Optional<IReadOnlyList<string>?>(genres), GenresLock = true };
            changed = true;
        }
        if (BulkValues.Apply(current.SharingLabels, AddSharingLabels, RemoveSharingLabels) is { } labels)
        {
            patch = patch with { SharingLabels = new Optional<IReadOnlyList<string>?>(labels), SharingLabelsLock = true };
            changed = true;
        }
        if (Status is { } status && EnumNames.Of(status) != current.Status)
        {
            patch = patch with { Status = status, StatusLock = true };
            changed = true;
        }
        if (Publisher?.Trim() is { } publisher && publisher != current.Publisher)
        {
            patch = patch with { Publisher = publisher, PublisherLock = true };
            changed = true;
        }
        if (Language?.Trim() is { } language && language != current.Language)
        {
            patch = patch with { Language = language, LanguageLock = true };
            changed = true;
        }
        if (AgeRating is { } age && age != current.AgeRating)
        {
            patch = patch with { AgeRating = new Optional<int?>(age), AgeRatingLock = true };
            changed = true;
        }
        if (ReadingDirection is { } direction && EnumNames.Of(direction) != current.ReadingDirection)
        {
            patch = patch with { ReadingDirection = new Optional<ReadingDirection?>(direction), ReadingDirectionLock = true };
            changed = true;
        }
        return changed ? patch : null;
    }
}

/// <summary>
/// <c>POST /api/stripwolf/v1/books/metadata/bulk</c>: one change for many books. Tags and authors are added or removed one by one
/// (the others stay); <see cref="NumberShift"/> moves every book's number and sort number by the same amount (a number that is not a
/// plain number, like "3a", keeps its text and only its sort number moves). Changed fields are locked, as in the metadata editor.
/// </summary>
public sealed record BookBulkEdit(
    IReadOnlyList<string> BookIds,
    IReadOnlyList<string>? AddTags = null,
    IReadOnlyList<string>? RemoveTags = null,
    IReadOnlyList<Author>? AddAuthors = null,
    IReadOnlyList<Author>? RemoveAuthors = null,
    float? NumberShift = null)
{
    /// <summary>True when the edit changes nothing at all</summary>
    public bool IsEmpty =>
        BulkValues.IsEmpty(AddTags) && BulkValues.IsEmpty(RemoveTags) && (AddAuthors is null || AddAuthors.Count == 0)
        && (RemoveAuthors is null || RemoveAuthors.Count == 0) && NumberShift is null or 0;

    /// <summary>The patch that applies this edit to one book, null when it changes nothing for that book</summary>
    public BookMetadataUpdate? PatchFor(BookMetadata current)
    {
        var patch = new BookMetadataUpdate();
        var changed = false;
        if (BulkValues.Apply(current.Tags, AddTags, RemoveTags) is { } tags)
        {
            patch = patch with { Tags = new Optional<IReadOnlyList<string>?>(tags), TagsLock = true };
            changed = true;
        }
        if (ApplyAuthors(current.Authors) is { } authors)
        {
            patch = patch with
            {
                Authors = new Optional<IReadOnlyList<AuthorUpdate>?>(authors.Select(a => new AuthorUpdate(a.Name, a.Role)).ToList()),
                AuthorsLock = true,
            };
            changed = true;
        }
        if (NumberShift is { } shift && shift != 0 && float.IsFinite(shift))
        {
            var number = ShiftNumber(current.Number, shift);
            patch = patch with { NumberSort = current.NumberSort + shift, NumberSortLock = true };
            if (number != current.Number)
            {
                patch = patch with { Number = number, NumberLock = true };
            }
            changed = true;
        }
        return changed ? patch : null;
    }

    /// <summary>"3" shifted by 2 is "5", "1.5" by 1 is "2.5"; text that is not a plain number stays as it is</summary>
    public static string ShiftNumber(string number, float shift)
    {
        var text = number.Trim();
        if (text.Length == 0 || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
        {
            return number;
        }
        var shifted = value + (decimal)shift;
        return shifted.ToString("0.##########", CultureInfo.InvariantCulture);
    }

    private List<Author>? ApplyAuthors(IReadOnlyList<Author> current)
    {
        var result = current.ToList();
        foreach (var removed in RemoveAuthors ?? [])
        {
            result.RemoveAll(a => Same(a, removed));
        }
        foreach (var added in AddAuthors ?? [])
        {
            var author = new Author(added.Name.Trim(), added.Role.Trim().ToLowerInvariant());
            if (author.Name.Length > 0 && author.Role.Length > 0 && !result.Any(a => Same(a, author)))
            {
                result.Add(author);
            }
        }
        return result.Count == current.Count && result.SequenceEqual(current) ? null : result;
    }

    private static bool Same(Author a, Author b) =>
        string.Equals(a.Name.Trim(), b.Name.Trim(), StringComparison.OrdinalIgnoreCase) && string.Equals(a.Role.Trim(), b.Role.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>What a bulk edit did: how many items it changed, how many had every value already, how many it could not find</summary>
public sealed record BulkEditResult(int Changed, int Unchanged, int NotFound);

/// <summary><c>PUT /api/stripwolf/v1/series/read-progress</c>: marks many series read (<see cref="Completed"/>) or unread</summary>
public sealed record SeriesReadProgressBulk(IReadOnlyList<string> SeriesIds, bool Completed);

/// <summary>Set arithmetic of the bulk edits on lower-case value lists</summary>
public static class BulkValues
{
    public static bool IsEmpty(IReadOnlyList<string>? values) => values is null || values.All(string.IsNullOrWhiteSpace);

    /// <summary><paramref name="current"/> without <paramref name="remove"/>, plus <paramref name="add"/>; null when that is no change</summary>
    public static IReadOnlyList<string>? Apply(IReadOnlyList<string> current, IReadOnlyList<string>? add, IReadOnlyList<string>? remove)
    {
        if (IsEmpty(add) && IsEmpty(remove))
        {
            return null;
        }
        var removed = Normalize(remove).ToHashSet(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var value in current.Select(v => v.ToLowerInvariant()).Concat(Normalize(add)))
        {
            if (!removed.Contains(value) && !result.Contains(value, StringComparer.Ordinal))
            {
                result.Add(value);
            }
        }
        return result.SequenceEqual(current, StringComparer.Ordinal) ? null : result;
    }

    private static IEnumerable<string> Normalize(IReadOnlyList<string>? values) =>
        (values ?? []).Select(v => v.Trim().ToLowerInvariant()).Where(v => v.Length > 0);
}
