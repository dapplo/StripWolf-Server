namespace StripWolf.Server.Client.Logic;

/// <summary>
/// One field of a metadata editor: the value and its lock, compared with the original so a PATCH only carries what
/// changed (absent = keep, see the contracts' <c>Optional&lt;T&gt;</c>). Editing the value locks it, as Komga's UI does.
/// </summary>
public sealed class EditField(string original, bool originalLock)
{
    private string _value = original;

    public string Original { get; } = original;
    public bool OriginalLock { get; } = originalLock;
    public bool Lock { get; set; } = originalLock;

    public string Value
    {
        get => _value;
        set
        {
            if (value != _value)
            {
                _value = value;
                Lock = true;
            }
        }
    }

    public bool Changed => Normalize(Value) != Normalize(Original);

    public bool LockChanged => Lock != OriginalLock;

    public bool? LockPatch => LockChanged || Changed ? Lock : null;

    /// <summary>Lines of a multi-line field, trimmed, empty ones dropped, duplicates removed</summary>
    public IReadOnlyList<string> Lines => SplitLines(Value);

    /// <summary>"label | value" lines</summary>
    public IReadOnlyList<(string Left, string Right)> Pairs => SplitPairs(Value);

    public static IReadOnlyList<(string Left, string Right)> SplitPairs(string text) =>
        SplitLines(text).Select(line =>
        {
            var bar = line.IndexOf('|');
            return bar < 0 ? ("", line.Trim()) : (line[..bar].Trim(), line[(bar + 1)..].Trim());
        }).ToList();

    public static IReadOnlyList<string> SplitLines(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Distinct().ToList();

    public static string JoinLines(IEnumerable<string> lines) => string.Join("\n", lines);

    private static string Normalize(string value) => string.Join("\n", value.Replace("\r", "").Split('\n').Select(l => l.TrimEnd())).Trim();
}
