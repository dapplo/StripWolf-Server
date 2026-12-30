namespace StripWolf.Server.Application.Conversion;

/// <summary>Who waits for a conversion: an explicit request first, then a reader who opened the book, then library conversions, then conversions ahead of time, and last the archives that read well as they are</summary>
public enum ConversionPriority
{
    Requested = 0,
    Reading = 1,
    Library = 2,
    AheadOfTime = 3,

    /// <summary>Library conversions of archives that are not solid: possibly the whole library, which takes days, so other work does not wait for them</summary>
    Archives = 4,
}

/// <summary>
/// A conversion in the <see cref="ConversionQueue"/>, from the moment it is queued until it is done: what is asked for, how far it is,
/// and where its CBZ went. The queue changes its state under its lock; the one worker writes the rest.
/// </summary>
internal sealed class QueuedConversion(string key, string bookId, string libraryId, string kind, ConversionPriority priority, long sequence, long estimate = 0)
    : IRunningConversion
{
    public readonly string Key = key;
    public readonly string BookId = bookId;
    public readonly string LibraryId = libraryId;

    /// <summary>One of <see cref="ConversionKinds"/></summary>
    public readonly string Kind = kind;

    /// <summary>Bytes reserved in the pinned share while an ahead-of-time job waits (the source file's size)</summary>
    public readonly long Estimate = estimate;
    public ConversionPriority Priority = priority;
    public long Sequence = sequence;
    public bool Running;

    /// <summary>
    /// Picked by the worker, which is still checking the free disk space: it is not converting yet, and while the disk is too
    /// full it goes back to the queue, so the admin views show it as waiting
    /// </summary>
    public bool CheckingSpace;

    /// <summary>Converting right now (what the admin views and the book status call running)</summary>
    public bool Converting => Running && !CheckingSpace;

    /// <summary>An admin asked to try anyway: PDF pages are rendered with <see cref="PdfLimits.Raised"/></summary>
    public bool RaisedLimits;

    /// <summary>A smaller copy whose very large pages get less resolution</summary>
    public SmallerPages PageSize;
    public int PagesDone;
    public int PagesTotal;

    /// <summary>How often this book ran out of disk space; its expected size doubles each time</summary>
    public int DiskFullTries;

    /// <summary>The library task whose conversions this job counts for (the scan after which it was queued), or null; changed under the lock</summary>
    public ScanProgress? Scan;

    /// <summary>The book's name for the progress and the history, set when the job starts converting</summary>
    public string BookName = "";

    /// <summary>Why it was queued (one of <see cref="ConversionReasons"/>), from its kind and first priority</summary>
    public readonly string Reason = kind is ConversionKinds.Library or ConversionKinds.AheadOfTime ? ConversionReasons.Scan
        : priority == ConversionPriority.Requested ? ConversionReasons.Requested : ConversionReasons.Reader;

    // for the history, set by the run: what was converted and where the CBZ went
    public string Source = "";
    public int Pages;
    public long Bytes;
    public string Destination = ConversionDestinations.None;
    public string? TargetFile;

    /// <summary>The full path a library conversion chose for its CBZ, which nothing else may take; set while <see cref="StoredCbzs"/> chooses it</summary>
    public volatile string? StoredFile;

    /// <summary>How far it is, for the book's page; <paramref name="info"/> is its book</summary>
    public ConversionStatus Status(BookFileInfo info) =>
        new(info.Id, Converting ? ConversionStates.Running : ConversionStates.Queued, PagesDone, PagesTotal > 0 ? PagesTotal : info.PageCount);

    /// <summary>Notes the book being converted (for the progress and the history)</summary>
    public void Describe(BookFileInfo info)
    {
        Volatile.Write(ref BookName, info.Name);
        Source = ConvertibleBooks.SourceOf(info, Kind);
        Pages = info.PageCount;
    }

    /// <summary>One more page was written (from the converting thread): the task's progress shows it with its next push</summary>
    public void SetPagesDone(int done)
    {
        Volatile.Write(ref PagesDone, done);
        Volatile.Read(ref Scan)?.ConversionPagesChanged();
    }

    string IRunningConversion.Name => Volatile.Read(ref BookName);
    int IRunningConversion.PagesDone => Volatile.Read(ref PagesDone);
    int IRunningConversion.PagesTotal => Volatile.Read(ref PagesTotal);
}
