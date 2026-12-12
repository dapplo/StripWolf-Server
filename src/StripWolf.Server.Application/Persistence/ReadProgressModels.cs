using StripWolf.Server.Domain;


namespace StripWolf.Server.Application.Persistence;

/// <summary>Outcome of a progress update</summary>
public enum ReadProgressOutcome
{
    /// <summary>Stored</summary>
    Applied,
    /// <summary>The stored progress is newer than the update's timestamp (last writer wins); nothing changed</summary>
    Stale,
    /// <summary>No such book for the caller</summary>
    NotFound,
    /// <summary>Page outside 1..pageCount, or neither page nor completed=true</summary>
    Invalid,
}


/// <summary>Result of a progress update: the outcome and the progress after it (null when unread)</summary>
public sealed record ReadProgressResult(ReadProgressOutcome Outcome, ReadProgress? Progress);


/// <summary>A progress update (Komga's <c>ReadProgressRequest</c> plus device and an optional client timestamp)</summary>
/// <param name="Page">1-based page in 1..pageCount; completed becomes page == pageCount (as Komga)</param>
/// <param name="Completed">true marks the book read (page = pageCount, <see cref="Page"/> ignored)</param>
/// <param name="DeviceId">Device id ("" for Komga clients)</param>
/// <param name="DeviceName">Device name</param>
/// <param name="Timestamp">When the change was made: becomes readDate/lastModified; when set, an older update than the stored one is rejected as <see cref="ReadProgressOutcome.Stale"/></param>
public sealed record ReadProgressUpdate(int? Page, bool? Completed, string DeviceId = "", string DeviceName = "", DateTime? Timestamp = null);
