using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Native = StripWolf.Server.Files.Pdf.PdfiumNative;

namespace StripWolf.Server.Files.Pdf;

/// <summary>How the samples of a picture of the four printing inks are meant</summary>
internal enum InkSamples
{
    /// <summary>The dictionary asks for more than the picture alone gives (a mask, another <c>/Decode</c> array, ...), or was not found</summary>
    Unknown,

    /// <summary>0: no ink (no <c>/Decode</c>, or the default one)</summary>
    Plain,

    /// <summary>255: no ink (<c>/Decode [1 0 1 0 1 0 1 0]</c>, as Photoshop writes)</summary>
    Inverted,
}

/// <summary>
/// The dictionary of an image, which says how its samples are meant and whether it has a mask. PDFium's API does not tell, but it copies
/// the page into a document of its own and writes that (without drawing or decoding anything: a few milliseconds), with the image's
/// dictionary just before its data. Only for the PDFium thread.
/// </summary>
internal static class PdfImageDictionary
{
    /// <summary>What a page has besides the data of its images: fonts, drawings, colour profiles</summary>
    private const int MaxOtherBytes = 32 * 1024 * 1024;

    /// <summary>
    /// The page <paramref name="pageIndex"/> of <paramref name="document"/> as a PDF of its own; null when it cannot be written or takes
    /// more than <paramref name="imageBytes"/> and 32 MB
    /// </summary>
    public static unsafe (NativeBuffer Memory, int Length)? WritePage(IntPtr document, int pageIndex, long imageBytes)
    {
        if (imageBytes > int.MaxValue - MaxOtherBytes)
        {
            return null;
        }
        var copy = Native.CreateDocument();
        if (copy == IntPtr.Zero)
        {
            return null;
        }
        var memory = new NativeBuffer((int)imageBytes + MaxOtherBytes);
        try
        {
            var file = new Native.FileWrite { Version = 1, WriteBlock = &WriteBlock, Memory = memory.Pointer, Capacity = memory.Length };
            if (Native.ImportPages(copy, document, &pageIndex, new CULong(1), 0) != 0 && Native.SaveCopy(copy, &file, default) != 0)
            {
                return (memory, (int)file.Length);
            }
        }
        finally
        {
            Native.CloseDocument(copy);
        }
        ((IDisposable)memory).Dispose();
        return null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int WriteBlock(Native.FileWrite* file, void* data, CULong size)
    {
        var length = (long)size.Value;
        if (length > file->Capacity - file->Length)
        {
            return 0;
        }
        Buffer.MemoryCopy(data, file->Memory + file->Length, file->Capacity - file->Length, length);
        file->Length += length;
        return 1;
    }

    /// <summary>What the dictionary of the image with this <paramref name="data"/> says in <paramref name="pdf"/>, a page from <see cref="WritePage"/></summary>
    public static InkSamples Samples(ReadOnlySpan<byte> pdf, ReadOnlySpan<byte> data)
    {
        var start = data[..Math.Min(data.Length, 256)];
        for (var from = 0; pdf[from..].IndexOf(start) is >= 0 and var found; from += found + 1)
        {
            var position = from + found;
            if (!pdf[position..].StartsWith(data))
            {
                continue;
            }
            var before = pdf[Math.Max(0, position - 4096)..position];
            var dictionary = before.LastIndexOf(" obj"u8);
            return dictionary < 0 ? InkSamples.Unknown : Samples(Encoding.Latin1.GetString(before[dictionary..]));
        }
        return InkSamples.Unknown;
    }

    /// <summary>What an image dictionary says (as PDFium writes it: no comments, names without escapes)</summary>
    internal static InkSamples Samples(string dictionary)
    {
        // a mask, or a parameter that changes what the JPEG's components mean
        if (!dictionary.Contains("/Image", StringComparison.Ordinal) || dictionary.Contains("Mask", StringComparison.Ordinal)
            || dictionary.Contains("/ColorTransform", StringComparison.Ordinal))
        {
            return InkSamples.Unknown;
        }
        var samples = InkSamples.Plain;
        const string key = "/Decode";
        for (var at = dictionary.IndexOf(key, StringComparison.Ordinal); at >= 0; at = dictionary.IndexOf(key, at + 1, StringComparison.Ordinal))
        {
            var value = dictionary.AsSpan(at + key.Length);
            if (value.StartsWith("Parms", StringComparison.Ordinal))
            {
                continue;
            }
            value = value.TrimStart();
            var end = value.IndexOf(']');
            if (end < 0 || value[0] != '[')
            {
                return InkSamples.Unknown;
            }
            samples = Range(value[1..end]);
        }
        return samples;
    }

    private static InkSamples Range(ReadOnlySpan<char> numbers)
    {
        var values = numbers.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (values.Length != 8)
        {
            return InkSamples.Unknown;
        }
        bool plain = true, inverted = true;
        for (var i = 0; i < values.Length; i++)
        {
            if (!double.TryParse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                return InkSamples.Unknown;
            }
            plain &= value == i % 2;
            inverted &= value == 1 - (i % 2);
        }
        return plain ? InkSamples.Plain : inverted ? InkSamples.Inverted : InkSamples.Unknown;
    }
}
