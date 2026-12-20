namespace StripWolf.Server.Contracts.Admin;

/// <summary>What an identification test is doing in the run it measures now (<see cref="IdentificationTestDto.RunningPhase"/>)</summary>
public static class IdentificationTestPhases
{
    /// <summary>The barcode search of the sample</summary>
    public const string Barcodes = "BARCODES";

    /// <summary>The OCR of the sample's books without a barcode</summary>
    public const string Ocr = "OCR";
}

/// <summary>One measured run of an identification test: the sample searched for barcodes and read by OCR once, nothing stored</summary>
/// <param name="Speed">The identification speed it stands for: <c>QUIET</c>, <c>BALANCED</c> or <c>FAST</c> (the server setting <c>IdentificationSpeed</c>)</param>
/// <param name="Workers">Books searched for a barcode at the same time</param>
/// <param name="OcrWorkers">Books read by OCR at the same time (fewer than <paramref name="Workers"/> on a server with little memory; 0: no OCR in this test)</param>
/// <param name="ReadAhead">The next book of each worker was read into the file cache ahead (the server setting <c>IdentificationReadAhead</c>)</param>
/// <param name="Books">Books of the sample</param>
/// <param name="BarcodeSeconds">How long the barcode search of the sample took</param>
/// <param name="OcrSeconds">How long the OCR of the sample's books without a barcode took</param>
/// <param name="CpuSeconds">Processor time the server used meanwhile</param>
/// <param name="PeakMemoryBytes">The most memory the server process held meanwhile</param>
/// <param name="Found">Books in which a barcode or an ISBN was found</param>
/// <param name="Slowed">Someone read meanwhile, so the searches paused: the result says less</param>
/// <param name="Seconds">Both passes together</param>
/// <param name="BooksPerMinute">Books per minute through both passes</param>
public sealed record IdentificationTestRunDto(string Speed, int Workers, int OcrWorkers, bool ReadAhead, int Books, double BarcodeSeconds, double OcrSeconds,
    double CpuSeconds, long PeakMemoryBytes, int Found, bool Slowed, double Seconds, double? BooksPerMinute);

/// <summary>
/// An identification test of a library (<c>GET</c>, <c>POST</c> and <c>DELETE /api/stripwolf/v1/admin/libraries/{id}/identification-test</c>,
/// docs/scan-speed.md "Barcode and OCR test")
/// </summary>
/// <param name="Id">The test</param>
/// <param name="LibraryId">The library</param>
/// <param name="State">One of <see cref="ScanTestStates"/></param>
/// <param name="SampleSize">Books asked for</param>
/// <param name="SampleBooks">Books in the sample</param>
/// <param name="QueuedAt">When it was asked for</param>
/// <param name="StartedAt">When it started</param>
/// <param name="EndedAt">When it ended</param>
/// <param name="CurrentSpeed">The server's identification speed when the test was queued</param>
/// <param name="CurrentReadAhead">The server's read-ahead setting when the test was queued</param>
/// <param name="Ocr">The runs include the OCR (the library reads imprint pages and the OCR can run on this server)</param>
/// <param name="ReadAheadSupported">Read-ahead is measured here (Linux)</param>
/// <param name="Runs">The measured runs, in order</param>
/// <param name="RunningSpeed">The speed of the run measured now</param>
/// <param name="RunningReadAhead">The run measured now reads ahead</param>
/// <param name="RunningPhase">One of <see cref="IdentificationTestPhases"/></param>
/// <param name="RunningDone">Books done in the pass that runs now</param>
/// <param name="RecommendedSpeed">Once done: the slowest speed within 5 % of the fastest</param>
/// <param name="RecommendedReadAhead">Once done: whether read-ahead gained at least 5 %</param>
/// <param name="GainPercent">How much faster the recommendation is than the current settings (0: not faster)</param>
/// <param name="Problem">Why it failed, one of <see cref="ScanTestProblems"/></param>
public sealed record IdentificationTestDto(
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
    IReadOnlyList<IdentificationTestRunDto> Runs,
    string? RunningSpeed,
    bool RunningReadAhead,
    string? RunningPhase,
    int RunningDone,
    string? RecommendedSpeed,
    bool? RecommendedReadAhead,
    double GainPercent,
    string? Problem);

/// <summary>Body of <c>POST /api/stripwolf/v1/admin/libraries/{id}/identification-test</c></summary>
/// <param name="SampleSize">Books to search in every run (5 to 500; default 40)</param>
public sealed record IdentificationTestRequestDto(int? SampleSize = null);
