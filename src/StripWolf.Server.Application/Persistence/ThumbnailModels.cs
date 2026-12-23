namespace StripWolf.Server.Application.Persistence;

/// <summary>Whose thumbnail it is</summary>
public enum ThumbnailOwner
{
    Book,
    Series,
    ReadList,
    Collection,
}


/// <summary>Thumbnail types (Komga's names)</summary>
public static class ThumbnailType
{
    public const string Generated = "GENERATED";
    public const string Sidecar = "SIDECAR";
    public const string UserUploaded = "USER_UPLOADED";
}


/// <summary>
/// A stored thumbnail. <see cref="FileName"/> is relative to <c>DataPath/thumbnails/</c>; <see cref="Id"/> changes whenever the image
/// changes, so it doubles as the ETag.
/// </summary>
public sealed record ThumbnailRecord(
    string Id,
    ThumbnailOwner Owner,
    string OwnerId,
    string Type,
    bool Selected,
    string FileName,
    string MediaType,
    long FileSize,
    int Width,
    int Height,
    DateTime LastModified)
{
    public BookThumbnail ToBookDto() => new(Id, OwnerId, Type, Selected, MediaType, FileSize, Width, Height);

    public SeriesThumbnail ToSeriesDto() => new(Id, OwnerId, Type, Selected, MediaType, FileSize, Width, Height);

    public ReadListThumbnail ToReadListDto() => new(Id, OwnerId, Type, Selected, MediaType, FileSize, Width, Height);

    public CollectionThumbnail ToCollectionDto() => new(Id, OwnerId, Type, Selected, MediaType, FileSize, Width, Height);
}


/// <summary>A thumbnail to store; <paramref name="Page"/>: the page of the book (1-based) a generated cover was made from, null when it is not one</summary>
public sealed record NewThumbnail(string Type, string FileName, string MediaType, long FileSize, int Width, int Height, int? Page = null);


/// <summary>Result of adding a thumbnail: the new row and the files of rows it replaced (delete them from disk)</summary>
public sealed record ThumbnailAdded(ThumbnailRecord Thumbnail, IReadOnlyList<string> RemovedFiles);


/// <summary>The library image file a SIDECAR thumbnail was made from, with the size and time it had then</summary>
public sealed record SidecarSource(string Path, long Size, DateTime Modified);


/// <summary>A stored SIDECAR thumbnail (local artwork) of a series or book, for diffing against the files a scan found</summary>
public sealed record SidecarRow(string Id, ThumbnailOwner Owner, string OwnerId, bool Selected, string SourcePath, long SourceSize, string SourceModified)
{
    /// <summary>The file still has the size and time (to the stored millisecond, in the storage format) it had when the thumbnail was made</summary>
    public bool IsSameFile(long size, DateTime modified) => SourceSize == size
        && SourceModified == (modified.Kind == DateTimeKind.Local ? modified.ToUniversalTime() : modified)
            .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
}


/// <summary>
/// The cover choice of a book: <see cref="Chosen"/> when a person chose the part of its cover page (<see cref="Crop"/>, null: the whole
/// page), otherwise the automatic choice applies; <see cref="RightToLeft"/>: its series reads from right to left; <see cref="Fold"/>:
/// the automatic crop moved to the spine's fold found in the pixels of page <see cref="FoldPage"/> when the cover was last made
/// </summary>
public sealed record BookCoverSetting(bool Chosen, StripWolf.Formats.Images.CoverCrop? Crop, bool RightToLeft, int? FoldPage = null,
    StripWolf.Formats.Images.CoverCrop? Fold = null);
