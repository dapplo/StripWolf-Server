using System.Text.Json.Serialization;
using StripWolf.Server.Contracts.Json;

namespace StripWolf.Server.Contracts.Komga;

/// <summary>Library scan interval (Komga's <c>ScanIntervalDto</c>)</summary>
[JsonConverter(typeof(ScanIntervalConverter))]
public enum ScanInterval
{
    Disabled,
    Hourly,
    Every6H,
    Every12H,
    Daily,
    Weekly,
}

/// <summary>Which book's cover a series shows when it has no own cover (Komga's <c>SeriesCoverDto</c>)</summary>
[JsonConverter(typeof(SeriesCoverConverter))]
public enum SeriesCover
{
    First,
    FirstUnreadOrFirst,
    FirstUnreadOrLast,
    Last,
}

/// <summary>
/// Komga's <c>LibraryDto</c> (field order as Komga) plus <see cref="Writable"/>. The StripWolf library settings (write folder,
/// conversions, watching, naming languages, ISBN lookup, scan tuning) are server administration: they are only in the admin API's
/// <c>AdminLibraryDto</c> (<c>/api/stripwolf/v1/admin/libraries</c>), not in this package.
/// </summary>
public sealed record LibraryDto
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    /// <summary>The root folder; Komga sends "" to non-admins</summary>
    public string Root { get; init; } = "";
    public bool ImportComicInfoBook { get; init; } = true;
    public bool ImportComicInfoSeries { get; init; } = true;
    public bool ImportComicInfoCollection { get; init; } = true;
    public bool ImportComicInfoReadList { get; init; } = true;
    public bool ImportComicInfoSeriesAppendVolume { get; init; } = true;
    public bool ImportEpubBook { get; init; } = true;
    public bool ImportEpubSeries { get; init; } = true;
    public bool ImportMylarSeries { get; init; } = true;
    public bool ImportLocalArtwork { get; init; } = true;
    public bool ImportBarcodeIsbn { get; init; } = true;
    public bool ScanForceModifiedTime { get; init; }
    public ScanInterval ScanInterval { get; init; } = ScanInterval.Every6H;
    public bool ScanOnStartup { get; init; }
    public bool ScanCbx { get; init; } = true;
    public bool ScanPdf { get; init; } = true;
    public bool ScanEpub { get; init; } = true;
    public IReadOnlyList<string> ScanDirectoryExclusions { get; init; } = [];
    public bool RepairExtensions { get; init; }
    public bool ConvertToCbz { get; init; }
    public bool EmptyTrashAfterScan { get; init; }
    public SeriesCover SeriesCover { get; init; } = SeriesCover.First;
    public bool HashFiles { get; init; } = true;
    public bool HashPages { get; init; }
    public bool HashKoreader { get; init; }
    public bool AnalyzeDimensions { get; init; } = true;
    public string? OneshotsDirectory { get; init; }
    public bool Unavailable { get; init; }

    /// <summary>
    /// StripWolf addition: a "write catalogue" that stores uploaded files. False (the default) is a read-only catalogue: the server
    /// never creates, changes, moves or deletes anything under its root.
    /// </summary>
    public bool Writable { get; init; }

    /// <summary>
    /// StripWolf addition: new books can be stored in this library, so it is a choice for uploads: it is <see cref="Writable"/> or
    /// an admin gave it a write folder
    /// </summary>
    public bool AcceptsUploads { get; init; }
}
