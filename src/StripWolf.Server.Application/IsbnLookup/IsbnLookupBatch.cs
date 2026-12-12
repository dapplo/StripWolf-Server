namespace StripWolf.Server.Application.IsbnLookup;

/// <summary>
/// When the barcode or OCR search hands the ISBNs it found to the lookup (docs/isbn-lookup.md, "When it runs"): every
/// <see cref="Size"/> ISBNs, or when the first not handed over waited <see cref="MaxWait"/>, so a long search neither keeps them
/// waiting for hours nor gives way after every book
/// </summary>
public sealed class IsbnLookupBatch
{
    public const int Size = 10;

    public static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);

    private int _waiting;
    private long _first;

    /// <summary>An ISBN was found; true when the lookup should run now (the batch starts over)</summary>
    public bool Found(TimeProvider clock)
    {
        if (_waiting++ == 0)
        {
            _first = clock.GetTimestamp();
        }
        if (_waiting < Size && clock.GetElapsedTime(_first) < MaxWait)
        {
            return false;
        }
        _waiting = 0;
        return true;
    }
}
