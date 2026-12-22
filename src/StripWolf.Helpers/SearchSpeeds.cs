namespace StripWolf.Helpers;

/// <summary>How much of a computer the barcode and text searches may use, and how many books that is at the same time</summary>
public static class SearchSpeeds
{
    /// <summary>One book at a time: the least memory and one processor</summary>
    public const string Quiet = "QUIET";

    /// <summary>Half the processors (the default)</summary>
    public const string Balanced = "BALANCED";

    /// <summary>All processors but one, for the first pass over a large collection</summary>
    public const string Fast = "FAST";

    /// <summary>The most books searched at the same time, whatever the machine</summary>
    public const int MaxBooks = 16;

    /// <summary>
    /// Memory a program must be allowed per book read by OCR at the same time, after the first gigabyte for everything else (a page
    /// read takes about 200 MB with its models, docs/ocr.md "Memory")
    /// </summary>
    public const long MemoryPerTextBook = 512L * 1024 * 1024;

    private const long MemoryForTheRest = 1024L * 1024 * 1024;

    /// <summary>Every value, slowest first</summary>
    public static IReadOnlyList<string> All { get; } = [Quiet, Balanced, Fast];

    /// <summary>The speed named by <paramref name="value"/>, balanced when it names none</summary>
    public static string Known(string? value) =>
        All.FirstOrDefault(speed => string.Equals(speed, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Balanced;

    /// <summary>The books at the same time for a speed on a machine with <paramref name="processors"/> processors (an unknown speed counts as balanced)</summary>
    public static int Books(string? speed, int processors)
    {
        processors = Math.Max(1, processors);
        var books = Known(speed) switch
        {
            Quiet => 1,
            Fast => Math.Max(processors - 1, Math.Min(processors, 2)),
            _ => Math.Max(1, processors / 2),
        };
        return Math.Min(books, MaxBooks);
    }

    /// <summary>The books whose text may be read at the same time with <paramref name="availableBytes"/> of memory for the whole program (at least 1)</summary>
    public static int TextBooksByMemory(long availableBytes) =>
        availableBytes <= 0 ? 1 : (int)Math.Clamp((availableBytes - MemoryForTheRest) / MemoryPerTextBook, 1, MaxBooks);
}
