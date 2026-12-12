using System.Text;
using StripWolf.Server.Domain.Formats;
using StripWolf.Server.Application.ComicFiles;
using StripWolf.Server.Files.Formats;
using StripWolf.Server.Domain.Naming;
using StripWolf.Server.Domain.Artwork;
using StripWolf.Server.Application.IO;
using StripWolf.Server.Files.Library;

namespace StripWolf.Server.Tests.Core;

/// <summary>Untrusted upload names: every result must be one safe path component</summary>
public class FileNameSanitizerTests
{
    public static TheoryData<string?, string> Hostile => new()
    {
        { "../../etc/passwd", "passwd" },
        { "..\\..\\x", "x" },
        { "/etc/shadow", "shadow" },
        { "C:\\Windows\\System32\\cmd.exe", "cmd.exe" },
        { "\\\\server\\share\\file", "file" },
        { "series/", "series" },
        { "a\0b", "ab" },
        { "tab\there", "tab here" },
        { "line\r\nbreak", "line break" },
        { "bell\u0007\u001B[31m", "bell[31m" },
        { "CON", "_CON" },
        { "con.txt", "_con.txt" },
        { "Aux", "_Aux" },
        { "nul .cbz", "_nul .cbz" },
        { "COM1", "_COM1" },
        { "lpt9.x", "_lpt9.x" },
        { "COM¹", "_COM¹" },
        { "CONIN$", "_CONIN$" },
        { "CONSOLE", "CONSOLE" },
        { "name...", "name" },
        { "name. . ", "name" },
        { "...hidden", "hidden" },
        { ".bashrc", "bashrc" },
        { " leading", "leading" },
        { "evil\u202Egpj.exe", "evilgpj.exe" },
        { "\u2066isolate\u2069", "isolate" },
        { "zero\u200Bwidth\u200D", "zerowidth" },
        { "\uFEFFbom", "bom" },
        { "a<b>c:d\"e|f?g*h", "a_b_c_d_e_f_g_h" },
        { "Spaces   collapse  ", "Spaces collapse" },
        { "\u00A0nbsp\u2003em\u2028sep", "nbsp em sep" },
        { "\uD800lonely", "lonely" },
        { "lonely\uDC00", "lonely" },
        { "\uE000private", "private" },
        { "Ame\u0301lie", "Amélie" },
        { "A\u0308\u0301rger", "Ä\u0301rger" },
        { "\u03A9\u0301mega", "\u038Fmega" },
        { "Valid Name (2024) #1 – Ärger & Co.", "Valid Name (2024) #1 – Ärger & Co" },
        { "日本語のタイトル", "日本語のタイトル" },
    };

    [Theory]
    [MemberData(nameof(Hostile))]
    public void Hostile_names_become_one_safe_component(string? input, string expected)
    {
        var result = FileNameSanitizer.Sanitize(input, "fallback");
        Assert.Equal(expected, result);
        AssertSafe(result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("....")]
    [InlineData("/")]
    [InlineData("../..")]
    [InlineData("\\..\\")]
    [InlineData("\u202E\u200B\0")]
    [InlineData(". . .")]
    public void Nothing_usable_gives_the_fallback(string? input)
    {
        Assert.Equal("fallback", FileNameSanitizer.Sanitize(input, "fallback"));
    }

    [Fact]
    public void Long_names_are_cut_by_characters_and_bytes()
    {
        var longAscii = FileNameSanitizer.Sanitize(new string('a', 500), "x");
        Assert.Equal(FileNameSanitizer.MaxLength, longAscii.Length);

        // 4-byte characters: the byte limit applies first, and no surrogate pair is split
        var emoji = FileNameSanitizer.Sanitize(string.Concat(Enumerable.Repeat("😀", 100)), "x");
        Assert.True(Encoding.UTF8.GetByteCount(emoji) <= FileNameSanitizer.MaxUtf8Bytes);
        Assert.Equal(FileNameSanitizer.MaxUtf8Bytes / 4, emoji.EnumerateRunes().Count());
        AssertSafe(emoji);

        // A cut that ends on a dot or space is trimmed again
        var dotted = FileNameSanitizer.Sanitize(new string('b', 149) + ".     tail", "x");
        Assert.Equal(new string('b', 149), dotted);

        // A whole path of 10 000 characters is fine
        Assert.Equal("end", FileNameSanitizer.Sanitize(string.Concat(Enumerable.Repeat("../", 3333)) + "end", "x"));
    }

    [Fact]
    public void Composed_and_decomposed_forms_collide()
    {
        Assert.Equal(FileNameSanitizer.Sanitize("Caf\u00E9", "x"), FileNameSanitizer.Sanitize("Cafe\u0301", "x"));
        Assert.Equal(FileNameSanitizer.Sanitize("\u00C5ngstr\u00F6m", "x"), FileNameSanitizer.Sanitize("A\u030Angstro\u0308m", "x"));
        Assert.Equal(FileNameSanitizer.Sanitize("\u1EC7", "x"), FileNameSanitizer.Sanitize("e\u0323\u0302", "x"));
    }

    [Theory]
    [InlineData("Alpha 003.cbz", "Alpha 003")]
    [InlineData("x.CBZ.cbr", "x")]
    [InlineData("Vol. 1", "Vol. 1")]
    [InlineData("comic.jpg", "comic.jpg")]
    [InlineData("evil.cbz/../../x.cbz", "x")]
    [InlineData("aux.cbz", "_aux")]
    [InlineData(".cbz", "Book")]
    [InlineData("...cbz", "Book")]
    [InlineData("", "Book")]
    public void Book_base_names_drop_the_client_extension(string input, string expected)
    {
        Assert.Equal(expected, FileNameSanitizer.BookBaseName(input, "Book"));
    }

    [Fact]
    public void Extensions_come_from_the_detected_format()
    {
        Assert.Equal(".cbz", FileNameSanitizer.ExtensionOf(BookFormat.Cbz));
        Assert.Equal(".cbr", FileNameSanitizer.ExtensionOf(BookFormat.Cbr));
        Assert.Equal(".cb7", FileNameSanitizer.ExtensionOf(BookFormat.Cb7));
        Assert.Equal(".cbt", FileNameSanitizer.ExtensionOf(BookFormat.Cbt));
        Assert.Equal(".pdf", FileNameSanitizer.ExtensionOf(BookFormat.Pdf));
        Assert.Equal(".epub", FileNameSanitizer.ExtensionOf(BookFormat.Epub));
    }

    private static void AssertSafe(string name)
    {
        Assert.NotEmpty(name);
        Assert.NotEqual(".", name);
        Assert.NotEqual("..", name);
        Assert.DoesNotContain('/', name);
        Assert.DoesNotContain('\\', name);
        Assert.DoesNotContain('\0', name);
        Assert.False(name.StartsWith('.') || name.EndsWith('.') || name.StartsWith(' ') || name.EndsWith(' '));
        Assert.All(name.EnumerateRunes(), rune => Assert.False(Rune.GetUnicodeCategory(rune) is System.Globalization.UnicodeCategory.Control
            or System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Surrogate));
        Assert.True(name.Length <= FileNameSanitizer.MaxLength);
        Assert.True(Encoding.UTF8.GetByteCount(name) <= FileNameSanitizer.MaxUtf8Bytes);
    }
}
