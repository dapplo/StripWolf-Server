using System.Globalization;
using System.Text;

namespace StripWolf.Server.Application.Configuration;

/// <summary>How the value of a server setting is written and edited</summary>
public enum ServerSettingKind
{
    /// <summary>A whole number between the definition's minimum and maximum</summary>
    Integer,

    /// <summary>A size in bytes (a whole number; the browser edits it in MiB)</summary>
    Bytes,

    /// <summary><c>true</c> or <c>false</c></summary>
    Boolean,

    /// <summary>Free text (empty: none)</summary>
    Text,

    /// <summary>An absolute http(s) address (empty: none)</summary>
    Url,

    /// <summary>Text that is never shown again once saved, like an API key (empty: none)</summary>
    Secret,

    /// <summary>A comma separated list of catalogue names</summary>
    SourceList,

    /// <summary>Lines <c>prefix: NAME, NAME</c>: catalogue lists per ISBN registration group</summary>
    SourceMap,

    /// <summary>One of the definition's <see cref="ServerSettingDefinition.Choices"/> (upper case)</summary>
    Choice,

    /// <summary>A stretch of every day, <c>HH:mm-HH:mm</c> in the server's time zone (<see cref="DailyTimeRange"/>; empty: none)</summary>
    TimeRange,
}

/// <summary>When a changed server setting takes effect</summary>
public enum ServerSettingApply
{
    /// <summary>At once: the server reads the value every time it needs it</summary>
    Live,

    /// <summary>At the next start of the server (the value sizes something that is made once, like a pool of workers)</summary>
    Restart,
}

/// <summary>
/// One server-wide setting (<see cref="StripWolfOptions"/>) that admins may change in the browser. Values travel and are stored as
/// invariant text (<see cref="Normalize"/> gives the one form of a value); <see cref="Read"/> and <see cref="Write"/> copy it from and
/// to the options without reflection (Native AOT).
/// </summary>
/// <param name="Key">The configuration key below <c>StripWolf:</c> (e.g. <c>ScanWorkers</c>, <c>IsbnLookup:GoogleBooksApiKey</c>); also the name of the stored override</param>
/// <param name="Group">The section the browser shows it in</param>
/// <param name="Kind">How the value is written</param>
/// <param name="Apply">When a change takes effect</param>
/// <param name="Min">The smallest allowed number (numbers only)</param>
/// <param name="Max">The largest allowed number (numbers only); also the longest text</param>
/// <param name="Read">The value in the options, in its normal form</param>
/// <param name="Write">Puts a normalized value into the options</param>
public sealed record ServerSettingDefinition(
    string Key,
    string Group,
    ServerSettingKind Kind,
    ServerSettingApply Apply,
    long Min,
    long Max,
    Func<StripWolfOptions, string> Read,
    Action<StripWolfOptions, string> Write)
{
    /// <summary>The allowed values of a <see cref="ServerSettingKind.Choice"/>, in the order the browser offers them; empty for every other kind</summary>
    public IReadOnlyList<string> Choices { get; init; } = [];

    /// <summary>
    /// The normal form of <paramref name="value"/>, or null with <paramref name="error"/> when it is not a valid value of this
    /// setting. Numbers and booleans are trimmed and written invariantly, lists upper-cased and de-duplicated.
    /// </summary>
    public string? Normalize(string? value, out string? error)
    {
        error = null;
        var text = (value ?? "").Trim();
        switch (Kind)
        {
            case ServerSettingKind.Integer:
            case ServerSettingKind.Bytes:
                if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    error = $"{Key} must be a whole number";
                    return null;
                }
                if (number < Min || number > Max)
                {
                    error = $"{Key} must be between {Min.ToString(CultureInfo.InvariantCulture)} and {Max.ToString(CultureInfo.InvariantCulture)}";
                    return null;
                }
                return number.ToString(CultureInfo.InvariantCulture);
            case ServerSettingKind.Boolean:
                if (!bool.TryParse(text, out var flag))
                {
                    error = $"{Key} must be true or false";
                    return null;
                }
                return flag ? "true" : "false";
            case ServerSettingKind.Url:
                if (text.Length == 0)
                {
                    return "";
                }
                if (!PairingAddress.TryNormalize(text, out var address, out var problem))
                {
                    error = $"{Key}: {problem}";
                    return null;
                }
                return address;
            case ServerSettingKind.Text:
            case ServerSettingKind.Secret:
                if (text.Length > Max || text.Any(char.IsControl))
                {
                    error = $"{Key} must be at most {Max.ToString(CultureInfo.InvariantCulture)} characters on one line";
                    return null;
                }
                return text;
            case ServerSettingKind.SourceList:
                return NormalizeSources(text, out error) is { } sources ? string.Join(", ", sources) : null;
            case ServerSettingKind.SourceMap:
                return NormalizeMap(text, out error);
            case ServerSettingKind.Choice:
                if (Choices.FirstOrDefault(choice => string.Equals(choice, text, StringComparison.OrdinalIgnoreCase)) is not { } chosen)
                {
                    error = $"{Key} must be one of {string.Join(", ", Choices)}";
                    return null;
                }
                return chosen;
            case ServerSettingKind.TimeRange:
                if (text.Length == 0)
                {
                    return "";
                }
                if (!DailyTimeRange.TryParse(text, out var range))
                {
                    error = $"{Key} must be two different times of the day written HH:mm-HH:mm";
                    return null;
                }
                return range.ToString();
            default:
                error = $"{Key} cannot be changed";
                return null;
        }
    }

    private List<string>? NormalizeSources(string text, out string? error)
    {
        error = null;
        var list = new List<string>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var name = part.ToUpperInvariant();
            if (name == "NONE")
            {
                continue;
            }
            if (!LookupSources.All.Contains(name))
            {
                error = $"{Key}: unknown catalogue {part} (known: {string.Join(", ", LookupSources.All)})";
                return null;
            }
            if (!list.Contains(name))
            {
                list.Add(name);
            }
        }
        return list;
    }

    private string? NormalizeMap(string text, out string? error)
    {
        error = null;
        var lines = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in text.Split(['\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var colon = line.IndexOfAny([':', '=']);
            var prefix = colon < 0 ? "" : IsbnSourceGroups.NormalizePrefix(line[..colon].Trim());
            if (prefix is null or "")
            {
                error = $"{Key}: \"{line}\" is not \"ISBN prefix: catalogues\" (e.g. 978-90: KB, OPENLIBRARY)";
                return null;
            }
            if (NormalizeSources(line[(colon + 1)..], out error) is not { } sources)
            {
                return null;
            }
            lines[prefix] = sources.Count == 0 ? "NONE" : string.Join(", ", sources);
        }
        var result = new StringBuilder();
        foreach (var (prefix, sources) in lines)
        {
            result.Append(result.Length == 0 ? "" : "\n").Append(prefix).Append(": ").Append(sources);
        }
        if (result.Length > Max)
        {
            error = $"{Key} is too long";
            return null;
        }
        return result.ToString();
    }
}

/// <summary>
/// The server settings admins may change in the browser (<see cref="ServerSettings"/>). Left out on purpose, so they stay
/// container-only: where the data lives, the first admin, the allowed library roots, request size limits, password hashing,
/// reverse-proxy trust, event stream limits, image size guards and file paths (security or start-up only; docs/install.md).
/// </summary>
public static class ServerSettingDefinitions
{
    public const string Scanning = "scanning";
    public const string Temperature = "temperature";
    public const string Conversions = "conversions";
    public const string Reading = "reading";
    public const string Uploads = "uploads";
    public const string Accounts = "accounts";
    public const string Apps = "apps";
    public const string Memory = "memory";
    public const string IsbnLookup = "isbnLookup";
    public const string Ocr = "ocr";
    public const string Backups = "backups";
    public const string Updates = "updates";

    private const long GiB = 1024L * 1024 * 1024;
    private const long MiB = 1024L * 1024;

    private static string I(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static int Int(string value) => (int)long.Parse(value, CultureInfo.InvariantCulture);

    private static long Long(string value) => long.Parse(value, CultureInfo.InvariantCulture);

    private static string B(bool value) => value ? "true" : "false";

    private static ServerSettingDefinition Integer(string key, string group, ServerSettingApply apply, long min, long max,
        Func<StripWolfOptions, int> read, Action<StripWolfOptions, int> write) =>
        new(key, group, ServerSettingKind.Integer, apply, min, max, options => I(read(options)), (options, value) => write(options, Int(value)));

    private static ServerSettingDefinition Bytes(string key, string group, ServerSettingApply apply, long min, long max,
        Func<StripWolfOptions, long> read, Action<StripWolfOptions, long> write) =>
        new(key, group, ServerSettingKind.Bytes, apply, min, max, options => I(read(options)), (options, value) => write(options, Long(value)));

    private static ServerSettingDefinition Flag(string key, string group, Func<StripWolfOptions, bool> read, Action<StripWolfOptions, bool> write) =>
        new(key, group, ServerSettingKind.Boolean, ServerSettingApply.Live, 0, 1, options => B(read(options)), (options, value) => write(options, value == "true"));

    private static ServerSettingDefinition Text(string key, string group, ServerSettingKind kind, int maxLength,
        Func<StripWolfOptions, string?> read, Action<StripWolfOptions, string?> write) =>
        new(key, group, kind, ServerSettingApply.Live, 0, maxLength, options => read(options)?.Trim() ?? "",
            (options, value) => write(options, value.Length == 0 ? null : value));

    /// <summary>Every setting, in the order the browser shows them</summary>
    public static IReadOnlyList<ServerSettingDefinition> All { get; } =
    [
        // scanning
        Flag("ScanOnStartup", Scanning, o => o.ScanOnStartup, (o, v) => o.ScanOnStartup = v),
        Integer("ScanWorkers", Scanning, ServerSettingApply.Restart, 0, 16, o => o.ScanWorkers, (o, v) => o.ScanWorkers = v),
        Integer("ScanDiskReads", Scanning, ServerSettingApply.Restart, 0, 16, o => o.ScanDiskReads, (o, v) => o.ScanDiskReads = v),
        Integer("ScanReadKilobytes", Scanning, ServerSettingApply.Live, 64, 16 * 1024, o => o.ScanReadKilobytes, (o, v) => o.ScanReadKilobytes = v),
        new("IdentificationSpeed", Scanning, ServerSettingKind.Choice, ServerSettingApply.Live, 0, 0,
            // what the server uses: a value of the container that is none of the choices counts as balanced
            o => SearchSpeeds.Known(o.IdentificationSpeed),
            (o, v) => o.IdentificationSpeed = v)
        {
            Choices = SearchSpeeds.All,
        },
        new("IdentificationSlot", Scanning, ServerSettingKind.TimeRange, ServerSettingApply.Live, 0, 0,
            // a slot of the container that cannot be read is no slot
            o => DailyTimeRange.TryParse(o.IdentificationSlot, out var slot) ? slot.ToString() : "",
            (o, v) => o.IdentificationSlot = v.Length == 0 ? null : v),
        new("IdentificationSlotSpeed", Scanning, ServerSettingKind.Choice, ServerSettingApply.Live, 0, 0,
            o => SearchSpeeds.Known(o.IdentificationSlotSpeed),
            (o, v) => o.IdentificationSlotSpeed = v)
        {
            Choices = SearchSpeeds.All,
        },
        Flag("IdentificationReadAhead", Scanning, o => o.IdentificationReadAhead, (o, v) => o.IdentificationReadAhead = v),
        Flag("HelpersReplaceServer", Scanning, o => o.HelpersReplaceServer, (o, v) => o.HelpersReplaceServer = v),
        Integer("ImageWorkers", Scanning, ServerSettingApply.Restart, 1, 16, o => o.ImageWorkers, (o, v) => o.ImageWorkers = v),
        Integer("AnalysisTimeoutMinutes", Scanning, ServerSettingApply.Live, 0, 24 * 60, o => o.AnalysisTimeoutMinutes, (o, v) => o.AnalysisTimeoutMinutes = v),
        Integer("InteractiveQuietMilliseconds", Scanning, ServerSettingApply.Live, 0, 60_000, o => o.InteractiveQuietMilliseconds, (o, v) => o.InteractiveQuietMilliseconds = v),

        // read before each piece of background work (CpuLimiter)
        Integer("CpuLimitPercent", Temperature, ServerSettingApply.Live, CpuLimiter.MinPercent, 100, o => o.CpuLimitPercent, (o, v) => o.CpuLimitPercent = v),

        // the temperature guard (TemperatureGuard reads them at every reading; HeatLimitsFile is a mount, container-only)
        Flag("HeatGuard", Temperature, o => o.HeatGuard, (o, v) => o.HeatGuard = v),
        Integer("HeatSlowCelsius", Temperature, ServerSettingApply.Live, 0, 120, o => o.HeatSlowCelsius, (o, v) => o.HeatSlowCelsius = v),
        Integer("HeatPauseCelsius", Temperature, ServerSettingApply.Live, 0, 120, o => o.HeatPauseCelsius, (o, v) => o.HeatPauseCelsius = v),
        Integer("HeatCoolDownCelsius", Temperature, ServerSettingApply.Live, 1, 30, o => o.HeatCoolDownCelsius, (o, v) => o.HeatCoolDownCelsius = v),
        Text("HeatSensor", Temperature, ServerSettingKind.Text, 200, o => o.HeatSensor, (o, v) => o.HeatSensor = v),

        // conversions
        Flag("ConvertOnScan", Conversions, o => o.ConvertOnScan, (o, v) => o.ConvertOnScan = v),
        Bytes("ConversionReserveBytes", Conversions, ServerSettingApply.Live, 0, 1024 * GiB, o => o.ConversionReserveBytes, (o, v) => o.ConversionReserveBytes = v),
        Integer("ConversionQueueMax", Conversions, ServerSettingApply.Live, 1, 10_000, o => o.ConversionQueueMax, (o, v) => o.ConversionQueueMax = v),
        Bytes("ConvertedCacheMaxBytes", Conversions, ServerSettingApply.Restart, 0, 16 * 1024 * GiB, o => o.ConvertedCacheMaxBytes, (o, v) => o.ConvertedCacheMaxBytes = v),

        // reading
        Integer("OpenArchives", Reading, ServerSettingApply.Restart, 1, 64, o => o.OpenArchives, (o, v) => o.OpenArchives = v),
        Integer("ArchiveIdleSeconds", Reading, ServerSettingApply.Restart, 5, 24 * 3600, o => o.ArchiveIdleSeconds, (o, v) => o.ArchiveIdleSeconds = v),
        Integer("PdfRenderLongEdge", Reading, ServerSettingApply.Restart, 200, 8000, o => o.PdfRenderLongEdge, (o, v) => o.PdfRenderLongEdge = v),
        Integer("PdfJpegQuality", Reading, ServerSettingApply.Restart, 1, 100, o => o.PdfJpegQuality, (o, v) => o.PdfJpegQuality = v),
        Integer("PdfMaxPages", Reading, ServerSettingApply.Restart, 1, 100_000, o => o.PdfMaxPages, (o, v) => o.PdfMaxPages = v),
        Integer("PdfRenderTimeoutSeconds", Reading, ServerSettingApply.Restart, 1, 600, o => o.PdfRenderTimeoutSeconds, (o, v) => o.PdfRenderTimeoutSeconds = v),
        Integer("PdfConversionRenderTimeoutSeconds", Reading, ServerSettingApply.Restart, 1, 3600, o => o.PdfConversionRenderTimeoutSeconds,
            (o, v) => o.PdfConversionRenderTimeoutSeconds = v),
        Bytes("PageCacheMaxBytes", Reading, ServerSettingApply.Restart, 0, 1024 * GiB, o => o.PageCacheMaxBytes, (o, v) => o.PageCacheMaxBytes = v),

        // uploads
        Bytes("UploadMaxBytes", Uploads, ServerSettingApply.Live, MiB, 1024 * GiB, o => o.UploadMaxBytes, (o, v) => o.UploadMaxBytes = v),
        Bytes("UploadReserveBytes", Uploads, ServerSettingApply.Live, 0, 1024 * GiB, o => o.UploadReserveBytes, (o, v) => o.UploadReserveBytes = v),
        Integer("UploadSessionsPerUser", Uploads, ServerSettingApply.Live, 1, 100, o => o.UploadSessionsPerUser, (o, v) => o.UploadSessionsPerUser = v),
        Integer("UploadSessionsTotal", Uploads, ServerSettingApply.Live, 1, 1000, o => o.UploadSessionsTotal, (o, v) => o.UploadSessionsTotal = v),
        Integer("UploadWorkers", Uploads, ServerSettingApply.Restart, 1, 8, o => o.UploadWorkers, (o, v) => o.UploadWorkers = v),

        // accounts
        Integer("SessionHours", Accounts, ServerSettingApply.Live, 1, 24 * 30, o => o.SessionHours, (o, v) => o.SessionHours = v),
        Integer("RememberMeDays", Accounts, ServerSettingApply.Live, 1, 365, o => o.RememberMeDays, (o, v) => o.RememberMeDays = v),
        Integer("MinPasswordLength", Accounts, ServerSettingApply.Live, 8, 128, o => o.MinPasswordLength, (o, v) => o.MinPasswordLength = v),
        Integer("SetupLinkDays", Accounts, ServerSettingApply.Live, 1, 30, o => o.SetupLinkDays, (o, v) => o.SetupLinkDays = v),
        Flag("AccessLog:Enabled", Accounts, o => o.AccessLog.Enabled, (o, v) => o.AccessLog.Enabled = v),
        Integer("AccessLog:RetentionDays", Accounts, ServerSettingApply.Live, 1, 365, o => o.AccessLog.RetentionDays, (o, v) => o.AccessLog.RetentionDays = v),

        // apps
        Text("PublicUrl", Apps, ServerSettingKind.Url, PairingAddress.MaxLength, o => o.PublicUrl, (o, v) => o.PublicUrl = v),
        Text("ServerName", Apps, ServerSettingKind.Text, 100, o => o.ServerName, (o, v) => o.ServerName = v ?? new StripWolfOptions().ServerName),
        Integer("PairingMinutes", Apps, ServerSettingApply.Live, 1, 60, o => o.PairingMinutes, (o, v) => o.PairingMinutes = v),

        // memory
        Integer("IdleTrimSeconds", Memory, ServerSettingApply.Restart, 0, 24 * 3600, o => o.IdleTrimSeconds, (o, v) => o.IdleTrimSeconds = v),
        Flag("KeepDatabaseCached", Memory, o => o.KeepDatabaseCached, (o, v) => o.KeepDatabaseCached = v),

        // ISBN lookup (lists are replaced, never changed in place: the catalogue client notices a new list by its reference)
        new("IsbnLookup:Sources", IsbnLookup, ServerSettingKind.SourceList, ServerSettingApply.Live, 0, 200,
            o => string.Join(", ", o.IsbnLookup.Sources.Select(source => source.Trim().ToUpperInvariant())),
            (o, v) => o.IsbnLookup.Sources = [.. v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]),
        new("IsbnLookup:SourcesByGroup", IsbnLookup, ServerSettingKind.SourceMap, ServerSettingApply.Live, 0, 4000,
            o => string.Join("\n", o.IsbnLookup.SourcesByGroup.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key + ": " + (pair.Value.Count == 0 ? "NONE" : string.Join(", ", pair.Value)))),
            (o, v) => o.IsbnLookup.SourcesByGroup = v.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(':', 2))
                .ToDictionary(parts => parts[0].Trim(), parts => parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList())),
        Text("IsbnLookup:GoogleBooksApiKey", IsbnLookup, ServerSettingKind.Secret, 200, o => o.IsbnLookup.GoogleBooksApiKey, (o, v) => o.IsbnLookup.GoogleBooksApiKey = v),
        Text("IsbnLookup:ContactEmail", IsbnLookup, ServerSettingKind.Text, 200, o => o.IsbnLookup.ContactEmail, (o, v) => o.IsbnLookup.ContactEmail = v),
        Text("IsbnLookup:MetronApiToken", IsbnLookup, ServerSettingKind.Secret, 200, o => o.IsbnLookup.MetronApiToken, (o, v) => o.IsbnLookup.MetronApiToken = v),
        Text("IsbnLookup:MetronUsername", IsbnLookup, ServerSettingKind.Text, 200, o => o.IsbnLookup.MetronUsername, (o, v) => o.IsbnLookup.MetronUsername = v),
        Text("IsbnLookup:MetronPassword", IsbnLookup, ServerSettingKind.Secret, 200, o => o.IsbnLookup.MetronPassword, (o, v) => o.IsbnLookup.MetronPassword = v),
        Text("IsbnLookup:GcdUsername", IsbnLookup, ServerSettingKind.Text, 200, o => o.IsbnLookup.GcdUsername, (o, v) => o.IsbnLookup.GcdUsername = v),
        Text("IsbnLookup:GcdPassword", IsbnLookup, ServerSettingKind.Secret, 200, o => o.IsbnLookup.GcdPassword, (o, v) => o.IsbnLookup.GcdPassword = v),
        Flag("IsbnLookup:FindIssueLists", IsbnLookup, o => o.IsbnLookup.FindIssueLists, (o, v) => o.IsbnLookup.FindIssueLists = v),
        Integer("IsbnLookup:RequestIntervalMilliseconds", IsbnLookup, ServerSettingApply.Live, 0, 60_000, o => o.IsbnLookup.RequestIntervalMilliseconds, (o, v) => o.IsbnLookup.RequestIntervalMilliseconds = v),
        Integer("IsbnLookup:TimeoutSeconds", IsbnLookup, ServerSettingApply.Live, 1, 300, o => o.IsbnLookup.TimeoutSeconds, (o, v) => o.IsbnLookup.TimeoutSeconds = v),
        Integer("IsbnLookup:NotFoundRetryDays", IsbnLookup, ServerSettingApply.Live, 0, 3650, o => o.IsbnLookup.NotFoundRetryDays, (o, v) => o.IsbnLookup.NotFoundRetryDays = v),
        Integer("IsbnLookup:FailedRetryHours", IsbnLookup, ServerSettingApply.Live, 0, 24 * 365, o => o.IsbnLookup.FailedRetryHours, (o, v) => o.IsbnLookup.FailedRetryHours = v),
        Integer("IsbnLookup:TitleMatchIntervalSeconds", IsbnLookup, ServerSettingApply.Live, 10, 24 * 3600, o => o.IsbnLookup.TitleMatchIntervalSeconds, (o, v) => o.IsbnLookup.TitleMatchIntervalSeconds = v),
        Integer("IsbnLookup:TitleMatchRetryDays", IsbnLookup, ServerSettingApply.Live, 1, 3650, o => o.IsbnLookup.TitleMatchRetryDays, (o, v) => o.IsbnLookup.TitleMatchRetryDays = v),

        // OCR
        Integer("Ocr:MaxTextPages", Ocr, ServerSettingApply.Live, 1, 20, o => o.Ocr.MaxTextPages, (o, v) => o.Ocr.MaxTextPages = v),
        Integer("Ocr:Threads", Ocr, ServerSettingApply.Restart, 1, 16, o => o.Ocr.Threads, (o, v) => o.Ocr.Threads = v),
        Integer("Ocr:DetectionSide", Ocr, ServerSettingApply.Restart, 320, ITextReader.MaxDetectionSide * 2, o => o.Ocr.DetectionSide, (o, v) => o.Ocr.DetectionSide = v),

        // backups (docs/backup.md; the folder, the check at start and the restore without asking are container-only: they act before
        // the database, and with it these settings, is opened)
        Flag("Backup:Enabled", Backups, o => o.Backup.Enabled, (o, v) => o.Backup.Enabled = v),
        Integer("Backup:IntervalHours", Backups, ServerSettingApply.Live, 1, 24, o => o.Backup.IntervalHours, (o, v) => o.Backup.IntervalHours = v),
        Integer("Backup:KeepHours", Backups, ServerSettingApply.Live, 0, 24 * 30, o => o.Backup.KeepHours, (o, v) => o.Backup.KeepHours = v),
        Integer("Backup:KeepDays", Backups, ServerSettingApply.Live, 0, 365, o => o.Backup.KeepDays, (o, v) => o.Backup.KeepDays = v),
        Integer("Backup:KeepWeeks", Backups, ServerSettingApply.Live, 0, 520, o => o.Backup.KeepWeeks, (o, v) => o.Backup.KeepWeeks = v),
        Integer("Backup:KeepMonths", Backups, ServerSettingApply.Live, 0, 240, o => o.Backup.KeepMonths, (o, v) => o.Backup.KeepMonths = v),
        Integer("Backup:KeepUpgrades", Backups, ServerSettingApply.Live, 0, 100, o => o.Backup.KeepUpgrades, (o, v) => o.Backup.KeepUpgrades = v),

        // updates (docs/install.md, "Updating"; the repository, the API address and the restart after an install are container-only)
        Flag("Update:Check", Updates, o => o.Update.Check, (o, v) => o.Update.Check = v),
        Flag("Update:PreReleases", Updates, o => o.Update.PreReleases, (o, v) => o.Update.PreReleases = v),
    ];

    /// <summary>The definition of <paramref name="key"/> (case ignored), or null</summary>
    public static ServerSettingDefinition? Find(string key) => All.FirstOrDefault(definition => string.Equals(definition.Key, key, StringComparison.OrdinalIgnoreCase));
}
