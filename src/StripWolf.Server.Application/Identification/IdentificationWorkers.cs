namespace StripWolf.Server.Application.Identification;

/// <summary>The values of <c>StripWolf:IdentificationSpeed</c>: how much of the machine the barcode and OCR searches may use</summary>
public static class IdentificationSpeeds
{
    /// <summary>One book at a time: the least memory and one processor</summary>
    public const string Quiet = "QUIET";

    /// <summary>Half the processors (the default)</summary>
    public const string Balanced = "BALANCED";

    /// <summary>All processors but one, for the first pass over a large collection</summary>
    public const string Fast = "FAST";

    /// <summary>Every value, slowest first</summary>
    public static IReadOnlyList<string> All { get; } = [Quiet, Balanced, Fast];
}

/// <summary>
/// How many books the barcode search and the OCR search for at the same time (docs/architecture.md, "Barcodes"): decided by
/// <c>StripWolf:IdentificationSpeed</c> (<see cref="IdentificationSpeeds"/>) and the processors, for the OCR also by the memory the
/// server may use (each book read by OCR at the same time needs its own models and working memory). Read every time it is needed, so a
/// changed setting counts at the next book: a running search starts over with the new number.
/// </summary>
public sealed class IdentificationWorkers(StripWolfOptions options)
{
    /// <summary>The most books searched at the same time, whatever the machine (the background threads and image slots are sized for it)</summary>
    public const int Max = ScanSettings.MaxWorkers;

    /// <summary>
    /// Memory the server must be allowed per book read by OCR at the same time, after the first gigabyte for everything else (a page
    /// read takes about 200 MB with its models, docs/ocr.md "Memory")
    /// </summary>
    public const long MemoryPerOcrBook = 512L * 1024 * 1024;

    private const long MemoryForTheRest = 1024L * 1024 * 1024;

    private int _measured;

    /// <summary>Books the barcode search reads at the same time</summary>
    public int Books => Volatile.Read(ref _measured) is > 0 and var measured ? measured : For(options.IdentificationSpeed, Environment.ProcessorCount);

    /// <summary>
    /// An identification test measures <paramref name="books"/> at the same time: until the result is disposed that is the number,
    /// whatever the setting, so the image slots and the OCR's page turns follow it (the test runs as a background task, so no
    /// search of a library runs beside it)
    /// </summary>
    public IDisposable Measure(int books)
    {
        Volatile.Write(ref _measured, Math.Clamp(books, 1, Max));
        return new Measurement(this);
    }

    private sealed class Measurement(IdentificationWorkers workers) : IDisposable
    {
        public void Dispose() => Volatile.Write(ref workers._measured, 0);
    }

    /// <summary>Books the OCR reads at the same time: <see cref="Books"/>, less on a machine with little memory</summary>
    public int OcrBooks => Math.Min(Books, ByMemory(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes));

    /// <summary>The books at the same time for a speed on a machine with <paramref name="processors"/> processors (an unknown speed counts as balanced)</summary>
    public static int For(string? speed, int processors)
    {
        processors = Math.Max(1, processors);
        var books = speed?.Trim().ToUpperInvariant() switch
        {
            IdentificationSpeeds.Quiet => 1,
            IdentificationSpeeds.Fast => Math.Max(processors - 1, Math.Min(processors, 2)),
            _ => Math.Max(1, processors / 2),
        };
        return Math.Min(books, Max);
    }

    /// <summary>The books the OCR may read at the same time with <paramref name="availableBytes"/> of memory for the whole server (at least 1)</summary>
    public static int ByMemory(long availableBytes) =>
        availableBytes <= 0 ? 1 : (int)Math.Clamp((availableBytes - MemoryForTheRest) / MemoryPerOcrBook, 1, Max);
}
