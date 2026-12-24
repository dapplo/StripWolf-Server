namespace StripWolf.Server.Application.Persistence;

/// <summary>Port: see the adapter <c>ReferentialRepository</c></summary>
public interface IReferentialRepository
{
    Task<List<string>> GenresAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    Task<List<string>> SharingLabelsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Series tags only</summary>
    Task<List<string>> SeriesTagsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Series tags and the tags of their books (Komga's <c>/api/v1/tags</c>)</summary>
    Task<List<string>> TagsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Book tags (Komga's <c>/api/v1/tags/book</c>), scoped by library, series or read list</summary>
    Task<List<string>> BookTagsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    Task<List<string>> PublishersAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>The publishers of the books (each book's own, else its series'), spellings that differ only in case or accents once</summary>
    Task<List<string>> BookPublishersAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    Task<List<string>> LanguagesAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Age ratings as strings, "None" for series without one (as Komga)</summary>
    Task<List<string>> AgeRatingsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Release years of the series (from their books' earliest release date), newest first</summary>
    Task<List<string>> ReleaseYearsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Authors (name and role) of the books, optionally filtered by a name fragment and a role, sorted by name</summary>
    Task<List<Author>> AuthorsAsync(string? search, string? role, ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Distinct author names (optionally containing <paramref name="search"/>)</summary>
    Task<List<string>> AuthorNamesAsync(string? search, LibraryAccess access, CancellationToken cancellationToken = default);

    /// <summary>Distinct author roles</summary>
    Task<List<string>> AuthorRolesAsync(LibraryAccess access, CancellationToken cancellationToken = default);
}
