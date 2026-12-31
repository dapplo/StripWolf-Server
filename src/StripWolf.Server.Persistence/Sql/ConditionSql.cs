using StripWolf.Server.Domain;
using StripWolf.Server.Domain.Search;
using StripWolf.Formats.Naming;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>
/// Translates the search AST into a SQL predicate, following Komga's SeriesSearchHelper/BookSearchHelper.
/// Only column names from this class are written into the SQL; every value is a parameter.
/// Series queries use the aliases s (series), sm (series_metadata), rs (read_progress_series of the user);
/// book queries b (book), bm (book_metadata), md (media), r (read_progress of the user), sm (series_metadata of the book's series).
/// </summary>
internal sealed class ConditionSql(SearchTarget target, SqlParams p, DateTime nowUtc)
{
    /// <summary>The first collection id of an <c>is</c> condition (for the <c>collection.number</c> sort)</summary>
    public string? CollectionId { get; private set; }

    /// <summary>The first read list id of an <c>is</c> condition (for the <c>readList.number</c> sort)</summary>
    public string? ReadListId { get; private set; }

    /// <summary>The predicate, "1" for no condition</summary>
    public string Translate(SearchCondition? condition) => Visit(condition) ?? "1";

    // null = Komga's noCondition (neutral in AND and OR)
    private string? Visit(SearchCondition? condition)
    {
        switch (condition)
        {
            case null:
                return null;
            case AllOfCondition all:
                return Combine(all.Conditions, " AND ");
            case AnyOfCondition any:
                return Combine(any.Conditions, " OR ");
            case BooleanCondition b:
                return Boolean(b);
            case StringCondition s:
                return String(s);
            case NumericCondition n:
                return Numeric(n);
            case DateCondition d:
                return Date(d);
            case AuthorCondition a:
                return Author(a);
            case NotableEntityCondition ne:
                // notable entities are not stored: nothing "is" one, everything "isNot"
                return ne.Operator == SearchOperator.Is ? "0" : null;
            case PosterCondition poster:
                return Poster(poster);
            case ShelfCondition shelf:
                return Shelf(shelf);
            default:
                throw new NotSupportedException("Unsupported search condition " + condition.GetType().Name);
        }
    }

    private string? Combine(IReadOnlyList<SearchCondition> conditions, string separator)
    {
        List<string>? parts = null;
        foreach (var condition in conditions)
        {
            if (Visit(condition) is { } sql)
            {
                (parts ??= []).Add(sql);
            }
        }
        return parts switch
        {
            null => null,
            [var single] => single,
            _ => "(" + string.Join(separator, parts) + ")",
        };
    }

    private bool IsSeries => target == SearchTarget.Series;

    // the same rule as for users limited to shelves (AccessSql); a book is on a shelf when its series is
    private string? Shelf(ShelfCondition condition)
    {
        if (condition.Shelf is not { } shelf)
        {
            // unknown or not visible: nothing is on it
            return condition.Operator == SearchOperator.Is ? "0" : null;
        }
        var predicate = IsSeries
            ? AccessSql.ShelfPredicate(shelf, p, "s.library_id", "s.id")
            : AccessSql.ShelfPredicate(shelf, p, "b.library_id", "b.series_id");
        return condition.Operator == SearchOperator.Is ? predicate : "NOT " + predicate;
    }

    /// <summary>The server's CBZ took the place of the book's original</summary>
    private const string OriginalReplaced = "SELECT 1 FROM book_file_write x WHERE x.book_id = b.id AND x.original_replaced_date IS NOT NULL";

    private static string Exists(string subquery, bool exists) => (exists ? "EXISTS (" : "NOT EXISTS (") + subquery + ")";

    private string Boolean(BooleanCondition condition)
    {
        return condition.Field switch
        {
            SearchField.Deleted => IsSeries
                ? (condition.Value ? "s.deleted_date IS NOT NULL" : "s.deleted_date IS NULL")
                : (condition.Value ? "b.deleted_date IS NOT NULL" : "b.deleted_date IS NULL"),
            SearchField.OneShot => (IsSeries ? "s.oneshot = " : "b.oneshot = ") + (condition.Value ? "1" : "0"),
            SearchField.Complete when IsSeries => condition.Value
                ? "(sm.total_book_count IS NOT NULL AND sm.total_book_count = s.book_count)"
                : "(sm.total_book_count IS NOT NULL AND sm.total_book_count <> s.book_count)",
            // StripWolf extensions (books only)
            SearchField.ComicInfo when !IsSeries => Exists("SELECT 1 FROM book_comicinfo x WHERE x.book_id = b.id", condition.Value),
            SearchField.Manga when !IsSeries => Exists("SELECT 1 FROM book_comicinfo x WHERE x.book_id = b.id AND x.manga IN ('Yes', 'YesAndRightToLeft')", condition.Value),
            SearchField.BlackAndWhite when !IsSeries => Exists("SELECT 1 FROM book_comicinfo x WHERE x.book_id = b.id AND x.black_and_white = 'Yes'", condition.Value),
            SearchField.Solid when !IsSeries => condition.Value ? "md.solid = 1" : "md.solid = 0",
            // a CBZ beside the original, or one that took its place
            SearchField.Converted when !IsSeries => condition.Value
                ? $"(b.converted_file IS NOT NULL OR {Exists(OriginalReplaced, true)})"
                : $"(b.converted_file IS NULL AND {Exists(OriginalReplaced, false)})",
            SearchField.OriginalReplaced when !IsSeries =>
                Exists(OriginalReplaced, condition.Value),
            SearchField.Uploaded when !IsSeries => condition.Value ? "b.uploaded_date IS NOT NULL" : "b.uploaded_date IS NULL",
            SearchField.DoublePage when !IsSeries => Exists("SELECT 1 FROM media_page x WHERE x.book_key = b.book_key AND x.double_page = 1", condition.Value),
            _ => throw Unsupported(condition.Field),
        };
    }

    private string String(StringCondition condition)
    {
        var op = condition.Operator;
        var value = condition.Value;
        switch (condition.Field)
        {
            case SearchField.LibraryId:
                return Equality(IsSeries ? "s.library_id" : "b.library_id", op, value!);
            case SearchField.Folder when IsSeries:
                return Equality("s.folder", op, value!);
            case SearchField.SeriesId when !IsSeries:
                return Equality("b.series_id", op, value!);
            case SearchField.CollectionId when IsSeries:
                if (op == SearchOperator.Is)
                {
                    CollectionId ??= value;
                }
                return Membership("s.id", op, $"SELECT series_id FROM collection_series WHERE collection_id = {p.Add(value)}");
            case SearchField.ReadListId when !IsSeries:
                if (op == SearchOperator.Is)
                {
                    ReadListId ??= value;
                }
                return Membership("b.id", op, $"SELECT book_id FROM readlist_book WHERE readlist_id = {p.Add(value)}");
            case SearchField.Title:
                return Text(IsSeries ? "sm.title_key" : "bm.title_key", op, value!);
            case SearchField.TitleSort when IsSeries:
                return Text("sm.title_sort_key", op, value!);
            // for books (StripWolf extension): the publisher that applies to the book, ignoring case and accents as people's names do
            // (catalogues write "Glenat" and "Glénat"), and the language of its series
            case SearchField.Publisher when !IsSeries:
                return Text($"sw_fold({BookPublisherSql.Effective})", op, value!);
            case SearchField.Publisher:
                return Equality("sm.publisher", op, value!, noCase: true);
            case SearchField.Language:
                return Equality("sm.language", op, value!, noCase: true);
            case SearchField.SeriesStatus when IsSeries:
                return Equality("sm.status", op, value!);
            case SearchField.MediaStatus when !IsSeries:
                return Equality("md.status", op, value!);
            case SearchField.MediaProfile when !IsSeries:
            {
                var types = p.Add(Sql.Db.JsonArray(MediaProfiles.MediaTypesOf(value!)));
                return op == SearchOperator.Is
                    ? $"md.media_type IN (SELECT value FROM json_each({types}))"
                    : $"md.media_type NOT IN (SELECT value FROM json_each({types}))";
            }
            case SearchField.Tag:
                return IsSeries
                    ? NullableMembership("s.id", op, value,
                        v => $"SELECT series_id FROM series_tag WHERE tag = {v} UNION SELECT series_id FROM series_books_tag WHERE tag = {v}",
                        "SELECT series_id FROM series_tag UNION SELECT series_id FROM series_books_tag")
                    : NullableMembership("b.id", op, value, v => $"SELECT book_id FROM book_tag WHERE tag = {v}", "SELECT book_id FROM book_tag");
            case SearchField.Genre when IsSeries:
                return NullableMembership("s.id", op, value, v => $"SELECT series_id FROM series_genre WHERE genre = {v}", "SELECT series_id FROM series_genre");
            case SearchField.SharingLabel when IsSeries:
                return NullableMembership("s.id", op, value, v => $"SELECT series_id FROM series_sharing_label WHERE label = {v}", "SELECT series_id FROM series_sharing_label");
            case SearchField.ReadStatus:
                return IsSeries ? SeriesReadStatus(op, value!) : BookReadStatus(op, value!);
            // StripWolf extensions (books only)
            case SearchField.Character when !IsSeries:
                return NullableMembership("b.id", op, value, v => $"SELECT book_id FROM book_character WHERE name = {v}", "SELECT book_id FROM book_character");
            case SearchField.Team when !IsSeries:
                return NullableMembership("b.id", op, value, v => $"SELECT book_id FROM book_team WHERE name = {v}", "SELECT book_id FROM book_team");
            case SearchField.Location when !IsSeries:
                return NullableMembership("b.id", op, value, v => $"SELECT book_id FROM book_location WHERE name = {v}", "SELECT book_id FROM book_location");
            case SearchField.PageType when !IsSeries:
                // page_type holds canonical names separated by single spaces
                return Membership("b.book_key", op,
                    $"SELECT book_key FROM media_page WHERE page_type IS NOT NULL AND instr(' ' || page_type || ' ', ' ' || {p.Add(value)} || ' ') > 0");
            case SearchField.FileName when !IsSeries:
                // the last path segment of the file (either separator)
                return Text("sw_fold(substr(b.url, length(rtrim(b.url, replace(replace(b.url, '/', ''), '\\', ''))) + 1))", op, value!);
            case SearchField.FilePath when !IsSeries:
                return Text("sw_fold(b.url)", op, value!);
            case SearchField.AuthorName when !IsSeries:
                // any author of the book (any role) matches; the negated operators match books where no author matches
                return NegatableMembership("b.id", op, positive => $"SELECT book_id FROM {BookCreditSql.All} WHERE {Text("sw_fold(name)", positive, value!)}");
            case SearchField.Isbn when !IsSeries:
                return op switch
                {
                    SearchOperator.IsNull => "bm.isbn = ''",
                    SearchOperator.IsNotNull => "bm.isbn <> ''",
                    // ISBNs are stored as digits (and X); hyphens and spaces in the value are ignored
                    _ => "(bm.isbn <> '' AND " + Text("lower(bm.isbn)", op, value!.Replace("-", "").Replace(" ", "")) + ")",
                };
            case SearchField.Upc when !IsSeries:
            {
                // the North American issue UPC (with its 5-digit add-on) from the barcode or the ComicInfo GTIN; matched as digits only
                // ("0759606095582 00111" and "075960609558200111" both match), the negated operators match books without such a UPC too
                const string exists = $"EXISTS (SELECT 1 FROM book_gtin g WHERE g.book_id = b.id AND {UpcSql.IsUpc}";
                if (op is SearchOperator.IsNull or SearchOperator.IsNotNull)
                {
                    return op == SearchOperator.IsNotNull ? exists + ")" : "NOT " + exists + ")";
                }
                var digits = new string(value!.Where(char.IsAsciiDigit).ToArray());
                var negated = op is SearchOperator.IsNot or SearchOperator.DoesNotContain or SearchOperator.DoesNotBeginWith or SearchOperator.DoesNotEndWith;
                var positive = op switch
                {
                    SearchOperator.IsNot => SearchOperator.Is,
                    SearchOperator.DoesNotContain => SearchOperator.Contains,
                    SearchOperator.DoesNotBeginWith => SearchOperator.BeginsWith,
                    SearchOperator.DoesNotEndWith => SearchOperator.EndsWith,
                    _ => op,
                };
                var match = $"{exists} AND {Text("replace(g.gtin, '+', '')", positive, digits)})";
                return negated ? "NOT " + match : match;
            }
            case SearchField.IsbnSource when !IsSeries:
                return op == SearchOperator.Is
                    ? $"(bm.isbn <> '' AND bm.isbn_source = {p.Add(value)})"
                    : $"(bm.isbn = '' OR bm.isbn_source <> {p.Add(value)})";
            case SearchField.Barcode when !IsSeries:
            {
                var match = value == "NOT_SCANNED"
                    ? "NOT EXISTS (SELECT 1 FROM book_barcode x WHERE x.book_id = b.id)"
                    : $"EXISTS (SELECT 1 FROM book_barcode x WHERE x.book_id = b.id AND x.result = {p.Add(value)})";
                return op == SearchOperator.Is ? match : "NOT " + match;
            }
            case SearchField.Panels when !IsSeries:
            {
                // docs/panels.md; COMPLETE: as many reviewed pages as the book has pages
                var match = value switch
                {
                    "ACBF" => "EXISTS (SELECT 1 FROM page_panel x WHERE x.book_id = b.id AND x.source = 'ACBF')",
                    "REVIEWED" => "EXISTS (SELECT 1 FROM page_panel x WHERE x.book_id = b.id AND x.reviewed = 1)",
                    "COMPLETE" => "(SELECT COUNT(*) FROM page_panel x WHERE x.book_id = b.id AND x.reviewed = 1) >= (SELECT MAX(md.page_count, 1) FROM media md WHERE md.book_id = b.id)",
                    "DETECTED" => "(EXISTS (SELECT 1 FROM page_panel x WHERE x.book_id = b.id) AND NOT EXISTS (SELECT 1 FROM page_panel x WHERE x.book_id = b.id AND x.reviewed = 1))",
                    _ => "NOT EXISTS (SELECT 1 FROM page_panel x WHERE x.book_id = b.id)",
                };
                return op == SearchOperator.Is ? match : "NOT " + match;
            }
            case SearchField.IsbnLookup when !IsSeries:
            {
                // book_isbn_lookup.fields lists the filled fields ("title:KB,links:KB"), each field once; it filled something unless the
                // list is empty or holds only the catalogue links. The five values split every book: filled wins over the result.
                const string filled = "(x.fields <> '' AND NOT (x.fields = 'links' OR (x.fields LIKE 'links:%' AND instr(x.fields, ',') = 0)))";
                var match = value switch
                {
                    "NOT_LOOKED_UP" => "NOT EXISTS (SELECT 1 FROM book_isbn_lookup x WHERE x.book_id = b.id)",
                    "FILLED" => $"EXISTS (SELECT 1 FROM book_isbn_lookup x WHERE x.book_id = b.id AND {filled})",
                    "NOTHING_FILLED" => $"EXISTS (SELECT 1 FROM book_isbn_lookup x WHERE x.book_id = b.id AND x.result IN ('APPLIED', 'PARTIAL') AND NOT {filled})",
                    _ => $"EXISTS (SELECT 1 FROM book_isbn_lookup x WHERE x.book_id = b.id AND x.result = {p.Add(value)} AND NOT {filled})",
                };
                return op == SearchOperator.Is ? match : "NOT " + match;
            }
            case SearchField.FileFormat when !IsSeries:
            {
                var types = p.Add(Sql.Db.JsonArray(BookSearchValues.MediaTypesOf(value!)));
                return op == SearchOperator.Is
                    ? $"md.media_type IN (SELECT value FROM json_each({types}))"
                    : $"md.media_type NOT IN (SELECT value FROM json_each({types}))";
            }
            default:
                throw Unsupported(condition.Field);
        }
    }

    // the operator without its negation (doesNotContain -> contains, ...)
    private static SearchOperator Positive(SearchOperator op) => op switch
    {
        SearchOperator.IsNot => SearchOperator.Is,
        SearchOperator.DoesNotContain => SearchOperator.Contains,
        SearchOperator.DoesNotBeginWith => SearchOperator.BeginsWith,
        SearchOperator.DoesNotEndWith => SearchOperator.EndsWith,
        _ => op,
    };

    private static string NegatableMembership(string column, SearchOperator op, Func<SearchOperator, string> subquery)
    {
        var negated = Positive(op) != op;
        return Membership(column, negated ? SearchOperator.IsNot : SearchOperator.Is, subquery(Positive(op)));
    }

    private string Equality(string column, SearchOperator op, string value, bool noCase = false)
    {
        var collate = noCase ? " COLLATE NOCASE" : "";
        return op switch
        {
            SearchOperator.Is => $"{column} = {p.Add(value)}{collate}",
            SearchOperator.IsNot => $"{column} <> {p.Add(value)}{collate}",
            _ => throw new NotSupportedException(),
        };
    }

    private static string Membership(string column, SearchOperator op, string subquery)
    {
        return op == SearchOperator.Is ? $"{column} IN ({subquery})" : $"{column} NOT IN ({subquery})";
    }

    private string NullableMembership(string column, SearchOperator op, string? value, Func<string, string> equals, string any)
    {
        return op switch
        {
            SearchOperator.Is => $"{column} IN ({equals(p.Add(value))})",
            SearchOperator.IsNot => $"{column} NOT IN ({equals(p.Add(value))})",
            SearchOperator.IsNull => $"{column} NOT IN ({any})",
            SearchOperator.IsNotNull => $"{column} IN ({any})",
            _ => throw new NotSupportedException(),
        };
    }

    // accent- and case-insensitive string operators on a folded *_key column (Komga: udfStripAccents + ignore case)
    private string Text(string keyColumn, SearchOperator op, string value)
    {
        var v = p.Add(TextKey.Fold(value));
        return op switch
        {
            SearchOperator.Is => $"{keyColumn} = {v}",
            SearchOperator.IsNot => $"{keyColumn} <> {v}",
            SearchOperator.Contains => $"instr({keyColumn}, {v}) > 0",
            SearchOperator.DoesNotContain => $"instr({keyColumn}, {v}) = 0",
            SearchOperator.BeginsWith => $"substr({keyColumn}, 1, length({v})) = {v}",
            SearchOperator.DoesNotBeginWith => $"substr({keyColumn}, 1, length({v})) <> {v}",
            SearchOperator.EndsWith => $"(length({keyColumn}) >= length({v}) AND substr({keyColumn}, length({keyColumn}) - length({v}) + 1) = {v})",
            SearchOperator.DoesNotEndWith => $"NOT (length({keyColumn}) >= length({v}) AND substr({keyColumn}, length({keyColumn}) - length({v}) + 1) = {v})",
            _ => throw new NotSupportedException(),
        };
    }

    private static string SeriesReadStatus(SearchOperator op, string status)
    {
        // rs is the user's read_progress_series row: absent when nothing was read
        var isOp = op == SearchOperator.Is;
        return status switch
        {
            "UNREAD" => isOp ? "rs.series_id IS NULL" : "rs.series_id IS NOT NULL",
            "READ" => isOp ? "rs.read_count = s.book_count" : "(rs.series_id IS NULL OR rs.read_count <> s.book_count)",
            "IN_PROGRESS" => isOp ? "rs.read_count <> s.book_count" : "(rs.series_id IS NULL OR rs.read_count = s.book_count)",
            _ => throw new NotSupportedException(),
        };
    }

    private static string BookReadStatus(SearchOperator op, string status)
    {
        var isOp = op == SearchOperator.Is;
        return status switch
        {
            "UNREAD" => isOp ? "r.completed IS NULL" : "r.completed IS NOT NULL",
            "READ" => isOp ? "r.completed = 1" : "(r.completed IS NULL OR r.completed = 0)",
            "IN_PROGRESS" => isOp ? "r.completed = 0" : "(r.completed IS NULL OR r.completed = 1)",
            _ => throw new NotSupportedException(),
        };
    }

    private string Numeric(NumericCondition condition)
    {
        var (column, nullable) = condition.Field switch
        {
            SearchField.NumberSort when !IsSeries => ("bm.number_sort", false),
            SearchField.AgeRating when IsSeries => ("sm.age_rating", true),
            SearchField.PageCount when !IsSeries => ("md.page_count", false),
            SearchField.FileSize when !IsSeries => ("b.file_size", false),
            // the book's largest page (pages without a known size do not count; a book without any is null and never matches)
            SearchField.PageWidth when !IsSeries => ("(SELECT max(x.width) FROM media_page x WHERE x.book_key = b.book_key)", true),
            SearchField.PageHeight when !IsSeries => ("(SELECT max(x.height) FROM media_page x WHERE x.book_key = b.book_key)", true),
            _ => throw Unsupported(condition.Field),
        };
        return condition.Operator switch
        {
            SearchOperator.Is => $"{column} = {p.Add(condition.Value)}",
            SearchOperator.IsNot => nullable ? $"({column} <> {p.Add(condition.Value)} OR {column} IS NULL)" : $"{column} <> {p.Add(condition.Value)}",
            // Komga uses greaterOrEqual / lessOrEqual
            SearchOperator.GreaterThan => $"{column} >= {p.Add(condition.Value)}",
            SearchOperator.LessThan => $"{column} <= {p.Add(condition.Value)}",
            SearchOperator.IsNull => $"{column} IS NULL",
            SearchOperator.IsNotNull => $"{column} IS NOT NULL",
            _ => throw new NotSupportedException(),
        };
    }

    private string Date(DateCondition condition)
    {
        if (condition.Field == SearchField.CreatedDate && !IsSeries)
        {
            return Created(condition);
        }
        if (condition.Field != SearchField.ReleaseDate)
        {
            throw Unsupported(condition.Field);
        }
        var column = IsSeries ? "sm.books_release_date" : "bm.release_date";
        string DateParam(DateTime utc) => p.Add(Sql.Db.Date(DateOnly.FromDateTime(utc)));
        return condition.Operator switch
        {
            SearchOperator.Before => $"{column} < {DateParam(condition.DateTime!.Value.UtcDateTime)}",
            SearchOperator.After => $"{column} > {DateParam(condition.DateTime!.Value.UtcDateTime)}",
            SearchOperator.IsInTheLast => $"{column} > {DateParam(nowUtc.Date.AddDays(-Math.Floor(condition.Duration!.Value.TotalDays)))}",
            SearchOperator.IsNotInTheLast => $"{column} < {DateParam(nowUtc.Date.AddDays(-Math.Floor(condition.Duration!.Value.TotalDays)))}",
            SearchOperator.IsNull => $"{column} IS NULL",
            SearchOperator.IsNotNull => $"{column} IS NOT NULL",
            _ => throw new NotSupportedException(),
        };
    }

    // when the book was added; stored as fixed-width UTC timestamps, so text order is time order (ix_book_created)
    private string Created(DateCondition condition)
    {
        return condition.Operator switch
        {
            SearchOperator.Before => $"b.created_date < {p.Add(Sql.Db.Ts(condition.DateTime!.Value.UtcDateTime))}",
            SearchOperator.After => $"b.created_date >= {p.Add(Sql.Db.Ts(condition.DateTime!.Value.UtcDateTime))}",
            SearchOperator.IsInTheLast => $"b.created_date >= {p.Add(Sql.Db.Ts(Ago(condition.Duration!.Value)))}",
            SearchOperator.IsNotInTheLast => $"b.created_date < {p.Add(Sql.Db.Ts(Ago(condition.Duration!.Value)))}",
            _ => throw new NotSupportedException(),
        };
    }

    // a duration that leaves the calendar ends at its edge
    private DateTime Ago(TimeSpan duration) =>
        new((long)Math.Clamp((decimal)nowUtc.Ticks - duration.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks), DateTimeKind.Utc);

    private string Author(AuthorCondition condition)
    {
        var (column, table, key) = IsSeries ? ("s.id", "series_books_author", "series_id") : ("b.id", BookCreditSql.All, "book_id");
        var where = new List<string>();
        if (condition.Name is { } name)
        {
            where.Add($"name = {p.Add(name)}");
        }
        if (condition.Role is { } role)
        {
            where.Add($"role = {p.Add(role)}");
        }
        var subquery = $"SELECT {key} FROM {table}" + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "");
        return Membership(column, condition.Operator, subquery);
    }

    private string? Poster(PosterCondition condition)
    {
        if (IsSeries)
        {
            throw Unsupported(SearchField.Poster);
        }
        if (condition.Type is null && condition.Selected is null)
        {
            return null;
        }
        var where = new List<string> { "owner_kind = 'book'" };
        if (condition.Type is { } type)
        {
            where.Add($"type = {p.Add(type)}");
        }
        if (condition.Selected is { } selected)
        {
            where.Add(selected ? "selected = 1" : "selected = 0");
        }
        return Membership("b.id", condition.Operator, "SELECT owner_id FROM thumbnail WHERE " + string.Join(" AND ", where));
    }

    private Exception Unsupported(SearchField field) =>
        new NotSupportedException($"Condition {SearchFields.JsonName(field)} is not supported for {(IsSeries ? "series" : "books")}");
}
