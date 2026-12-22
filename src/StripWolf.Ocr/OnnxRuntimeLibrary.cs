using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace StripWolf.Ocr;

/// <summary>
/// ONNX Runtime's native library, which this package does not contain: an application ships it (the package
/// Microsoft.ML.OnnxRuntime, as StripWolf Server does) or, like the StripWolf app, downloads it and names the file here
/// </summary>
public static class OnnxRuntimeLibrary
{
    private static readonly Lock Gate = new();
    private static string? _path;

    /// <summary>
    /// Loads the native library from <paramref name="path"/> instead of the application's own folder. To be called before the first
    /// <see cref="PageTextReader"/>; a process keeps the first library it loaded, so another path later is refused.
    /// </summary>
    /// <exception cref="InvalidOperationException">Another library was named before.</exception>
    public static void UseFile(string path)
    {
        lock (Gate)
        {
            if (_path is not null)
            {
                if (_path != path)
                {
                    throw new InvalidOperationException("ONNX Runtime was already taken from " + _path);
                }
                return;
            }
            NativeLibrary.SetDllImportResolver(typeof(SessionOptions).Assembly, static (name, _, _) =>
                name.Contains("onnxruntime", StringComparison.OrdinalIgnoreCase) && _path is { } file ? NativeLibrary.Load(file) : IntPtr.Zero);
            _path = path;
        }
    }

    /// <summary>Why ONNX Runtime does not run here (not there, or not made for this system), null when it does</summary>
    public static string? Problem()
    {
        try
        {
            // loads the native library and its dependencies
            using var probe = new SessionOptions();
            return null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or TypeInitializationException)
        {
            return (exception.InnerException ?? exception).Message;
        }
    }
}
