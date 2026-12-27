namespace StripWolf.Server.StripWolfApi;

/// <summary>Maps a book's smaller copy to its admin DTO</summary>
internal static class SmallerCopyMapping
{
    public static SmallerCopyDto ToDto(this SmallerCopyStatus status) => new(status.State switch
    {
        SmallerCopyState.Available => SmallerCopyStates.Available,
        SmallerCopyState.Queued => SmallerCopyStates.Queued,
        SmallerCopyState.Running => SmallerCopyStates.Running,
        SmallerCopyState.Ready => SmallerCopyStates.Ready,
        SmallerCopyState.Failed => SmallerCopyStates.Failed,
        _ => SmallerCopyStates.None,
    }, status.OriginalBytes, status.SmallerBytes, status.PagesDone, status.PagesTotal, status.CanDeleteOriginal, status.Error);
}
