namespace StripWolf.Server.Application.Imaging;

/// <summary>
/// The size of a page in a smaller copy with less resolution (docs/architecture.md, "Smaller copies"): as high as an ordinary good
/// scan. A long strip (webtoon) keeps the width it is read at.
/// </summary>
public static class SmallerPageSize
{
    /// <summary>Ordinary scans are 2700 to 3100 pixels high</summary>
    private const int Height = 3072;

    /// <summary>A page never gets narrower than this</summary>
    private const int MinWidth = 1920;

    /// <summary>A page that would keep more than this share of its width is left as it is: scaling would cost sharpness for little</summary>
    private const double MaxScale = 0.72;

    /// <summary>The smaller size of a page, null when it is not far larger than needed</summary>
    public static (int Width, int Height)? Of(int width, int height)
    {
        if (width < 1 || height < 1)
        {
            return null;
        }
        var scale = Math.Max((double)Height / height, (double)MinWidth / width);
        return scale <= MaxScale ? ((int)Math.Round(width * scale), (int)Math.Round(height * scale)) : null;
    }
}
