using System.Buffers;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StripWolf.Server.Application.Identification;

/// <summary>
/// The identification file (docs/identification-file.md): what the barcode search and the OCR found per book file, by the file's
/// XXH3-128, and the catalogue answers for the codes found, so a new server takes the results over instead of reading the files
/// again. gzip-compressed JSON lines: a header line, then one line per book file and one per catalogue answer. Read line by line
/// with bounded lines; every value is checked, a line that is not valid is skipped.
/// </summary>
public static partial class IdentificationFile
{
    /// <summary>The <see cref="HeaderLine.Format"/> of the header line</summary>
    public const string Format = "stripwolf-identification";

    /// <summary>The format version this server writes and reads</summary>
    public const int Version = 1;

    /// <summary>The hash of <see cref="BookLine.File"/>: XXH3-128 of the whole file, 32 lower-case hex digits (<c>book.file_hash</c>)</summary>
    public const string HashName = "xxh128";

    /// <summary>The longest line read (a book file's line with its kept OCR pages takes a few KB)</summary>
    public const int MaxLineBytes = 4 * 1024 * 1024;

    /// <summary>File name of a download</summary>
    public static string FileName(DateTime now) => $"stripwolf-identification-{now:yyyy-MM-dd}.jsonl.gz";

    /// <summary>Starts a file: the gzip stream over <paramref name="destination"/> with the header line written</summary>
    public static async Task<GZipStream> StartAsync(Stream destination, DateTime created, CancellationToken cancellationToken)
    {
        var gzip = new GZipStream(destination, CompressionLevel.Optimal, leaveOpen: true);
        await WriteLineAsync(gzip, JsonSerializer.SerializeToUtf8Bytes(new HeaderLine(Format, Version, HashName, created, ServerVersion.Current),
            IdentificationFileJsonContext.Default.HeaderLine), cancellationToken);
        return gzip;
    }

    /// <summary>Writes the line of one book file</summary>
    public static Task WriteAsync(Stream gzip, KnownIdentification known, CancellationToken cancellationToken) =>
        WriteLineAsync(gzip, JsonSerializer.SerializeToUtf8Bytes(ToLine(known), IdentificationFileJsonContext.Default.BookLine), cancellationToken);

    /// <summary>Writes the line of one catalogue answer</summary>
    public static Task WriteAsync(Stream gzip, KnownLookup lookup, CancellationToken cancellationToken) =>
        WriteLineAsync(gzip, JsonSerializer.SerializeToUtf8Bytes(new LookupLine(new LookupValue(lookup.Code, lookup.Source, lookup.Result, lookup.Record, lookup.LookedUp)),
            IdentificationFileJsonContext.Default.LookupLine), cancellationToken);

    private static readonly byte[] NewLine = "\n"u8.ToArray();

    private static async Task WriteLineAsync(Stream gzip, byte[] json, CancellationToken cancellationToken)
    {
        await gzip.WriteAsync(json, cancellationToken);
        await gzip.WriteAsync(NewLine, cancellationToken);
    }

    /// <summary>
    /// Reads a file: its lines after the header, as book files and catalogue answers, each checked (a line that is not valid comes as
    /// <see cref="FileEntry.Skipped"/>). Throws <see cref="InvalidDataException"/> when the stream is no identification file this
    /// server reads (not gzip, no header, a newer format) or a line is longer than <see cref="MaxLineBytes"/>.
    /// </summary>
    public static async IAsyncEnumerable<FileEntry> ReadAsync(Stream source, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var gzip = new GZipStream(source, CompressionMode.Decompress, leaveOpen: true);
        var header = true;
        await foreach (var line in LinesAsync(gzip, cancellationToken))
        {
            if (header)
            {
                CheckHeader(line);
                header = false;
                continue;
            }
            if (line.Length == 0)
            {
                continue;
            }
            yield return Parse(line);
        }
        if (header)
        {
            throw new InvalidDataException("The file is empty");
        }
    }

    private static void CheckHeader(byte[] line)
    {
        HeaderLine? header;
        try
        {
            header = JsonSerializer.Deserialize(line, IdentificationFileJsonContext.Default.HeaderLine);
        }
        catch (JsonException)
        {
            header = null;
        }
        if (header is not { Format: Format })
        {
            throw new InvalidDataException("This is not an identification file");
        }
        if (header.Version > Version || header.Version < 1)
        {
            throw new InvalidDataException($"The file has format version {header.Version}; this server reads version {Version}");
        }
        if (header.Hash != HashName)
        {
            throw new InvalidDataException($"The file identifies books by {header.Hash}; this server by {HashName}");
        }
    }

    /// <summary>A line after the header</summary>
    internal static FileEntry Parse(ReadOnlySpan<byte> line)
    {
        try
        {
            // a line is a book file's (with "file") or a catalogue answer's (with "lookup")
            var probe = JsonSerializer.Deserialize(line, IdentificationFileJsonContext.Default.LineKind);
            if (probe?.File is not null)
            {
                return JsonSerializer.Deserialize(line, IdentificationFileJsonContext.Default.BookLine) is { } book && FromLine(book) is { } known
                    ? new FileEntry(known, null)
                    : FileEntry.Skipped;
            }
            if (probe?.Lookup is not null)
            {
                return JsonSerializer.Deserialize(line, IdentificationFileJsonContext.Default.LookupLine)?.Lookup is { } lookup && FromLine(lookup) is { } known
                    ? new FileEntry(null, known)
                    : FileEntry.Skipped;
            }
        }
        catch (JsonException)
        {
        }
        return FileEntry.Skipped;
    }

    /// <summary>The lines of a stream (without the line break), each at most <see cref="MaxLineBytes"/></summary>
    private static async IAsyncEnumerable<byte[]> LinesAsync(Stream stream, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var line = new ArrayBufferWriter<byte>(4096);
        try
        {
            while (true)
            {
                int read;
                try
                {
                    read = await stream.ReadAsync(buffer, cancellationToken);
                }
                catch (InvalidDataException)
                {
                    throw new InvalidDataException("The file is not gzip-compressed or it is damaged");
                }
                if (read == 0)
                {
                    break;
                }
                var start = 0;
                while (start < read)
                {
                    var end = Array.IndexOf(buffer, (byte)'\n', start, read - start);
                    var piece = buffer.AsSpan(start, (end < 0 ? read : end) - start);
                    if (line.WrittenCount + piece.Length > MaxLineBytes)
                    {
                        throw new InvalidDataException($"A line of the file is longer than {MaxLineBytes / 1024 / 1024} MB");
                    }
                    line.Write(piece);
                    if (end < 0)
                    {
                        break;
                    }
                    yield return TrimEnd(line.WrittenSpan).ToArray();
                    line.ResetWrittenCount();
                    start = end + 1;
                }
            }
            if (line.WrittenCount > 0)
            {
                yield return TrimEnd(line.WrittenSpan).ToArray();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static ReadOnlySpan<byte> TrimEnd(ReadOnlySpan<byte> line) => line.Length > 0 && line[^1] == (byte)'\r' ? line[..^1] : line;

    /// <summary>The stored form of a book file's results (<c>known_identification.record</c>): its line as JSON, zlib-compressed</summary>
    public static byte[] Pack(KnownIdentification known)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            JsonSerializer.Serialize(zlib, ToLine(known), IdentificationFileJsonContext.Default.BookLine);
        }
        return packed.ToArray();
    }

    /// <summary>The results of a stored record (<see cref="Pack"/>); null when it cannot be read (checked again like a line)</summary>
    public static KnownIdentification? Unpack(byte[] stored)
    {
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(stored), CompressionMode.Decompress);
            return JsonSerializer.Deserialize(zlib, IdentificationFileJsonContext.Default.BookLine) is { } line ? FromLine(line) : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            return null;
        }
    }

    private static BookLine ToLine(KnownIdentification known) => new(
        known.FileHash,
        known.Barcode is { } barcode ? new BarcodeValue(barcode.ReaderVersion, barcode.Result, barcode.Code, barcode.Page) : null,
        known.Ocr is { } ocr ? new OcrValue(ocr.ReaderVersion, ocr.Scan.Result, ocr.Scan.Isbn, ocr.Scan.Isbns.Count == 0 ? null : [.. ocr.Scan.Isbns], ocr.Scan.Page,
            ocr.Scan.Line, ocr.Scan.Pages, Math.Round(ocr.Scan.Seconds, 2), ocr.Scan.Code, ocr.Scan.CodePage,
            ocr.Scan.ReadPages.Count == 0 ? null : [.. ocr.Scan.ReadPages], ocr.Scan.FailedPages.Count == 0 ? null : [.. ocr.Scan.FailedPages],
            ocr.Scan.PageTexts.Count == 0 ? null : [.. ocr.Scan.PageTexts.Select(page => new KeptPageValue(page.Page, page.Version, page.Lines is null ? null : [.. page.Lines]))])
            : null);

    // the limits of the values of a line: far above what a search stores, low enough that a made-up file cannot bloat the database
    private const int MaxVersion = 1_000_000;
    private const int MaxPage = 100_000;
    private const int MaxPages = 1_000;
    private const int MaxIsbns = 50;
    private const int MaxText = 2_000;
    private const int MaxLinesPerPage = 5_000;
    private const int MaxRecordChars = 1_000_000;

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex HashPattern();

    /// <summary>A barcode code as stored: the EAN-13, and a space and the 2- or 5-digit add-on when there is one</summary>
    [GeneratedRegex("^[0-9]{13}( [0-9]{2}| [0-9]{5})?$")]
    private static partial Regex CodePattern();

    [GeneratedRegex("^[0-9A-Za-z -]{1,40}$")]
    private static partial Regex LookupCodePattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,40}$")]
    private static partial Regex SourcePattern();

    private static KnownIdentification? FromLine(BookLine line)
    {
        if (line.File is not { } hash || !HashPattern().IsMatch(hash) || (line.Barcode is null && line.Ocr is null))
        {
            return null;
        }
        KnownBarcode? barcode = null;
        if (line.Barcode is { } b)
        {
            var valid = b.Version is >= 0 and <= MaxVersion && b.Page is >= 1 and <= MaxPage
                && (b.Result == BarcodeResults.Found ? b.Code is not null && CodePattern().IsMatch(b.Code) : b.Result == BarcodeResults.None && b.Code is null);
            if (!valid)
            {
                return null;
            }
            barcode = new KnownBarcode(b.Version, b.Result!, b.Code, b.Page);
        }
        KnownOcr? ocr = null;
        if (line.Ocr is { } o)
        {
            var valid = o.Version is >= 0 and <= MaxVersion
                && o.Result is OcrResults.Found or OcrResults.None or OcrResults.NoTextPage
                && (o.Result == OcrResults.Found) == (o.Isbn is not null)
                && (o.Isbn is null || Isbn.IsIsbn13(o.Isbn))
                && (o.Isbns is null || (o.Isbns.Length <= MaxIsbns && o.Isbns.All(Isbn.IsIsbn13)))
                && o.Page is null or (>= 1 and <= MaxPage) && o.CodePage is null or (>= 1 and <= MaxPage)
                && (o.Line is null || o.Line.Length <= MaxText)
                && o.Pages is >= 0 and <= MaxPages && double.IsFinite(o.Seconds) && o.Seconds is >= 0 and <= 1_000_000
                && (o.Code is null || CodePattern().IsMatch(o.Code))
                && ValidPages(o.ReadPages) && ValidPages(o.FailedPages)
                && (o.Kept is null || (o.Kept.Length <= MaxPages && o.Kept.All(ValidKept) && o.Kept.Select(k => k.Page).Distinct().Count() == o.Kept.Length));
            if (!valid)
            {
                return null;
            }
            ocr = new KnownOcr(o.Version, new OcrScan(o.Result!, o.Isbn, o.Page, o.Line, o.Pages, o.Seconds, o.Code, o.CodePage)
            {
                Isbns = o.Isbns ?? [],
                ReadPages = o.ReadPages ?? [],
                FailedPages = o.FailedPages ?? [],
                PageTexts = o.Kept?.Select(k => new OcrPageText(k.Page, k.Version, k.Lines)).ToList() ?? [],
            });
        }
        return new KnownIdentification(hash, barcode, ocr);
    }

    private static bool ValidPages(int[]? pages) => pages is null || (pages.Length <= MaxPages && pages.All(page => page is >= 1 and <= MaxPage));

    private static bool ValidKept(KeptPageValue page) =>
        page.Page is >= 1 and <= MaxPage && page.Version is >= 0 and <= MaxVersion
        && (page.Lines is null || (page.Lines.Length <= MaxLinesPerPage && page.Lines.All(text => text is not null && text.Length <= MaxText)));

    private static KnownLookup? FromLine(LookupValue lookup)
    {
        var valid = lookup.Code is not null && LookupCodePattern().IsMatch(lookup.Code)
            && lookup.Source is not null && SourcePattern().IsMatch(lookup.Source)
            && lookup.Date is { } date && date.Year is >= 2000 and <= 9999
            && (lookup.Result == IsbnLookupResults.None ? lookup.Record is null
                : lookup.Result == IsbnLookupResults.Found && lookup.Record is { Length: <= MaxRecordChars } record && IsRecord(record));
        return valid ? new KnownLookup(lookup.Code!, lookup.Source!, lookup.Result!, lookup.Record, DateTime.SpecifyKind(lookup.Date!.Value.ToUniversalTime(), DateTimeKind.Utc)) : null;
    }

    /// <summary>A catalogue record the lookup can read (<c>isbn_lookup.record</c>)</summary>
    private static bool IsRecord(string record)
    {
        try
        {
            return JsonSerializer.Deserialize(record, BookRecordJsonContext.Default.BookRecord) is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>One line of a file after the header: a book file's results or a catalogue answer (both null: skipped)</summary>
    public sealed record FileEntry(KnownIdentification? Book, KnownLookup? Lookup)
    {
        public static readonly FileEntry Skipped = new(null, null);
    }

    internal sealed record HeaderLine(string? Format, int Version, string? Hash, DateTime? Created, string? Server);

    internal sealed record LineKind(string? File, JsonElement? Lookup);

    internal sealed record BookLine(string? File, BarcodeValue? Barcode, OcrValue? Ocr);

    internal sealed record BarcodeValue(int Version, string? Result, string? Code, int Page);

    internal sealed record OcrValue(int Version, string? Result, string? Isbn, string[]? Isbns, int? Page, string? Line, int Pages, double Seconds, string? Code,
        int? CodePage, int[]? ReadPages, int[]? FailedPages, KeptPageValue[]? Kept);

    /// <summary>A page kept by the OCR: <see cref="Lines"/> the lines read, null for a page the text page test turned down</summary>
    internal sealed record KeptPageValue(int Page, int Version, string[]? Lines);

    internal sealed record LookupLine(LookupValue? Lookup);

    internal sealed record LookupValue(string? Code, string? Source, string? Result, string? Record, DateTime? Date);
}

/// <summary>Source-generated JSON for <see cref="IdentificationFile"/></summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    NumberHandling = JsonNumberHandling.Strict)]
[JsonSerializable(typeof(IdentificationFile.HeaderLine))]
[JsonSerializable(typeof(IdentificationFile.LineKind))]
[JsonSerializable(typeof(IdentificationFile.BookLine))]
[JsonSerializable(typeof(IdentificationFile.LookupLine))]
internal sealed partial class IdentificationFileJsonContext : JsonSerializerContext;
