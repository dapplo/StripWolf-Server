namespace StripWolf.Server.StripWolfApi;

/// <summary>Maps a book's smaller copy to its admin DTO</summary>
internal static class SmallerCopyMapping
{
    public static SmallerCopyDto ToDto(this SmallerCopyStatus status) => new(status.State switch
    {
        SmallerCopyState.Available => SmallerCopyStates.Available,
        SmallerCopyState.Trying => SmallerCopyStates.Trying,
        SmallerCopyState.Queued => SmallerCopyStates.Queued,
        SmallerCopyState.Running => SmallerCopyStates.Running,
        SmallerCopyState.Ready => SmallerCopyStates.Ready,
        SmallerCopyState.Failed => SmallerCopyStates.Failed,
        _ => SmallerCopyStates.None,
    }, status.OriginalBytes, status.SmallerBytes, status.PagesDone, status.PagesTotal, status.CanDeleteOriginal, status.Error,
        status.Choices?.Select((choice, index) => new SmallerCopyChoiceDto(choice.Reduce ? SmallerCopyResolutions.Reduced : SmallerCopyResolutions.Same, choice.Bytes, index == 0, choice.FromInks)).ToList(),
        status.SamplePage);

    /// <summary>True for less resolution, false for the same (also when it is not named)</summary>
    /// <exception cref="ServiceException">400 for any other value.</exception>
    public static bool Reduces(string? resolution) => resolution switch
    {
        SmallerCopyResolutions.Reduced => true,
        SmallerCopyResolutions.Same or null or "" => false,
        _ => throw ServiceException.BadRequest("Unknown resolution: " + resolution),
    };
}
