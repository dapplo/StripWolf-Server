using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using StripWolf.Server.Application.Updates;

namespace StripWolf.Server.Updates;

/// <summary>
/// The last step of a self-update (docs/install.md, "Updating"), run by <c>Program</c> once the server has stopped (the database is
/// closed, background work saved, the listening sockets free): swaps the unpacked new version in and starts it.
/// <para>
/// The swap moves each top-level entry of the running installation that the new version brings into <c>.update/previous</c> and the
/// new one into its place: renames on one disk, allowed for a running executable and its loaded libraries on every platform (Windows
/// refuses to overwrite or delete them, not to rename them). Whole folders (<c>wwwroot</c>, <c>ocr</c>) are swapped as one, so no file
/// of the old version stays behind. <c>appsettings.json</c> is kept when there is one (your settings), as is everything the new
/// version does not bring (<c>data/</c>). When a step fails, every step before it is undone and the old version starts again.
/// </para>
/// <para>
/// Linux and macOS start the new version in the same process (<c>execv</c>): same process id, same terminal, same arguments and
/// environment, so systemd, launchd or a terminal keep it without knowing about the update. Windows has no such call: the new version
/// is started as a new process in the same console, then this one exits. With <c>StripWolf:Update:Relaunch=false</c> the server exits
/// with <see cref="ExitCodeForServiceManager"/> instead and the service manager (NSSM) starts the new version.
/// </para>
/// </summary>
public static partial class SelfUpdate
{
    /// <summary>The exit code after an update when the service manager starts the new version (EX_TEMPFAIL: "try again")</summary>
    public const int ExitCodeForServiceManager = 75;

    /// <summary>Entries of the new version never swapped in: the settings someone may have changed, and the data folder</summary>
    private static readonly string[] Kept = ["appsettings.json"];

    /// <summary>Swaps <paramref name="update"/> in and starts it; returns the exit code of this process when it does not exec</summary>
    public static int ApplyAndRestart(StagedUpdate update, string[] args, bool relaunch)
    {
        var outcome = Apply(update, DateTimeOffset.UtcNow);
        Console.WriteLine(outcome.Error is null
            ? $"StripWolf Server {outcome.ToVersion} is installed (was {outcome.FromVersion}): starting it"
            : $"Updating to StripWolf Server {outcome.ToVersion} failed, {outcome.FromVersion} starts again: {outcome.Error}");
        if (!relaunch)
        {
            return ExitCodeForServiceManager;
        }
        var executable = Environment.ProcessPath!;
        try
        {
            Relaunch(executable, args);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Starting {executable} failed: {exception.Message}; start it again by hand");
            return ExitCodeForServiceManager;
        }
        return 0;
    }

    /// <summary>Swaps the files (or puts the old ones back when a step fails) and notes the outcome in <c>.update/last-update.txt</c></summary>
    public static UpdateOutcome Apply(StagedUpdate update, DateTimeOffset now) => Apply(update, now, null);

    /// <summary><see cref="Apply(StagedUpdate, DateTimeOffset)"/>; <paramref name="beforeMove"/> sees every rename first (tests make one fail)</summary>
    internal static UpdateOutcome Apply(StagedUpdate update, DateTimeOffset now, Action<string, string>? beforeMove)
    {
        var work = Path.Combine(update.InstallFolder, StandaloneInstallation.WorkFolderName);
        var previous = Path.Combine(work, StandaloneInstallation.PreviousFolderName);
        // what was done, to undo it in reverse order: (from, to) renames
        var done = new List<(string From, string To)>();
        string? error = null;
        try
        {
            if (Directory.Exists(previous))
            {
                Directory.Delete(previous, recursive: true);
            }
            Directory.CreateDirectory(previous);
            foreach (var entry in Directory.GetFileSystemEntries(update.Folder).Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileName(entry);
                var target = Path.Combine(update.InstallFolder, name);
                if (name is StandaloneInstallation.WorkFolderName or "data" || Kept.Contains(name, StringComparer.OrdinalIgnoreCase) && File.Exists(target))
                {
                    continue;
                }
                if (File.Exists(target) || Directory.Exists(target))
                {
                    var aside = Path.Combine(previous, name);
                    beforeMove?.Invoke(target, aside);
                    Move(target, aside);
                    done.Add((target, aside));
                }
                beforeMove?.Invoke(entry, target);
                Move(entry, target);
                done.Add((entry, target));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = exception.Message;
            for (var i = done.Count - 1; i >= 0; i--)
            {
                try
                {
                    Move(done[i].To, done[i].From);
                }
                catch (Exception undo) when (undo is IOException or UnauthorizedAccessException)
                {
                    error += $"; putting {done[i].From} back failed too: {undo.Message}";
                }
            }
        }
        var outcome = new UpdateOutcome(update.FromVersion, update.ToVersion, now, error);
        try
        {
            File.WriteAllLines(Path.Combine(work, StandaloneInstallation.ResultFileName),
            [
                "from=" + outcome.FromVersion,
                "to=" + outcome.ToVersion,
                "at=" + now.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                "error=" + (error ?? "").ReplaceLineEndings(" "),
            ]);
            if (error is null)
            {
                // the unpacked folder is empty now
                Directory.Delete(Path.GetDirectoryName(update.Folder)!, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // only the note on the Server page is missing; the next start cleans the folder up
        }
        return outcome;
    }

    private static void Move(string from, string to)
    {
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to);
        }
    }

    /// <summary>Starts <paramref name="executable"/> with <paramref name="args"/>: in this process on Linux and macOS, as a new one on Windows</summary>
    private static void Relaunch(string executable, string[] args)
    {
        Console.Out.Flush();
        Console.Error.Flush();
        if (OperatingSystem.IsWindows())
        {
            using var process = Process.Start(new ProcessStartInfo(executable, args)
            {
                UseShellExecute = false,
                WorkingDirectory = Environment.CurrentDirectory,
            });
            return;
        }
        Exec(executable, args);
    }

    // execv replaces this process with the new version and returns only when it fails
    private static void Exec(string executable, string[] args)
    {
        string[] arguments = [executable, .. args];
        var pointers = new nint[arguments.Length + 1];
        try
        {
            for (var i = 0; i < arguments.Length; i++)
            {
                pointers[i] = Marshal.StringToCoTaskMemUTF8(arguments[i]);
            }
            var path = Marshal.StringToCoTaskMemUTF8(executable);
            try
            {
                unsafe
                {
                    fixed (nint* argv = pointers)
                    {
                        _ = OperatingSystem.IsMacOS() ? ExecvMac(path, argv) : ExecvLinux(path, argv);
                    }
                }
                throw new IOException($"execv failed (errno {Marshal.GetLastPInvokeError()})");
            }
            finally
            {
                Marshal.FreeCoTaskMem(path);
            }
        }
        finally
        {
            foreach (var pointer in pointers)
            {
                if (pointer != 0)
                {
                    Marshal.FreeCoTaskMem(pointer);
                }
            }
        }
    }

    [LibraryImport("libc.so.6", EntryPoint = "execv", SetLastError = true)]
    private static unsafe partial int ExecvLinux(nint path, nint* argv);

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "execv", SetLastError = true)]
    private static unsafe partial int ExecvMac(nint path, nint* argv);
}
