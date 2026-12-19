namespace StripWolf.Server.Client.Logic;

/// <summary>
/// The reader's "keep the screen on" choices: the screen stays on (Screen Wake Lock API, reader.js) for this many minutes after the last
/// page turn or touch, <see cref="Always"/> as long as a book is open, <see cref="Off"/> never (the device's own timeout applies)
/// </summary>
public static class KeepScreenOn
{
    /// <summary>As long as a book is open in the reader</summary>
    public const int Always = -1;

    /// <summary>The device decides</summary>
    public const int Off = 0;

    /// <summary>Until the user chooses</summary>
    public const int DefaultMinutes = 10;

    /// <summary>The choices offered, in minutes</summary>
    public static IReadOnlyList<int> Choices { get; } = [Off, 5, 10, 15, 30, 60, Always];

    /// <summary>A stored value as one of the <see cref="Choices"/>: anything else becomes the next longer choice</summary>
    public static int Normalized(int minutes) =>
        minutes < Off ? Always : Choices.Where(c => c >= minutes).DefaultIfEmpty(Always).First();
}
