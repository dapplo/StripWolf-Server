using System.Runtime.InteropServices;

namespace StripWolf.Helpers;

/// <summary>Tells Windows that the computer is in use, so it does not go to sleep in the middle of the work (the screen may turn off)</summary>
public static partial class KeepAwake
{
    private const uint SystemRequired = 1;

    public static void Now()
    {
        if (OperatingSystem.IsWindows())
        {
            // without ES_CONTINUOUS: starts the idle time over, once, whatever thread it is called on
            _ = SetThreadExecutionState(SystemRequired);
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint flags);
}
