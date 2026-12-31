namespace StripWolf.Server.Contracts.Admin;

/// <summary>What the folders of a library stand for (docs/folder-structure.md)</summary>
/// <param name="Levels">For the folders with books that lie 2, 3, ... levels deep: what each level stands for from the top (<c>GROUP</c> or <c>AUTHOR</c>), up to
/// the one that is the <c>SERIES</c>; levels below that are parts of it. A depth that is left out has groups around its series</param>
/// <param name="Marks">The folders marked otherwise: path relative to the library folder ('/' separated) to <c>GROUP</c>, <c>AUTHOR</c> or <c>SERIES</c></param>
public sealed record FolderRulesDto(IReadOnlyDictionary<int, IReadOnlyList<string>> Levels, IReadOnlyDictionary<string, string> Marks);

/// <summary>A folder that holds other folders with books</summary>
/// <param name="Path">Relative to the library folder, '/' separated</param>
/// <param name="Folders">How many folders with books are below it</param>
/// <param name="Books">The books in it and below it</param>
/// <param name="Depths">How many levels deep the folders with books below it lie, counted from the library folder</param>
public sealed record OuterFolderDto(string Path, int Folders, int Books, IReadOnlyList<int> Depths);

/// <summary>The folders with books that lie the same number of levels deep</summary>
/// <param name="Example">The one with the most books</param>
public sealed record FolderDepthDto(int Depth, int Folders, int Books, string Example);

/// <summary><c>GET admin/libraries/{id}/folder-rules</c></summary>
public sealed record FolderOverviewDto(FolderRulesDto Rules, IReadOnlyList<OuterFolderDto> Folders, IReadOnlyList<FolderDepthDto> Depths);

/// <summary>A series that takes in the books of other folders</summary>
public sealed record MergedSeriesDto(string Path, string Title, int Folders, int Books);

/// <summary>A series whose folder gives another title than before</summary>
public sealed record RetitledSeriesDto(string Path, string Before, string After);

/// <summary>An author folder with series below it</summary>
public sealed record AuthorFolderDto(string Path, string Name, int Series);

/// <summary><c>POST admin/libraries/{id}/folder-rules/preview</c>: what would change; the lists are cut, the counts are not</summary>
public sealed record FolderPreviewDto(int SeriesBefore, int SeriesAfter, int MergedCount, IReadOnlyList<MergedSeriesDto> Merged,
    int RetitledCount, IReadOnlyList<RetitledSeriesDto> Retitled, int AuthorCount, IReadOnlyList<AuthorFolderDto> Authors);
