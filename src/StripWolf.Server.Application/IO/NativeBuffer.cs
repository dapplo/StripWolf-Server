using System.Buffers;
using System.Runtime.InteropServices;

namespace StripWolf.Server.Application.IO;

/// <summary>
/// A block of native memory (not on the GC heap) with a <see cref="Memory{T}"/> view, for a rendered PDF page or a JPEG copied out
/// of PDFium: a page's 10 MB bitmap would otherwise be a new pinned array per page, and every such allocation can start a full
/// collection. Freed on <see cref="IDisposable.Dispose"/> only: there is no finalizer (it could free the memory while a span over it
/// is still in use, CA2015), so every owner must dispose it. Do not use the memory after disposal. No memory pressure is reported to the GC on purpose: the owner frees it right after use, and reported pressure
/// would start the full collections this type avoids.
/// </summary>
public sealed unsafe class NativeBuffer : MemoryManager<byte>
{
    private byte* _pointer;
    private readonly int _length;

    /// <summary>Allocates <paramref name="length"/> uninitialized bytes.</summary>
    public NativeBuffer(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        _pointer = (byte*)NativeMemory.Alloc((nuint)length);
        _length = length;
    }

    /// <summary>The size in bytes.</summary>
    public int Length => _length;

    /// <summary>The start of the memory (valid until disposed).</summary>
    public byte* Pointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_pointer == null, this);
            return _pointer;
        }
    }

    /// <summary>Reads the first <paramref name="length"/> bytes in place (valid until this buffer is disposed)</summary>
    public Stream OpenRead(int length)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)length, (uint)_length, nameof(length));
        return new UnmanagedMemoryStream(Pointer, length);
    }

    /// <inheritdoc />
    public override Span<byte> GetSpan()
    {
        ObjectDisposedException.ThrowIf(_pointer == null, this);
        return new Span<byte>(_pointer, _length);
    }

    /// <inheritdoc />
    public override MemoryHandle Pin(int elementIndex = 0)
    {
        ObjectDisposedException.ThrowIf(_pointer == null, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)elementIndex, (uint)_length, nameof(elementIndex));
        return new MemoryHandle(_pointer + elementIndex);
    }

    /// <inheritdoc />
    public override void Unpin()
    {
        // native memory never moves
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (_pointer != null)
        {
            NativeMemory.Free(_pointer);
            _pointer = null;
        }
    }
}
