using StripWolf.Server.Domain;

namespace StripWolf.Server.Persistence.Sql;

/// <summary>The publisher that applies to a book, the rule of <see cref="BookPublisher"/> (aliases bm: book_metadata, sm: series_metadata)</summary>
internal static class BookPublisherSql
{
    public const string Effective =
        "CASE WHEN bm.publisher <> '' AND (bm.publisher_lock = 1 OR sm.publisher_lock = 0 OR sm.publisher = '') THEN bm.publisher ELSE sm.publisher END";
}
