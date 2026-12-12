

namespace StripWolf.Server.Application.Persistence;

/// <summary>A background task kept over a restart: its kind and arguments (the server maps it to and from its task types)</summary>
public sealed record PendingTask(string Kind, string LibraryId, string? SeriesId = null, string? BookId = null, bool Deep = false);
