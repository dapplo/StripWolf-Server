using StripWolf.Server.Application.FileDetails;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.StripWolfApi;

/// <summary>Maps the writing of details into book files (docs/comicinfo.md, "Writing details into the files") to its admin DTO</summary>
internal static class FileDetailsMapping
{
    public static FileDetailsDto ToDto(this FileDetailsStatus status) => new(status.State switch
    {
        FileDetailsState.Writable => FileDetailsStates.Writable,
        FileDetailsState.Converted => FileDetailsStates.Converted,
        FileDetailsState.Convert => FileDetailsStates.Convert,
        FileDetailsState.Converting => FileDetailsStates.Converting,
        FileDetailsState.ReadOnly => FileDetailsStates.ReadOnly,
        FileDetailsState.Format => FileDetailsStates.Format,
        FileDetailsState.Unsupported => FileDetailsStates.Unsupported,
        _ => FileDetailsStates.Missing,
    }, status.Changes, status.WrittenDate);
}
