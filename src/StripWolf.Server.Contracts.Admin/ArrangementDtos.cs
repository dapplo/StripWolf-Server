namespace StripWolf.Server.Contracts.Admin;

/// <summary><c>GET admin/libraries/{id}/arrangement</c> (docs/folder-structure.md, "Arranging the files")</summary>
/// <param name="Target">Where new series get their folder: <c>NONE</c> (as before: at the top), <c>SERIES</c> or <c>AUTHOR_SERIES</c></param>
/// <param name="Writable">The server may move files in the library's folder</param>
/// <param name="AuthorsPossible">False while the top folders are described as one series each: then <c>AUTHOR_SERIES</c> is refused</param>
/// <param name="Running">Files are being moved, or that waits</param>
/// <param name="Runs">Newest first</param>
public sealed record ArrangementDto(string Target, bool Writable, bool AuthorsPossible, bool Running, IReadOnlyList<ArrangementRunDto> Runs);

/// <summary>A run an admin approved</summary>
/// <param name="Series">How many series it was about</param>
/// <param name="Waiting">The series not moved yet; when nothing is running the run was stopped, and they stay</param>
/// <param name="Moved">The series that lie in their new folder now</param>
/// <param name="Undone">The series that were moved back</param>
/// <param name="CanUndo">Only the newest run that moved something can be undone</param>
/// <param name="Problems">The series that stayed, or did not move completely</param>
public sealed record ArrangementRunDto(long Id, string Target, DateTime CreatedDate, int Series, int Waiting, int Moved, int Undone, bool CanUndo,
    IReadOnlyList<ArrangementProblemDto> Problems);

/// <param name="Problem">A code, see docs/stripwolf-api.md</param>
/// <param name="Detail">More about it, in English</param>
public sealed record ArrangementProblemDto(string Title, string From, string To, string Problem, string? Detail);

/// <summary><c>GET admin/libraries/{id}/arrangement/plan?target=</c>: what would move</summary>
/// <param name="Token">Stands for exactly these moves; given back to start them</param>
/// <param name="SeriesCount">All series of the library; those not listed lie where the structure wants them</param>
/// <param name="Moves">What moves when the admin approves it</param>
/// <param name="Problems">The series the structure wants elsewhere, but that stay</param>
public sealed record ArrangementPlanDto(string Target, string Token, int SeriesCount, IReadOnlyList<ArrangementMoveDto> Moves, IReadOnlyList<ArrangementProblemDto> Problems);

/// <summary>A series folder that moves; folders are relative to the library folder, '/' separated</summary>
/// <param name="From">The same as <paramref name="To"/> when only loose files come into its folder</param>
/// <param name="Books">The files that move</param>
/// <param name="LooseFiles">Those of them that lie outside the folder of the series</param>
/// <param name="Joins">The title of the series that lies there already and takes the books in</param>
public sealed record ArrangementMoveDto(string SeriesId, string Title, string From, string To, int Books, IReadOnlyList<string> LooseFiles, string? Joins);

/// <summary><c>PUT admin/libraries/{id}/arrangement</c></summary>
public sealed record ArrangementTargetDto(string? Target);

/// <summary><c>POST admin/libraries/{id}/arrangement</c>: approves a plan</summary>
/// <param name="LeaveOut">The ids of the series that stay where they are</param>
public sealed record ArrangementStartDto(string? Target, string? Token, IReadOnlyList<string>? LeaveOut);
