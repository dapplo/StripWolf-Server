namespace StripWolf.Server.Application.Identification;

/// <summary>
/// How many books the barcode search and the OCR search for at the same time (docs/architecture.md, "Barcodes"): decided by
/// <c>StripWolf:IdentificationSpeed</c> (<see cref="SearchSpeeds"/>) and the processors, for the OCR also by the memory the
/// server may use (each book read by OCR at the same time needs its own models and working memory). Read every time it is needed, so a
/// changed setting counts at the next book: a running search starts over with the new number.
/// <para>
/// A time slot (<c>StripWolf:IdentificationSlot</c>, <see cref="DailyTimeRange"/>, in the server's time zone) gives the hours of the
/// day another speed (<c>StripWolf:IdentificationSlotSpeed</c>): fast at night and quiet by day, or the other way round. Because the
/// number is read before every book, a running search changes over at the next book after the slot begins or ends; nothing has
/// to wake it.
/// </para>
/// <para>
/// While the server runs warm (<see cref="BackgroundPause.SlowedForHeat"/>, the <see cref="TemperatureGuard"/>) the searches read one
/// book at a time, whatever the speed: a running search starts over with one worker at its next book.
/// </para>
/// </summary>
public sealed class IdentificationWorkers(StripWolfOptions options, TimeProvider clock, BackgroundPause? pause = null)
{
    /// <summary>The most books searched at the same time, whatever the machine (the background threads and image slots are sized for it)</summary>
    public const int Max = SearchSpeeds.MaxBooks;

    private int _measured;

    /// <summary>Books the barcode search reads at the same time</summary>
    public int Books => Volatile.Read(ref _measured) is > 0 and var measured ? measured
        : pause?.SlowedForHeat == true ? 1
        : SearchSpeeds.Books(Speed, Environment.ProcessorCount);

    /// <summary>The speed that counts now: the slot's inside the time slot, else the setting</summary>
    public string Speed => SpeedAt(options.IdentificationSpeed, options.IdentificationSlot, options.IdentificationSlotSpeed, TimeOnly.FromDateTime(clock.GetLocalNow().DateTime));

    /// <summary>
    /// The speed at <paramref name="time"/> of the day: <paramref name="slotSpeed"/> inside <paramref name="slot"/>, else
    /// <paramref name="speed"/> (also when the slot cannot be read); a value that is no speed counts as balanced
    /// </summary>
    public static string SpeedAt(string? speed, string? slot, string? slotSpeed, TimeOnly time) =>
        SearchSpeeds.Known(DailyTimeRange.TryParse(slot, out var range) && range.Contains(time) ? slotSpeed : speed);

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

    /// <summary>An identification test measures now</summary>
    public bool Measuring => Volatile.Read(ref _measured) > 0;

    private sealed class Measurement(IdentificationWorkers workers) : IDisposable
    {
        public void Dispose() => Volatile.Write(ref workers._measured, 0);
    }

    /// <summary>Books the OCR reads at the same time: <see cref="Books"/>, less on a machine with little memory</summary>
    public int OcrBooks => Math.Min(Books, SearchSpeeds.TextBooksByMemory(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes));
}
