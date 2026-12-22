using StripWolf.Formats.Identifiers;

namespace StripWolf.Formats.Ocr;

/// <summary>
/// The UPCs known in a library by their ten middle digits (<see cref="IssueCodeText.MiddleDigits"/>), for completing the ten digits
/// the OCR reads under the bars of another issue of the same series (docs/ocr.md, "Finding UPCs"). Ten digits that two different
/// known codes share complete nothing. Thread-safe: one per OCR run, shared by the books it reads at the same time.
/// </summary>
public sealed class KnownUpcs
{
    private readonly Dictionary<string, string?> _byMiddle = new(StringComparer.Ordinal);

    public KnownUpcs(IEnumerable<string> codes)
    {
        foreach (var code in codes)
        {
            Add(code);
        }
    }

    /// <summary>How many series codes can complete digits</summary>
    public int Count
    {
        get
        {
            lock (_byMiddle)
            {
                return _byMiddle.Values.Count(code => code is not null);
            }
        }
    }

    /// <summary>Adds a code (13 digits; anything else is ignored)</summary>
    public void Add(string code)
    {
        if (IssueCodeText.MiddleDigits(code) is not { } middle)
        {
            return;
        }
        lock (_byMiddle)
        {
            if (_byMiddle.TryGetValue(middle, out var known))
            {
                if (known is not null && known != code)
                {
                    // two codes with the same ten digits: neither is taken
                    _byMiddle[middle] = null;
                }
                return;
            }
            _byMiddle[middle] = code;
        }
    }

    /// <summary>The known code with these ten middle digits, or null (as <c>series</c> of <see cref="IssueCodeText.Find"/>)</summary>
    public string? Complete(string middle)
    {
        lock (_byMiddle)
        {
            return _byMiddle.GetValueOrDefault(middle);
        }
    }
}
