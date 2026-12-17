using StripWolf.Server.Client.Services;
using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Client.Logic;

/// <summary>How the server's background tasks are shown: the navigation dot's title and the list on "Manage libraries"</summary>
public static class BackgroundWorkView
{
    /// <summary>How many waiting tasks the list names before "and N more"</summary>
    public const int WaitingShown = 20;

    /// <summary>
    /// The navigation dot's title: the task types with their counts, the most frequent first ("Background work: Reading barcodes (3),
    /// Online catalogue lookup (2)"); the generic text while the counts are not known
    /// </summary>
    public static string Title(IReadOnlyDictionary<string, int> countByType)
    {
        if (countByType.Count == 0)
        {
            return Text.BackgroundWorkRunning;
        }
        var parts = countByType.Where(pair => pair.Value > 0)
            .OrderByDescending(pair => pair.Value).ThenBy(pair => Text.TaskType(pair.Key), StringComparer.CurrentCultureIgnoreCase)
            .Select(pair => pair.Value == 1 ? Text.TaskType(pair.Key) : $"{Text.TaskType(pair.Key)} ({pair.Value})");
        return Text.BackgroundWorkTitle(string.Join(", ", parts));
    }

    /// <summary>One task as a line: its type and the library it works on ("whole server" for a task of no library)</summary>
    public static (string Type, string Library) Line(BackgroundTaskDto task, IReadOnlyDictionary<string, string> libraryNames) =>
        (Text.TaskType(task.Type), task.LibraryId is null ? Text.BackgroundWorkServer : libraryNames.GetValueOrDefault(task.LibraryId, task.LibraryId));

    /// <summary>
    /// A library's conversions to CBZ (their own queue, beside the tasks): "converting 1, 12 waiting"; null when none waits or runs
    /// </summary>
    public static string? Conversions(LibraryCountsDto counts) => (counts.ConversionsRunning > 0, counts.ConversionsWaiting) switch
    {
        (false, 0) => null,
        (true, 0) => Text.BackgroundWorkConverting,
        (false, var waiting) => Text.BackgroundWorkConversionsWaiting(waiting),
        (true, var waiting) => Text.BackgroundWorkConvertingAndWaiting(waiting),
    };
}
