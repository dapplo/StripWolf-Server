using System.Globalization;
using System.Text;
using StripWolf.Formats.Naming;
using StripWolf.Server.Domain.Formats;

namespace StripWolf.Server.Domain.Naming;

/// <summary>
/// Turns an untrusted name (an uploaded file's name, a series folder typed by a user) into one safe path component for any common
/// file system: only the final path component is kept; it is composed (NFC for Latin, Greek and Cyrillic, see
/// <see cref="UnicodeComposition"/>); control, format (bidi overrides, zero-width), private-use, unassigned and broken surrogate
/// characters are removed; Windows-invalid characters become <c>_</c>; whitespace is collapsed; leading dots and trailing dots and
/// spaces are removed; Windows device names get a <c>_</c> prefix; the result is at most <see cref="MaxLength"/> characters and
/// <see cref="MaxUtf8Bytes"/> UTF-8 bytes. An empty result becomes the fallback. The result never contains a path separator and is
/// never <c>.</c> or <c>..</c>, but callers must still check the final path (<see cref="PathSafety"/>) before writing.
/// </summary>
public static class FileNameSanitizer
{
    /// <summary>Default maximum length in UTF-16 characters</summary>
    public const int MaxLength = 150;

    /// <summary>Maximum length in UTF-8 bytes (file systems limit names to 255 bytes; an extension still fits)</summary>
    public const int MaxUtf8Bytes = 200;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$", "CLOCK$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    /// <summary>Characters Windows (and SMB shares of a NAS) do not allow in names</summary>
    private const string Invalid = "<>:\"|?*";

    /// <summary>Sanitizes one name; <paramref name="fallback"/> (itself trusted) is returned when nothing usable is left</summary>
    public static string Sanitize(string? name, string fallback, int maxLength = MaxLength)
    {
        if (string.IsNullOrEmpty(name))
        {
            return fallback;
        }
        if (name.Length > 4096)
        {
            name = name[^4096..];
        }

        var text = UnicodeComposition.Compose(FinalComponent(name));
        var builder = new StringBuilder(text.Length);
        var space = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            {
                space = builder.Length > 0;
                continue;
            }
            if (rune == Rune.ReplacementChar || Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                    or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned)
            {
                continue;
            }
            if (space)
            {
                builder.Append(' ');
                space = false;
            }
            if (rune.IsAscii && Invalid.Contains((char)rune.Value, StringComparison.Ordinal))
            {
                builder.Append('_');
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }

        var result = Trim(builder.ToString());
        result = Truncate(result, Math.Clamp(maxLength, 1, MaxLength));
        result = Trim(result);
        if (result.Length == 0)
        {
            return fallback;
        }
        var stem = result.Split('.')[0].TrimEnd(' ');
        if (ReservedNames.Contains(stem))
        {
            result = Truncate("_" + result, Math.Clamp(maxLength, 1, MaxLength));
        }
        return result;
    }

    /// <summary>
    /// The base name of an uploaded book file: the final path component without a book extension (<c>.cbz</c>, <c>.pdf</c>, ...),
    /// sanitized. The real extension is added by the server from the detected content.
    /// </summary>
    public static string BookBaseName(string? fileName, string fallback)
    {
        var name = FinalComponent(fileName ?? "");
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

    private static string FinalComponent(string name)
    {
        var parts = name.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            if (parts[i].Trim().Length > 0)
            {
                return parts[i];
            }
        }
        return "";
    }

    private static string Trim(string text) => text.TrimStart('.', ' ').TrimEnd('.', ' ');

    /// <summary>Cuts at a rune boundary to at most <paramref name="maxLength"/> UTF-16 characters and <see cref="MaxUtf8Bytes"/> bytes</summary>
    private static string Truncate(string text, int maxLength)
    {
        if (text.Length <= maxLength && Encoding.UTF8.GetByteCount(text) <= MaxUtf8Bytes)
        {
            return text;
        }
        var builder = new StringBuilder();
        var bytes = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (builder.Length + rune.Utf16SequenceLength > maxLength || bytes + rune.Utf8SequenceLength > MaxUtf8Bytes)
            {
                break;
            }
            builder.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }
        return builder.ToString();
    }
}
