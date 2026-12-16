using StripWolf.Formats.Naming;
using StripWolf.Server.Domain.Formats;

namespace StripWolf.Server.Domain.Naming;

/// <summary>
/// The server's file names: <see cref="SafeFileNames"/> (shared with the app) plus the book extensions it stores.
/// </summary>
public static class FileNameSanitizer
{
    /// <inheritdoc cref="SafeFileNames.MaxLength"/>
    public const int MaxLength = SafeFileNames.MaxLength;

    /// <inheritdoc cref="SafeFileNames.MaxUtf8Bytes"/>
    public const int MaxUtf8Bytes = SafeFileNames.MaxUtf8Bytes;

    /// <inheritdoc cref="SafeFileNames.Sanitize"/>
    public static string Sanitize(string? name, string fallback, int maxLength = MaxLength) => SafeFileNames.Sanitize(name, fallback, maxLength);

    /// <summary>
    /// The base name of an uploaded book file: the final path component without a book extension (<c>.cbz</c>, <c>.pdf</c>, ...),
    /// sanitized. The real extension is added by the server from the detected content.
    /// </summary>
    public static string BookBaseName(string? fileName, string fallback)
    {
        var name = SafeFileNames.FinalComponent(fileName ?? "");
        while (BookFormats.IsBookFile(name))
        {
            name = name[..^Path.GetExtension(name).Length];
        }
        return Sanitize(name, fallback);
    }

    /// <summary>The file extension (with the dot) stored for a detected format</summary>
    public static string ExtensionOf(BookFormat format) => format switch
    {
        BookFormat.Cbz => ".cbz",
        BookFormat.Cbr => ".cbr",
        BookFormat.Cb7 => ".cb7",
        BookFormat.Cbt => ".cbt",
        BookFormat.Pdf => ".pdf",
        BookFormat.Epub => ".epub",
        BookFormat.Acbf => ".acbf",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
}
