using StripWolf.Server.Domain;
using StripWolf.Server.Application.Persistence;
namespace StripWolf.Server.Persistence.Sql;

/// <summary>Komga sort property names mapped to whitelisted SQL expressions; unknown properties are ignored (as Komga)</summary>
internal static class SortSql
{
    /// <summary>Series sorts (Komga SeriesDtoDao, plus metadata.title)</summary>
    public static string? Series(string property) => property switch
    {
        "metadata.titleSort" => "sm.title_sort_key",
        "metadata.title" => "sm.title_key",
        "createdDate" or "created" => "s.created_date",
        "lastModifiedDate" or "lastModified" => "s.last_modified_date",
        "booksMetadata.releaseDate" => "sm.books_release_date",
        "readDate" => "rs.most_recent_read_date",
        "name" => "s.name COLLATE NOCASE",
        "booksCount" => "s.book_count",
        "random" => "random()",
        _ => null,
    };

    /// <summary>Book sorts (Komga BookDtoDao)</summary>
    public static string? Book(string property) => property switch
    {
        "name" => "b.name COLLATE NOCASE",
        "series" => "sm.title_sort_key",
        "created" or "createdDate" => "b.created_date",
        "lastModified" or "lastModifiedDate" => "b.last_modified_date",
        "fileSize" or "size" => "b.file_size",
        "fileHash" => "b.file_hash",
        "url" => "b.url COLLATE NOCASE",
        "media.status" => "md.status COLLATE NOCASE",
        "media.comment" => "md.comment COLLATE NOCASE",
        "media.mediaType" => "md.media_type COLLATE NOCASE",
        "media.pagesCount" => "md.page_count",
        "metadata.title" => "bm.title_key",
        "metadata.numberSort" => "bm.number_sort",
        "metadata.releaseDate" => "bm.release_date",
        "readProgress.lastModified" => "r.last_modified_date",
        "readProgress.readDate" => "r.read_date",
        _ => null,
    };
}
