namespace StripWolf.Server.Domain;

/// <summary>What an identification test is doing in the run it measures now (<see cref="IdentificationTest.RunningPhase"/>)</summary>
public static class IdentificationTestPhases
{
    /// <summary>The barcode search of the sample</summary>
    public const string Barcodes = "BARCODES";

    /// <summary>The OCR of the sample</summary>
    public const string Ocr = "OCR";
}

/// <summary>One measured run of an identification test: the sample searched for barcodes and read by OCR once, nothing stored</summary>
/// <param name="Speed">The identification speed it stands for (<c>QUIET</c>, <c>BALANCED</c>, <c>FAST</c>)</param>
/// <param name="Workers">Books searched for a barcode at the same time</param>
/// <param name="OcrWorkers">Books read by OCR at the same time (fewer than <paramref name="Workers"/> on a server with little memory; 0: no OCR in this test)</param>
/// <param name="ReadAhead">The next book of each worker was read into the file cache ahead</param>
/// <param name="Books">Books of the sample</param>
/// <param name="BarcodeSeconds">How long the barcode search of the sample took</param>
/// <param name="OcrSeconds">How long the OCR of the sample's books without a barcode took (the books the library's OCR would read)</param>
/// <param name="CpuSeconds">Processor time the server used meanwhile</param>
/// <param name="PeakMemoryBytes">The most memory the server process held meanwhile</param>
/// <param name="Found">Books in which a barcode or an ISBN was found (the same in every run, or the runs do not compare)</param>
/// <param name="Slowed">Someone read meanwhile, so the searches paused: the result says less</param>
public sealed record IdentificationTestRun(string Speed, int Workers, int OcrWorkers, bool ReadAhead, int Books, double BarcodeSeconds, double OcrSeconds,
    double CpuSeconds, long PeakMemoryBytes, int Found, bool Slowed)
{
    /// <summary>Both passes together</summary>
    public double Seconds => Math.Round(BarcodeSeconds + OcrSeconds, 2);

    /// <summary>Books per minute through both passes, null when nothing was measured</summary>
    public double? BooksPerMinute => Seconds > 0 && Books > 0 ? Math.Round(Books * 60 / Seconds, 1) : null;
}

/// <summary>
/// An identification test of a library (docs/scan-speed.md, "Barcode and OCR test"): a sample of its books searched for barcodes
/// and read by OCR like the background searches do, once per identification speed and once more with read-ahead, without storing
/// anything; it recommends the slowest speed that is within <see cref="MinGainPercent"/> % of the fastest, and read-ahead when that
/// gains as much.
/// </summary>
/// <param name="Id">Changes with every test</param>
/// <param name="State">One of <see cref="ScanTestStates"/></param>
/// <param name="SampleSize">Books per run asked for</param>
/// <param name="SampleBooks">Books per run in fact (a small library has fewer)</param>
/// <param name="CurrentSpeed">The server's identification speed when the test was queued</param>
/// <param name="CurrentReadAhead">The server's read-ahead setting when the test was queued</param>
/// <param name="Ocr">The runs include the OCR (the library reads imprint pages and the OCR can run here)</param>
/// <param name="ReadAheadSupported">Read-ahead can be measured here (Linux)</param>
/// <param name="Runs">The runs measured so far, in order</param>
/// <param name="RunningSpeed">The speed of the run measured now, null between runs</param>
/// <param name="RunningReadAhead">The run measured now reads ahead</param>
/// <param name="RunningPhase">One of <see cref="IdentificationTestPhases"/></param>
/// <param name="RunningDone">Books done in the pass that runs now</param>
/// <param name="RecommendedSpeed">The speed to use, once the test is done</param>
/// <param name="RecommendedReadAhead">Whether to read ahead, once the test is done</param>
/// <param name="GainPercent">How much faster the recommendation is than the current settings, in percent (0: keep them)</param>
/// <param name="Problem">Why it failed, one of <see cref="ScanTestProblems"/></param>
public sealed record IdentificationTest(
    string Id,
    string LibraryId,
    string State,
    int SampleSize,
    int SampleBooks,
    DateTime QueuedAt,
    DateTime? StartedAt,
    DateTime? EndedAt,
    string CurrentSpeed,
    bool CurrentReadAhead,
    bool Ocr,
    bool ReadAheadSupported,
    IReadOnlyList<IdentificationTestRun> Runs,
    string? RunningSpeed,
    bool RunningReadAhead,
    string? RunningPhase,
    int RunningDone,
    string? RecommendedSpeed,
    bool? RecommendedReadAhead,
    double GainPercent,
    string? Problem)
{
    /// <summary>A faster setting must gain at least this much to be recommended over a quieter one</summary>
    public const int MinGainPercent = 5;
}
