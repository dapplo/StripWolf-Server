using StripWolf.Formats.Identifiers;
using StripWolf.Formats.Images;

namespace StripWolf.Formats.Ocr;

/// <summary>
/// A closer look at a barcode box (docs/ocr.md, "Finding UPCs"): the digits printed under a UPC are a few pixels high, too small for
/// the text detection of the whole page, which sees it at most <see cref="ITextReader.MaxDetectionSide"/> pixels long. Its
/// add-on (five digits above the small bars) is printed larger and is found; around it the page is cut out, enlarged and read again.
/// Thread-safe.
/// </summary>
public static class IssueCodeZoom
{
    /// <summary>The cut-out reaches this many times the add-on's longer side from its centre, every way (the code is left of it, or below when sideways)</summary>
    internal const double Reach = 3.5;

    /// <summary>The add-on's shorter side is enlarged to about this many pixels (the digits under the bars are about half as high)</summary>
    internal const int AddOnHeight = 90;

    /// <summary>The most it is enlarged</summary>
    internal const double MaxScale = 5;

    /// <summary>
    /// The lines of the add-on that has no code read with it: the box of a line that is an add-on by itself, when the lines hold no
    /// code with an add-on; null otherwise
    /// </summary>
    public static TextBox? AddOnWithoutCode(List<TextLine> lines)
    {
        var texts = lines.ConvertAll(line => line.Text);
        if (IssueCodeText.Find(texts)?.AddOn is not null)
        {
            return null;
        }
        return lines.FirstOrDefault(line => IssueCodeText.AddOnOf(line.Text) is not null)?.Box;
    }

    /// <summary>
    /// The part of the page around the add-on, enlarged (bilinear) so that the add-on is about <see cref="AddOnHeight"/> pixels high, its
    /// longer side at most <paramref name="maxSide"/> pixels: a new image
    /// </summary>
    public static LuminanceImage Cut(LuminanceImage page, TextBox addOn, int maxSide)
    {
        var longer = Math.Max(addOn.Width, addOn.Height);
        var shorter = Math.Max(1, Math.Min(addOn.Width, addOn.Height));
        var reach = (int)Math.Ceiling(longer * Reach);
        int centreX = (addOn.Left + addOn.Right) / 2, centreY = (addOn.Top + addOn.Bottom) / 2;
        var left = Math.Max(0, centreX - reach);
        var top = Math.Max(0, centreY - reach);
        var right = Math.Min(page.Width, centreX + reach);
        var bottom = Math.Min(page.Height, centreY + reach);
        int sourceWidth = Math.Max(1, right - left), sourceHeight = Math.Max(1, bottom - top);
        var scale = Math.Clamp((double)AddOnHeight / shorter, 1, MaxScale);
        scale = Math.Max(1, Math.Min(scale, (double)maxSide / Math.Max(sourceWidth, sourceHeight)));
        var width = Math.Max(1, (int)(sourceWidth * scale));
        var height = Math.Max(1, (int)(sourceHeight * scale));
        var pixels = new byte[width * height];
        double scaleX = (double)sourceWidth / width, scaleY = (double)sourceHeight / height;
        for (var y = 0; y < height; y++)
        {
            var sy = Math.Clamp((y + 0.5) * scaleY - 0.5, 0, sourceHeight - 1);
            var y0 = (int)sy;
            var y1 = Math.Min(y0 + 1, sourceHeight - 1);
            var fy = sy - y0;
            var upper = (top + y0) * page.Width + left;
            var lower = (top + y1) * page.Width + left;
            for (var x = 0; x < width; x++)
            {
                var sx = Math.Clamp((x + 0.5) * scaleX - 0.5, 0, sourceWidth - 1);
                var x0 = (int)sx;
                var x1 = Math.Min(x0 + 1, sourceWidth - 1);
                var fx = sx - x0;
                var a = page.Pixels[upper + x0] + (page.Pixels[upper + x1] - page.Pixels[upper + x0]) * fx;
                var b = page.Pixels[lower + x0] + (page.Pixels[lower + x1] - page.Pixels[lower + x0]) * fx;
                pixels[y * width + x] = (byte)Math.Round(a + (b - a) * fy);
            }
        }
        return new LuminanceImage(pixels, width, height);
    }

    /// <summary>
    /// The lines of the page, and when they hold an add-on without its code, also the lines of the cut-out around it (read once more)
    /// </summary>
    public static List<TextLine> Read(ITextReader reader, LuminanceImage page, CancellationToken cancellationToken)
    {
        var lines = reader.Read(page, out _, cancellationToken);
        if (AddOnWithoutCode(lines) is not { } addOn)
        {
            return lines;
        }
        var closer = reader.Read(Cut(page, addOn, ITextReader.MaxDetectionSide), out _, cancellationToken);
        // the cut-out's lines first: their code and add-on belong together
        return [.. closer, .. lines];
    }
}
