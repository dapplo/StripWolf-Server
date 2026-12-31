using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Domain;
using StripWolf.Server.Persistence.Sql;
using StripWolf.Formats.Naming;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>Manual metadata edits (Komga's PATCH <c>/series/{id}/metadata</c> and <c>/books/{id}/metadata</c>)</summary>
public sealed class MetadataRepository(Database database) : IMetadataRepository
{
    /// <summary>
    /// Applies a series metadata patch with Komga's semantics (see <see cref="SeriesMetadataUpdate"/>). Returns false when the
    /// series is not accessible. Throws <see cref="ArgumentException"/> for invalid values (blank title, negative age rating ...).
    /// </summary>
    public Task<bool> PatchSeriesAsync(string seriesId, SeriesMetadataUpdate patch, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        Validate(patch);
        return database.WriteAsync(session =>
        {
            if (SeriesRepository.GetMany(session, [seriesId], "", access).FirstOrDefault() is not { } series)
            {
                return false;
            }
            ApplySeries(session, series, patch);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Applies a patch computed from each series' current metadata (<paramref name="patchOf"/>, null: leave it as it is) to many
    /// series in one transaction. Series that are not accessible are counted as not found.
    /// </summary>
    public Task<BulkEditResult> PatchSeriesManyAsync(IReadOnlyList<string> seriesIds, Func<SeriesMetadata, SeriesMetadataUpdate?> patchOf, LibraryAccess access,
        CancellationToken cancellationToken = default)
    {
        var ids = seriesIds.Distinct(StringComparer.Ordinal).ToList();
        return database.WriteAsync(session =>
        {
            var found = SeriesRepository.GetMany(session, ids, "", access);
            var changed = 0;
            foreach (var series in found)
            {
                if (patchOf(series.Metadata) is { } patch)
                {
                    Validate(patch);
                    ApplySeries(session, series, patch);
                    changed++;
                }
            }
            return new BulkEditResult(changed, found.Count - changed, ids.Count - found.Count);
        }, cancellationToken);
    }

    private static void ApplySeries(DbSession session, Series series, SeriesMetadataUpdate patch)
    {
        var seriesId = series.Id;
        var m = series.Metadata;
        var title = patch.Title?.Trim() ?? m.Title;
        var titleSort = patch.TitleSort?.Trim() ?? m.TitleSort;
        var command = session.Command("""
            UPDATE series_metadata SET
                status = $status, status_lock = $statusLock, title = $title, title_key = $titleKey, title_lock = $titleLock,
                title_sort = $titleSort, title_sort_key = $titleSortKey, title_sort_lock = $titleSortLock, summary = $summary, summary_lock = $summaryLock,
                reading_direction = $direction, reading_direction_lock = $directionLock, publisher = $publisher, publisher_lock = $publisherLock,
                age_rating = $age, age_rating_lock = $ageLock, language = $language, language_lock = $languageLock,
                genres_lock = $genresLock, tags_lock = $tagsLock, total_book_count = $total, total_book_count_lock = $totalLock,
                sharing_labels_lock = $labelsLock, links_lock = $linksLock, alternate_titles_lock = $alternatesLock, last_modified_date = $now
            WHERE series_id = $s
            """);
        command.P("$status", patch.Status is { } status ? EnumNames.Of(status) : m.Status).P("$statusLock", patch.StatusLock ?? m.StatusLock)
            .P("$title", title).P("$titleKey", TextKey.Fold(title)).P("$titleLock", patch.TitleLock ?? m.TitleLock)
            .P("$titleSort", titleSort).P("$titleSortKey", TextKey.Fold(titleSort)).P("$titleSortLock", patch.TitleSortLock ?? m.TitleSortLock)
            .P("$summary", patch.Summary ?? m.Summary).P("$summaryLock", patch.SummaryLock ?? m.SummaryLock)
            .P("$direction", patch.ReadingDirection.IsSet
                ? (patch.ReadingDirection.Value is { } direction ? EnumNames.Of(direction) : null)
                : (m.ReadingDirection.Length == 0 ? null : m.ReadingDirection))
            .P("$directionLock", patch.ReadingDirectionLock ?? m.ReadingDirectionLock)
            .P("$publisher", patch.Publisher ?? m.Publisher).P("$publisherLock", patch.PublisherLock ?? m.PublisherLock)
            .P("$age", patch.AgeRating.Or(m.AgeRating)).P("$ageLock", patch.AgeRatingLock ?? m.AgeRatingLock)
            .P("$language", patch.Language ?? m.Language).P("$languageLock", patch.LanguageLock ?? m.LanguageLock)
            .P("$genresLock", patch.GenresLock ?? m.GenresLock).P("$tagsLock", patch.TagsLock ?? m.TagsLock)
            .P("$total", patch.TotalBookCount.Or(m.TotalBookCount)).P("$totalLock", patch.TotalBookCountLock ?? m.TotalBookCountLock)
            .P("$labelsLock", patch.SharingLabelsLock ?? m.SharingLabelsLock).P("$linksLock", patch.LinksLock ?? m.LinksLock)
            .P("$alternatesLock", patch.AlternateTitlesLock ?? m.AlternateTitlesLock)
            .P("$now", session.Now()).P("$s", seriesId);
        command.ExecuteNonQuery();
        if (patch.Genres.IsSet) MetadataWrites.ReplaceSeriesSet(session, seriesId, MetadataWrites.SeriesSet.Genres, patch.Genres.Value ?? []);
        if (patch.Tags.IsSet) MetadataWrites.ReplaceSeriesSet(session, seriesId, MetadataWrites.SeriesSet.Tags, patch.Tags.Value ?? []);
        if (patch.SharingLabels.IsSet) MetadataWrites.ReplaceSeriesSet(session, seriesId, MetadataWrites.SeriesSet.SharingLabels, patch.SharingLabels.Value ?? []);
        if (patch.Links.IsSet)
        {
            MetadataWrites.ReplaceSeriesLinks(session, seriesId, (patch.Links.Value ?? []).Select(l => new WebLink(l.Label!, l.Url!)));
        }
        if (patch.AlternateTitles.IsSet)
        {
            MetadataWrites.ReplaceAlternateTitles(session, seriesId, (patch.AlternateTitles.Value ?? []).Select(t => new AlternateTitle(t.Label!, t.Title!)));
        }
        var touch = session.Command("UPDATE series SET last_modified_date = $now WHERE id = $s");
        touch.P("$now", session.Now()).P("$s", seriesId);
        touch.ExecuteNonQuery();
        Writes.IndexSeries(session, seriesId);
        Writes.Log(session, ChangeKind.Series, seriesId);
        if (title != m.Title)
        {
            Writes.LogBooksOfSeries(session, seriesId);
        }
    }

    /// <summary>
    /// Applies a book metadata patch with Komga's semantics (see <see cref="BookMetadataUpdate"/>; ISBN keeps digits only).
    /// A patched number/numberSort is kept on later renumbering. Returns false when the book is not accessible.
    /// </summary>
    public Task<bool> PatchBookAsync(string bookId, BookMetadataUpdate patch, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        Validate(patch);
        return database.WriteAsync(session =>
        {
            if (BookRepository.GetMany(session, [bookId], "", access).FirstOrDefault() is not { } book)
            {
                return false;
            }
            ApplyBook(session, book, patch);
            MetadataWrites.RefreshSeriesAggregates(session, book.SeriesId);
            return true;
        }, cancellationToken);
    }

    /// <summary>
    /// Applies a patch computed from each book's current metadata (<paramref name="patchOf"/>, null: leave it as it is) to many
    /// books in one transaction; the aggregates of every touched series are refreshed once. Books that are not accessible are
    /// counted as not found.
    /// </summary>
    public Task<BulkEditResult> PatchBooksManyAsync(IReadOnlyList<string> bookIds, Func<BookMetadata, BookMetadataUpdate?> patchOf, LibraryAccess access,
        CancellationToken cancellationToken = default)
    {
        var ids = bookIds.Distinct(StringComparer.Ordinal).ToList();
        return database.WriteAsync(session =>
        {
            var found = BookRepository.GetMany(session, ids, "", access);
            var changed = 0;
            var series = new HashSet<string>(StringComparer.Ordinal);
            foreach (var book in found)
            {
                if (patchOf(book.Metadata) is { } patch)
                {
                    Validate(patch);
                    ApplyBook(session, book, patch);
                    series.Add(book.SeriesId);
                    changed++;
                }
            }
            foreach (var seriesId in series)
            {
                MetadataWrites.RefreshSeriesAggregates(session, seriesId);
            }
            return new BulkEditResult(changed, found.Count - changed, ids.Count - found.Count);
        }, cancellationToken);
    }

    private static void ApplyBook(DbSession session, Book book, BookMetadataUpdate patch)
    {
        var bookId = book.Id;
        var m = book.Metadata;
        var title = patch.Title?.Trim() ?? m.Title;
        var command = session.Command("""
            UPDATE book_metadata SET
                title = $title, title_key = $titleKey, title_lock = $titleLock, summary = $summary, summary_lock = $summaryLock,
                number = $number, number_lock = $numberLock, number_sort = $numberSort, number_sort_lock = $numberSortLock,
                number_source = CASE WHEN $numberPatched THEN 1 ELSE number_source END,
                release_date = $release, release_date_lock = $releaseLock, authors_lock = $authorsLock, tags_lock = $tagsLock,
                isbn = $isbn, isbn_lock = $isbnLock, isbn_source = $isbnSource, links_lock = $linksLock,
                reading_direction = $direction, reading_direction_lock = $directionLock,
                publisher = $publisher, publisher_lock = $publisherLock, last_modified_date = $now
            WHERE book_id = $b
            """);
        var isbn = patch.Isbn.IsSet ? new string((patch.Isbn.Value ?? "").Where(char.IsAsciiDigit).ToArray()) : m.Isbn;
        // an edited ISBN is the user's (or picked from a catalogue search); one that stays (the lock toggled, the same value sent again)
        // keeps its source
        var isbnSource = isbn.Length == 0 ? "" : isbn == m.Isbn && m.IsbnSource is { Length: > 0 } kept ? kept
            : patch.IsbnSource == IsbnSources.Matched ? IsbnSources.Matched : IsbnSources.User;
        command.P("$title", title).P("$titleKey", TextKey.Fold(title)).P("$titleLock", patch.TitleLock ?? m.TitleLock)
            .P("$summary", patch.Summary.IsSet ? patch.Summary.Value ?? "" : m.Summary).P("$summaryLock", patch.SummaryLock ?? m.SummaryLock)
            .P("$number", patch.Number?.Trim() ?? m.Number).P("$numberLock", patch.NumberLock ?? m.NumberLock)
            .P("$numberSort", patch.NumberSort ?? m.NumberSort).P("$numberSortLock", patch.NumberSortLock ?? m.NumberSortLock)
            .P("$numberPatched", patch.Number is not null || patch.NumberSort is not null)
            .P("$release", patch.ReleaseDate.Or(m.ReleaseDate)).P("$releaseLock", patch.ReleaseDateLock ?? m.ReleaseDateLock)
            .P("$authorsLock", patch.AuthorsLock ?? m.AuthorsLock).P("$tagsLock", patch.TagsLock ?? m.TagsLock)
            .P("$isbn", isbn).P("$isbnSource", isbnSource)
            .P("$isbnLock", patch.IsbnLock ?? m.IsbnLock).P("$linksLock", patch.LinksLock ?? m.LinksLock)
            .P("$direction", patch.ReadingDirection.IsSet
                ? patch.ReadingDirection.Value is { } direction ? EnumNames.Of(direction) : null
                : m.ReadingDirection.Length > 0 ? m.ReadingDirection : null)
            .P("$directionLock", patch.ReadingDirectionLock ?? m.ReadingDirectionLock)
            .P("$publisher", patch.Publisher.IsSet ? patch.Publisher.Value?.Trim() ?? "" : m.Publisher)
            .P("$publisherLock", patch.PublisherLock ?? m.PublisherLock)
            .P("$now", session.Now()).P("$b", bookId);
        command.ExecuteNonQuery();
        if (patch.Authors.IsSet)
        {
            MetadataWrites.ReplaceBookAuthors(session, bookId, (patch.Authors.Value ?? []).Select(a => new Author(a.Name ?? "", a.Role ?? "")));
        }
        if (patch.Tags.IsSet) MetadataWrites.ReplaceBookTags(session, bookId, patch.Tags.Value ?? []);
        if (patch.Links.IsSet)
        {
            MetadataWrites.ReplaceBookLinks(session, bookId, (patch.Links.Value ?? []).Select(l => new WebLink(l.Label!, l.Url!)));
        }
        // an edited field is the user's, even when it equals what a PDF filled
        var edited = new List<PdfMetadataSql.Field>();
        if (patch.Title is not null) edited.Add(PdfMetadataSql.Field.Title);
        if (patch.Summary.IsSet) edited.Add(PdfMetadataSql.Field.Summary);
        if (patch.Authors.IsSet) edited.Add(PdfMetadataSql.Field.Authors);
        if (patch.Tags.IsSet) edited.Add(PdfMetadataSql.Field.Tags);
        PdfMetadataSql.Forget(session, bookId, edited);
        var touch = session.Command("UPDATE book SET last_modified_date = $now WHERE id = $b");
        touch.P("$now", session.Now()).P("$b", bookId);
        touch.ExecuteNonQuery();
        Writes.IndexBook(session, bookId);
        Writes.Log(session, ChangeKind.Book, bookId);
    }

    private static void Validate(SeriesMetadataUpdate patch)
    {
        if (patch.Title is { } title && string.IsNullOrWhiteSpace(title)) throw new ArgumentException("title must not be blank");
        if (patch.TitleSort is { } sort && string.IsNullOrWhiteSpace(sort)) throw new ArgumentException("titleSort must not be blank");
        if (patch.AgeRating is { IsSet: true, Value: < 0 }) throw new ArgumentException("ageRating must be positive or zero");
        if (patch.TotalBookCount is { IsSet: true, Value: < 1 }) throw new ArgumentException("totalBookCount must be positive");
        if (patch.Links is { IsSet: true, Value: { } links } && links.Any(l => string.IsNullOrWhiteSpace(l.Label) || !IsUrl(l.Url)))
            throw new ArgumentException("links need a label and an absolute URL");
        if (patch.AlternateTitles is { IsSet: true, Value: { } titles } && titles.Any(t => string.IsNullOrWhiteSpace(t.Label) || string.IsNullOrWhiteSpace(t.Title)))
            throw new ArgumentException("alternateTitles need a label and a title");
    }

    private static void Validate(BookMetadataUpdate patch)
    {
        if (patch.Title is { } title && string.IsNullOrWhiteSpace(title)) throw new ArgumentException("title must not be blank");
        if (patch.Number is { } number && string.IsNullOrWhiteSpace(number)) throw new ArgumentException("number must not be blank");
        if (patch.NumberSort is { } sort && !float.IsFinite(sort)) throw new ArgumentException("numberSort must be a number");
        if (patch.Authors is { IsSet: true, Value: { } authors } && authors.Any(a => string.IsNullOrWhiteSpace(a.Name) || string.IsNullOrWhiteSpace(a.Role)))
            throw new ArgumentException("authors need a name and a role");
        if (patch.Links is { IsSet: true, Value: { } links } && links.Any(l => string.IsNullOrWhiteSpace(l.Label) || !IsUrl(l.Url)))
            throw new ArgumentException("links need a label and an absolute URL");
        if (patch.Isbn is { IsSet: true, Value: { Length: > 0 } isbn })
        {
            var digits = isbn.Count(char.IsAsciiDigit);
            if (digits is not (10 or 13)) throw new ArgumentException("isbn must have 10 or 13 digits");
        }
        if (patch.IsbnSource is not (null or IsbnSources.User or IsbnSources.Matched))
            throw new ArgumentException("isbnSource must be USER or MATCHED");
    }

    private static bool IsUrl(string? url) => Uri.TryCreate(url, UriKind.Absolute, out _);
}

/// <summary>Distinct values for filters (Komga's ReferentialController), within the caller's access, from non-deleted series</summary>
public sealed class ReferentialRepository(Database database) : IReferentialRepository
{
    public Task<List<string>> GenresAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default) =>
        SeriesValues("SELECT DISTINCT x.genre FROM series_genre x", "x.genre", scope, access, cancellationToken);

    public Task<List<string>> SharingLabelsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default) =>
        SeriesValues("SELECT DISTINCT x.label FROM series_sharing_label x", "x.label", scope, access, cancellationToken);

    /// <summary>Series tags only</summary>
    public Task<List<string>> SeriesTagsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default) =>
        SeriesValues("SELECT DISTINCT x.tag FROM series_tag x", "x.tag", scope, access, cancellationToken);

    /// <summary>Series tags and the tags of their books (Komga's <c>/api/v1/tags</c>)</summary>
    public Task<List<string>> TagsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default) =>
        SeriesValues("SELECT DISTINCT x.tag FROM (SELECT series_id, tag FROM series_tag UNION SELECT series_id, tag FROM series_books_tag) x", "x.tag", scope, access, cancellationToken);

    /// <summary>Book tags (Komga's <c>/api/v1/tags/book</c>), scoped by library, series or read list</summary>
    public Task<List<string>> BookTagsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var where = new List<string> { "b.deleted_date IS NULL", AccessSql.Books(access, p) };
            if (scope.LibraryId is { } l) where.Add($"b.library_id = {p.Add(l)}");
            if (scope.SeriesId is { } s) where.Add($"b.series_id = {p.Add(s)}");
            if (scope.ReadListId is { } r) where.Add($"b.id IN (SELECT book_id FROM readlist_book WHERE readlist_id = {p.Add(r)})");
            using var command = session.NewCommand($"""
                SELECT DISTINCT t.tag FROM book_tag t JOIN book b ON b.id = t.book_id JOIN series_metadata sm ON sm.series_id = b.series_id
                WHERE {string.Join(" AND ", where)} ORDER BY t.tag COLLATE NOCASE
                """);
            p.ApplyTo(command);
            return ReadStrings(command);
        }, cancellationToken);
    }

    public Task<List<string>> PublishersAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default) =>
        SeriesValues("SELECT DISTINCT sm.publisher FROM series_metadata x", "sm.publisher", scope, access, cancellationToken, "sm.publisher <> ''");

    public Task<List<string>> BookPublishersAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var where = ScopeWhere(scope, access, p);
            where.Add("b.deleted_date IS NULL");
            using var command = session.NewCommand($"""
                SELECT {BookPublisherSql.Effective} AS publisher_name FROM book b JOIN book_metadata bm ON bm.book_id = b.id
                JOIN series s ON s.id = b.series_id JOIN series_metadata sm ON sm.series_id = s.id
                WHERE {string.Join(" AND ", where)} GROUP BY publisher_name HAVING publisher_name <> '' ORDER BY COUNT(*) DESC, publisher_name
                """);
            p.ApplyTo(command);
            // spellings that the search takes for the same publisher are one entry: the most used one
            return ReadStrings(command).DistinctBy(TextKey.Fold, StringComparer.Ordinal).OrderBy(TextKey.Fold, StringComparer.Ordinal).ToList();
        }, cancellationToken);
    }

    public Task<List<string>> LanguagesAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default) =>
        SeriesValues("SELECT DISTINCT sm.language FROM series_metadata x", "sm.language", scope, access, cancellationToken, "sm.language <> ''");

    /// <summary>Age ratings as strings, "None" for series without one (as Komga)</summary>
    public Task<List<string>> AgeRatingsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default) =>
        SeriesValues("SELECT DISTINCT COALESCE(CAST(sm.age_rating AS TEXT), 'None') FROM series_metadata x", "sm.age_rating", scope, access, cancellationToken);

    /// <summary>Release years of the series (from their books' earliest release date), newest first</summary>
    public async Task<List<string>> ReleaseYearsAsync(ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        var years = await SeriesValues("SELECT DISTINCT substr(sm.books_release_date, 1, 4) FROM series_metadata x", "1", scope, access, cancellationToken,
            "sm.books_release_date IS NOT NULL").ConfigureAwait(false);
        years.Sort((a, b) => string.CompareOrdinal(b, a));
        return years;
    }

    /// <summary>Authors (name and role) of the books, optionally filtered by a name fragment and a role, sorted by name</summary>
    public Task<List<Author>> AuthorsAsync(string? search, string? role, ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var where = ScopeWhere(scope with { ReadListId = null }, access, p);
            if (!string.IsNullOrWhiteSpace(search)) where.Add($"instr(lower(x.name), lower({p.Add(search.Trim())})) > 0");
            if (!string.IsNullOrWhiteSpace(role)) where.Add($"x.role = {p.Add(role.Trim())}");
            // with a read list: the authors of its books (book_author), otherwise the per-series aggregation
            var source = scope.ReadListId is { } readList
                ? $"(SELECT ba.name, ba.role, b.series_id FROM {BookCreditSql.Of($"SELECT book_id FROM readlist_book WHERE readlist_id = {p.Add(readList)}")} ba JOIN book b ON b.id = ba.book_id WHERE b.deleted_date IS NULL)"
                : "series_books_author";
            using var command = session.NewCommand($"""
                SELECT DISTINCT x.name, x.role FROM {source} x JOIN series s ON s.id = x.series_id JOIN series_metadata sm ON sm.series_id = s.id
                WHERE {string.Join(" AND ", where)} ORDER BY x.name COLLATE NOCASE, x.role LIMIT 10000
                """);
            p.ApplyTo(command);
            var list = new List<Author>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new Author(reader.GetString(0), reader.GetString(1)));
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>Distinct author names (optionally containing <paramref name="search"/>)</summary>
    public async Task<List<string>> AuthorNamesAsync(string? search, LibraryAccess access, CancellationToken cancellationToken = default)
    {
        var authors = await AuthorsAsync(search, null, ReferentialScope.None, access, cancellationToken).ConfigureAwait(false);
        return authors.Select(a => a.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Distinct author roles</summary>
    public async Task<List<string>> AuthorRolesAsync(LibraryAccess access, CancellationToken cancellationToken = default)
    {
        var authors = await AuthorsAsync(null, null, ReferentialScope.None, access, cancellationToken).ConfigureAwait(false);
        return authors.Select(a => a.Role).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private Task<List<string>> SeriesValues(string selectFrom, string orderColumn, ReferentialScope scope, LibraryAccess access, CancellationToken cancellationToken, string? extra = null)
    {
        return database.ReadAsync(session =>
        {
            var p = new SqlParams();
            var where = ScopeWhere(scope, access, p);
            if (extra is not null)
            {
                where.Add(extra);
            }
            using var command = session.NewCommand($"""
                {selectFrom} JOIN series s ON s.id = x.series_id JOIN series_metadata sm ON sm.series_id = s.id
                WHERE {string.Join(" AND ", where)} ORDER BY {orderColumn} COLLATE NOCASE
                """);
            p.ApplyTo(command);
            return ReadStrings(command);
        }, cancellationToken);
    }

    private static List<string> ScopeWhere(ReferentialScope scope, LibraryAccess access, SqlParams p)
    {
        var where = new List<string> { "s.deleted_date IS NULL", AccessSql.Series(access, p) };
        if (scope.LibraryId is { } l) where.Add($"s.library_id = {p.Add(l)}");
        if (scope.CollectionId is { } c) where.Add($"s.id IN (SELECT series_id FROM collection_series WHERE collection_id = {p.Add(c)})");
        if (scope.SeriesId is { } s) where.Add($"s.id = {p.Add(s)}");
        // series lists scoped by a read list: the series of its books (authors therefore come from those series' books)
        if (scope.ReadListId is { } r) where.Add($"s.id IN (SELECT b.series_id FROM readlist_book rb JOIN book b ON b.id = rb.book_id WHERE rb.readlist_id = {p.Add(r)})");
        return where;
    }

    private static List<string> ReadStrings(Microsoft.Data.Sqlite.SqliteCommand command)
    {
        var list = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
            {
                list.Add(reader.GetString(0));
            }
        }
        return list;
    }
}
