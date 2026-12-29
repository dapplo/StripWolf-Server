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
        status.Choices?.Select((choice, index) => new SmallerCopyChoiceDto(choice.Pages switch
        {
            SmallerPages.Reduced => SmallerCopyResolutions.Reduced,
            SmallerPages.Smallest => SmallerCopyResolutions.Smallest,
            _ => SmallerCopyResolutions.Same,
        }, choice.Bytes, index == 0, choice.FromInks,
            [.. choice.Samples.Select(page => new SmallerSamplePageDto(page.Number, page.Width, page.Height, page.Bytes))])).ToList(),
        status.SamplePage);

    /// <summary>How large the pages of the named copy are; the same as now when none is named</summary>
    /// <exception cref="ServiceException">400 for any other value.</exception>
    public static SmallerPages PagesOf(string? resolution) => resolution switch
    {
        SmallerCopyResolutions.Reduced => SmallerPages.Reduced,
        SmallerCopyResolutions.Smallest => SmallerPages.Smallest,
        SmallerCopyResolutions.Same or null or "" => SmallerPages.Same,
        _ => throw ServiceException.BadRequest("Unknown resolution: " + resolution),
    };
}
