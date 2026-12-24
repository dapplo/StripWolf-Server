using System.Globalization;

namespace StripWolf.Server.Client.Logic;

/// <summary>What is wrong with a number in a <see cref="NumberEdit"/></summary>
public enum NumberProblem
{
    None,

    /// <summary>Empty, no number, or a fraction where only whole numbers count</summary>
    NotANumber,

    /// <summary>Below the smallest or above the largest number</summary>
    OutOfRange,

    /// <summary>The number that stands for "off" (0): the checkbox does that</summary>
    MeansOff,
}

/// <summary>
/// A number being edited that may be switched off. APIs and the database write "off" as a number (mostly 0); a person sees a checkbox,
/// and the number only while it is ticked. It is shown in a unit people use (<paramref name="factor"/>: GB for bytes, seconds for milliseconds).
/// </summary>
/// <param name="min">The smallest number allowed when it is on, as the API writes it</param>
/// <param name="max">The largest number allowed when it is on, as the API writes it</param>
/// <param name="off">The number that means "off"; null: it cannot be switched off</param>
/// <param name="suggested">The number proposed when it is switched on for the first time</param>
/// <param name="factor">How many of the API's units one shown unit is</param>
public sealed class NumberEdit(long min, long max, long? off = null, long suggested = 0, decimal factor = 1)
{
    private string _saved = "";
    private bool _savedOn;

    /// <summary>Whether there is a checkbox to switch it off</summary>
    public bool Optional => off is not null;

    /// <summary>Switched on (always, when it cannot be switched off)</summary>
    public bool On { get; set; } = off is null;

    /// <summary>The number as typed, in the shown unit; kept while it is switched off, so switching on again brings it back</summary>
    public string Text { get; set; } = "";

    /// <summary>Only whole numbers count</summary>
    public bool Whole => factor == 1;

    /// <summary>The smallest number, in the shown unit</summary>
    public decimal Min => min / factor;

    /// <summary>The largest number, in the shown unit</summary>
    public decimal Max => max / factor;

    /// <summary>Starts over with the saved <paramref name="value"/></summary>
    public void Load(long value)
    {
        On = value != off;
        Text = Show(On ? value : suggested);
        (_saved, _savedOn) = (Text, On);
    }

    /// <summary>Differs from what was loaded (a number typed and then switched off again does not)</summary>
    public bool Changed => On != _savedOn || (On && Text.Trim() != _saved);

    /// <summary>What is wrong with it as it is now; nothing while it is switched off</summary>
    public NumberProblem Problem
    {
        get
        {
            if (!On)
            {
                return NumberProblem.None;
            }
            if (Parse() is not { } number)
            {
                return NumberProblem.NotANumber;
            }
            if (number >= min && number <= max)
            {
                return NumberProblem.None;
            }
            return number == off ? NumberProblem.MeansOff : NumberProblem.OutOfRange;
        }
    }

    /// <summary>The value for the API: the off number while it is switched off; null when the text is no number</summary>
    public long? Value => On ? Parse() : off;

    /// <summary>A number of the API in the shown unit</summary>
    public decimal Shown(long value) => value / factor;

    private string Show(long value) => Shown(value).ToString("0.##", CultureInfo.InvariantCulture);

    private long? Parse()
    {
        if (!decimal.TryParse(Text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var shown))
        {
            return null;
        }
        try
        {
            var number = shown * factor;
            return Whole && decimal.Truncate(number) != number ? null : (long)Math.Round(number);
        }
        catch (OverflowException)
        {
            // far beyond any limit
            return shown < 0 ? long.MinValue : long.MaxValue;
        }
    }
}
