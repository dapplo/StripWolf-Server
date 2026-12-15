namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The book number shown before the title under a book's cover ("12 De mysterieuze mijn"), so a series reads in order at a glance.
/// It is left out when there is none, or when the title already starts with it ("12", "12 - De mysterieuze mijn", "#12").
/// </summary>
public static class BookNumber
{
    /// <summary>The number to show before <paramref name="title"/>, or null</summary>
    public static string? Shown(string? number, string? title)
    {
        var n = number?.Trim() ?? "";
        if (n.Length == 0)
        {
            return null;
        }
        var t = (title ?? "").TrimStart().TrimStart('#').TrimStart();
        if (t.StartsWith(n, StringComparison.OrdinalIgnoreCase) && (t.Length == n.Length || !char.IsLetterOrDigit(t[n.Length])))
        {
            return null;
        }
        return n;
    }
}
