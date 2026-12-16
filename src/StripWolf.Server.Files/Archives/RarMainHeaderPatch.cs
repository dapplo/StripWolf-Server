using System.Buffers.Binary;
using System.IO.Hashing;

namespace StripWolf.Server.Files.Archives;

/// <summary>
/// Old RAR 4 archives with an archive comment stored inside the main header (flag <c>MHD_COMMENT</c>, written by RAR 2.x) check
/// the main header's CRC over its first 13 bytes only, as unrar does. SharpCompress checks the whole header and refuses such
/// archives with "rar header crc mismatch" although they are fine. <see cref="Open"/> hands SharpCompress a view of the file in
/// which that one CRC field holds the whole header's CRC; every other byte is the file's.
/// </summary>
internal static class RarMainHeaderPatch
{
    private const int SignatureLength = 7;
    private const int CommentFlag = 0x0002;
    private const int MainHeaderType = 0x73;
    /// <summary>CRC, type, flags, size, reserved 2 + 4 bytes: what unrar checksums of such a main header</summary>
    private const int ShortMainHeader = 13;

    /// <summary><paramref name="file"/> itself, or a read-only view of it with the main header CRC replaced</summary>
    public static Stream Open(FileStream file)
    {
        Span<byte> start = stackalloc byte[SignatureLength + ShortMainHeader];
        file.Position = 0;
        if (file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) < start.Length
            || !start[..SignatureLength].SequenceEqual((ReadOnlySpan<byte>)[0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00]))
        {
            file.Position = 0;
            return file;
        }
        var header = start[SignatureLength..];
        var stored = BinaryPrimitives.ReadUInt16LittleEndian(header);
        var flags = BinaryPrimitives.ReadUInt16LittleEndian(header[3..]);
        var size = BinaryPrimitives.ReadUInt16LittleEndian(header[5..]);
        file.Position = 0;
        if (header[2] != MainHeaderType || (flags & CommentFlag) == 0 || size <= ShortMainHeader
            || (ushort)Crc32.HashToUInt32(header[2..ShortMainHeader]) != stored || SignatureLength + size > file.Length)
        {
            return file;
        }
        var whole = new byte[size];
        file.Position = SignatureLength;
        file.ReadExactly(whole);
        file.Position = 0;
        var full = (ushort)Crc32.HashToUInt32(whole.AsSpan(2));
        if (full == stored)
        {
            return file;
        }
        var patch = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(patch, full);
        return new PatchedStream(file, SignatureLength, patch);
    }

    /// <summary>A read-only, seekable view of a stream with a few bytes at one offset replaced</summary>
    private sealed class PatchedStream(Stream inner, long patchOffset, byte[] patch) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var position = inner.Position;
            var read = inner.Read(buffer);
            Apply(buffer[..read], position);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var position = inner.Position;
            var read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Apply(buffer.Span[..read], position);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int ReadByte()
        {
            Span<byte> one = stackalloc byte[1];
            return Read(one) == 1 ? one[0] : -1;
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>The file is owned by the archive, which disposes it</summary>
        protected override void Dispose(bool disposing)
        {
        }

        private void Apply(Span<byte> read, long position)
        {
            for (var i = 0; i < patch.Length; i++)
            {
                var at = patchOffset + i - position;
                if (at >= 0 && at < read.Length)
                {
                    read[(int)at] = patch[i];
                }
            }
        }
    }
}
