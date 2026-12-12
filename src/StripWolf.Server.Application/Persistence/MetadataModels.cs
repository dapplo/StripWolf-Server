using StripWolf.Server.Domain;


namespace StripWolf.Server.Application.Persistence;

/// <summary>Optional scope of referential lists (Komga's <c>library_id</c>, <c>collection_id</c>, <c>series_id</c>, <c>readlist_id</c> parameters)</summary>
public sealed record ReferentialScope(string? LibraryId = null, string? CollectionId = null, string? SeriesId = null, string? ReadListId = null)
{
    public static ReferentialScope None { get; } = new();
}
