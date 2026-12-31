namespace StripWolf.Server.Contracts.StripWolf;

/// <summary><c>GET /api/stripwolf/v1/libraries/{id}/series-folders</c>: a folder of a library with series in it or below it, for browsing by folder</summary>
/// <param name="Path">Relative to the library folder, '/' separated; "" for the library folder itself</param>
/// <param name="SeriesCount">The series directly in it that the user sees (the search condition <c>folder</c> finds them)</param>
/// <param name="Author">The person the folder is named after, null when it is no author folder</param>
public sealed record SeriesFolderDto(string Path, int SeriesCount, string? Author);
