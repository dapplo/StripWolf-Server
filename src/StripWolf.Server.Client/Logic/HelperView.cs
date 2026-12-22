using System.Globalization;

namespace StripWolf.Server.Client.Logic;

/// <summary>What the live view of a helper's page shows of its status</summary>
public static class HelperView
{
    /// <summary>The columns of the graph</summary>
    public const int Minutes = 30;

    /// <summary>The steps of a search, in the order a book goes through them</summary>
    public static readonly string[] Steps = ["READING", "BARCODE", "TEXT", "IDLE"];

    /// <summary>
    /// The seconds the books left take at the present speed; null while it is not known, and when nothing is left. Only a guess: text
    /// takes far longer than barcodes, and the server may search too.
    /// </summary>
    public static double? TimeLeft(HelperStatusDto status) =>
        status.Phase == "WORKING" && status.BooksPerMinute is > 0 and var pace && status.Libraries?.Sum(library => (long)library.Barcodes + library.Texts) is > 0 and var left
            ? left / pace * 60
            : null;

    /// <summary>The value at the top of the graph: a round number not below the largest column</summary>
    public static int Top(IEnumerable<HelperMinuteDto> minutes)
    {
        var most = minutes.Select(minute => minute.Books).DefaultIfEmpty().Max();
        for (var ten = 1; ; ten *= 10)
        {
            foreach (var step in new[] { 5, 10, 20 })
            {
                if (most <= step * ten)
                {
                    return step * ten;
                }
            }
        }
    }

    /// <summary>The height of a column, a share of the graph</summary>
    public static string Height(int books, int top) => string.Create(CultureInfo.InvariantCulture, $"{100.0 * books / top:0.#}%");
}
