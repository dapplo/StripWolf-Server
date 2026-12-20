using System.IO.Compression;
using System.Text;

namespace StripWolf.Server.Persistence.Repositories;

/// <summary>
/// The lines the OCR read on a page as stored in <c>book_ocr_page.lines</c>: UTF-8, one line each, zlib-compressed (an imprint page
/// of 3 KB of text takes about 1 KB; a library of 60,000 books a few dozen MB)
/// </summary>
internal static class OcrPageLines
{
    /// <summary>The stored form of <paramref name="lines"/> (a line break inside a line becomes a space)</summary>
    public static byte[] Pack(IReadOnlyList<string> lines)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            for (var i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                {
                    zlib.WriteByte((byte)'\n');
                }
                zlib.Write(Encoding.UTF8.GetBytes(lines[i].Replace('\n', ' ').Replace('\r', ' ')));
            }
        }
        return packed.ToArray();
    }

    /// <summary>The lines of a stored page (none for a page without text)</summary>
    public static List<string> Unpack(byte[] stored)
    {
        using var zlib = new ZLibStream(new MemoryStream(stored), CompressionMode.Decompress);
        using var reader = new StreamReader(zlib, Encoding.UTF8);
        var text = reader.ReadToEnd();
        return text.Length == 0 ? [] : [.. text.Split('\n')];
    }
}
