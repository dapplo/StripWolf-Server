using System.Globalization;

namespace StripWolf.Server.Client.Logic;

/// <summary>Book numbers as short text: numbers that follow each other become one range ("3, 7–12, 20")</summary>
public static class NumberRanges
{
    /// <summary>The ranges in the order of the numbers; two neighbours stay two numbers ("7", "8")</summary>
    public static List<string> Parts(IEnumerable<int> numbers) => Parts(numbers.Select(number => number.ToString(CultureInfo.InvariantCulture)));

    /// <summary>As <see cref="Parts(IEnumerable{int})"/>, for numbers as a catalogue writes them: one that is not whole ("1.MU", "½") stands alone</summary>
    public static List<string> Parts(IEnumerable<string> numbers)
    {
        var parts = new List<string>();
        var run = new List<int>();
        foreach (var text in numbers)
        {
            var whole = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number);
            if (run.Count > 0 && !(whole && number == run[^1] + 1))
            {
                Close(parts, run);
            }
            if (whole)
            {
                run.Add(number);
            }
            else
            {
                parts.Add(text);
            }
        }
        Close(parts, run);
        return parts;
    }

    private static void Close(List<string> parts, List<int> run)
    {
        if (run.Count > 2)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{run[0]}–{run[^1]}"));
        }
        else
        {
            parts.AddRange(run.Select(number => number.ToString(CultureInfo.InvariantCulture)));
        }
        run.Clear();
    }
}
