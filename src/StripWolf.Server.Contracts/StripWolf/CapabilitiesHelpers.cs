namespace StripWolf.Server.Contracts.StripWolf;

/// <summary>
/// Null-safe helpers for a client reading <see cref="CapabilitiesDto"/>: the records declare non-null lists, but an older or broken
/// server may leave them out, and JSON reading does not enforce that.
/// </summary>
public static class StripWolfCapabilities
{
    /// <summary>The value of <see cref="CapabilitiesDto.Server"/> for StripWolf Server</summary>
    public const string ServerName = "StripWolf";

    /// <summary>Items per <c>PUT read-progress</c> when the server names no limit; also the most a client should send at once</summary>
    public const int DefaultReadProgressBatchMaxItems = 1000;

    /// <summary>Covers per <c>POST thumbnails</c> when the server names no limit; also the most a client should ask for at once</summary>
    public const int DefaultThumbnailBatchMaxItems = 100;

    /// <summary>True when the answer comes from a StripWolf Server</summary>
    public static bool IsStripWolf(this CapabilitiesDto capabilities) => string.Equals(capabilities.Server, ServerName, StringComparison.Ordinal);

    /// <summary>True when the server offers the feature, one of <see cref="StripWolfFeatures"/></summary>
    public static bool HasFeature(this CapabilitiesDto capabilities, string feature) =>
        capabilities.Features?.Contains(feature, StringComparer.Ordinal) == true;

    /// <summary>Items per read progress batch: the server's limit, at most <see cref="DefaultReadProgressBatchMaxItems"/></summary>
    public static int ReadProgressBatchMaxItems(this CapabilitiesDto capabilities) =>
        capabilities.Limits?.ReadProgressBatchMaxItems is > 0 and var max ? Math.Min(max, DefaultReadProgressBatchMaxItems) : DefaultReadProgressBatchMaxItems;

    /// <summary>Covers per thumbnail batch: the server's limit, at most <see cref="DefaultThumbnailBatchMaxItems"/></summary>
    public static int ThumbnailBatchMaxItems(this CapabilitiesDto capabilities) =>
        capabilities.Limits?.ThumbnailBatchMaxItems is > 0 and var max ? Math.Min(max, DefaultThumbnailBatchMaxItems) : DefaultThumbnailBatchMaxItems;
}

/// <summary>The values of <see cref="ThumbnailBatchItemDto.Kind"/></summary>
public static class ThumbnailBatchKinds
{
    public const string Series = "series";
    public const string Book = "book";
}
