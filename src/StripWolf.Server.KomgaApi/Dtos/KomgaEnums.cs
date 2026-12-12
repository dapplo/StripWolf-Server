using StripWolf.Server.KomgaApi.Json;

// In the Dtos namespace so the enum names mean the Komga DTO enums, not the domain enums of the same name
namespace StripWolf.Server.KomgaApi.Dtos;

public sealed class ScanIntervalConverter() : KomgaEnumConverter<ScanInterval>(
    (ScanInterval.Disabled, "DISABLED"), (ScanInterval.Hourly, "HOURLY"), (ScanInterval.Every6H, "EVERY_6H"),
    (ScanInterval.Every12H, "EVERY_12H"), (ScanInterval.Daily, "DAILY"), (ScanInterval.Weekly, "WEEKLY"));

public sealed class SeriesCoverConverter() : KomgaEnumConverter<SeriesCover>(
    (SeriesCover.First, "FIRST"), (SeriesCover.FirstUnreadOrFirst, "FIRST_UNREAD_OR_FIRST"),
    (SeriesCover.FirstUnreadOrLast, "FIRST_UNREAD_OR_LAST"), (SeriesCover.Last, "LAST"));

public sealed class SeriesStatusConverter() : KomgaEnumConverter<SeriesStatus>(
    (SeriesStatus.Ended, "ENDED"), (SeriesStatus.Ongoing, "ONGOING"), (SeriesStatus.Abandoned, "ABANDONED"), (SeriesStatus.Hiatus, "HIATUS"));

public sealed class ReadingDirectionConverter() : KomgaEnumConverter<ReadingDirection>(
    (ReadingDirection.LeftToRight, "LEFT_TO_RIGHT"), (ReadingDirection.RightToLeft, "RIGHT_TO_LEFT"),
    (ReadingDirection.Vertical, "VERTICAL"), (ReadingDirection.Webtoon, "WEBTOON"));
