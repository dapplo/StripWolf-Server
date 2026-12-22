using System.Buffers.Binary;
using System.Text;

namespace StripWolf.Server.Files.Archives;

/// <summary>
/// The name of the file a stored CBZ was made from, kept in the CBZ's ZIP comment (<c>StripWolf-Original: Saga 1.pdf</c>). The CBZ's
/// own name does not say it (<c>Saga 1.cbz</c> can come from <c>Saga 1.pdf</c> or <c>Saga 1.epub</c>). Only the end of the file is
/// read or written.
/// </summary>
public static class CbzOriginalMark
{
    private const string Prefix = "StripWolf-Original: ";
    private const uint EndSignature = 0x06054b50;
    private const int EndSize = 22;
    private const int CommentLengthOffset = 20;

    /// <summary>Longest comment that is looked at: a file name is at most 255 characters on every file system the server runs on</summary>
    private const int MaxCommentBytes = 2048;

    /// <summary>
    /// Writes the mark into a CBZ this server made, in place of the comment it has. The text goes in before its length, so a CBZ
    /// without a comment stays readable when the server is killed in between; readers that have it open are not disturbed.
    /// </summary>
    /// <exception cref="InvalidDataException">The file does not end like a ZIP</exception>
    public static void Write(string path, string originalName)
    {
        var comment = Encoding.UTF8.GetBytes(Prefix + originalName);
        if (comment.Length > MaxCommentBytes)
        {
            throw new InvalidDataException("The name of the original is too long");
        }
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        var (end, _) = FindEnd(file) ?? throw new InvalidDataException("The CBZ has no end record");
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)comment.Length);
        file.Position = end + EndSize;
        file.Write(comment);
        file.SetLength(end + EndSize + comment.Length);
        file.Flush(flushToDisk: true);
        file.Position = end + CommentLengthOffset;
        file.Write(length);
        file.Flush(flushToDisk: true);
    }

    /// <summary>The name of the original, null when the file carries no mark (made by an older version, or not a ZIP)</summary>
    public static string? Read(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        if (FindEnd(file) is not { } end)
        {
            return null;
        }
        var comment = Encoding.UTF8.GetString(end.Comment);
        return comment.StartsWith(Prefix, StringComparison.Ordinal) && comment.Length > Prefix.Length ? comment[Prefix.Length..] : null;
    }

    /// <summary>Where the ZIP's end record starts and its comment: the last signature whose comment reaches exactly to the end of the file</summary>
    private static (long Position, byte[] Comment)? FindEnd(FileStream file)
    {
        var length = file.Length;
        var tail = new byte[(int)Math.Min(length, EndSize + MaxCommentBytes)];
        file.Position = length - tail.Length;
        file.ReadExactly(tail);
        for (var i = tail.Length - EndSize; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == EndSignature
                && i + EndSize + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + CommentLengthOffset)) == tail.Length)
            {
                return (length - tail.Length + i, tail[(i + EndSize)..]);
            }
        }
        return null;
    }
}
