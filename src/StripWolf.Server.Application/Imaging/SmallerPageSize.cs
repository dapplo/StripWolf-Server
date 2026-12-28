namespace StripWolf.Server.Application.Imaging;

/// <summary>
/// The size of a page in a smaller copy with less resolution (docs/architecture.md, "Smaller copies"): as high as an ordinary good
/// scan, or as a 4K screen. A long strip (webtoon) keeps the width it is read at.
/// </summary>
public static class SmallerPageSize
{
    /// <summary>The smaller size of a page, null when it keeps its size</summary>
    public static (int Width, int Height)? Of(int width, int height, SmallerPages pages)
    {
        if (width < 1 || height < 1 || pages == SmallerPages.Same)
        {
            return null;
        }
        // The new height, the width no page gets narrower than, and the share of its width above which a page is left as it is, as
        // scaling would cost sharpness for little. Ordinary scans are 2700 to 3100 pixels high; the smallest pages are made of them too.
        var (newHeight, minWidth, maxScale) = pages == SmallerPages.Reduced ? (3072, 1920, 0.72) : (2160, 1280, 0.85);
        var scale = Math.Max((double)newHeight / height, (double)minWidth / width);
        return scale <= maxScale ? ((int)Math.Round(width * scale), (int)Math.Round(height * scale)) : null;
    }
}
