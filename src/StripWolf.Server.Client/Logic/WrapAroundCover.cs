using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// A cover page that is a wrap-around scan (back cover, spine and front cover side by side), split into its parts so the 3D book can
/// show the real back cover and spine. The server already knows the front: the part of the page the cover is made from
/// (<c>GET books/{id}/cover</c>: the crop a person chose, else the one it would choose, Formats <c>CoverCrop.Automatic</c>). The back
/// is the same strip at the other edge (mirrored, so a margin a person left around the front is left around the back too), the spine
/// is what lies between them. A right-to-left book (a manga) has its front on the left of the scan, so its spine is on the front's
/// right.
/// </summary>
/// <param name="Page">The cover page (its sizes are known)</param>
/// <param name="Front">The front cover's part of the page</param>
/// <param name="Back">The back cover's part of the page</param>
/// <param name="Spine">The spine's part of the page; null when the parts meet or the gap is too wide to be a spine</param>
/// <param name="SpineOnRight">The spine is on the front cover's right (the front is the left part of the scan: a right-to-left book)</param>
public sealed record WrapAroundCover(PageDto Page, CoverCropDto Front, CoverCropDto Back, CoverCropDto? Spine, bool SpineOnRight)
{
    /// <summary>A cover page counts as a wrap-around when it is at least this much wider than high (Formats <c>CoverCrop.WideRatio</c>)</summary>
    public const double WideRatio = 1.2;

    /// <summary>
    /// The widest spine as a part of the front cover's width: a wider gap between back and front is not a spine (a person cropped a
    /// small part of the page, or the scan has wide margins), so the book gets the page block's look there instead
    /// </summary>
    public const double MaxSpine = 0.25;

    /// <summary>A gap narrower than this part of the front cover's width is no spine (the parts meet): about a pixel per 400</summary>
    public const double MinSpine = 0.0025;

    /// <summary>
    /// The book's thickness as a part of the front cover's width, for <see cref="BookCover3D.DepthClassFor"/>: the scanned spine's
    /// width, which is the book's real thickness; null without a spine (the page count decides then)
    /// </summary>
    public double? Depth => Spine is { } spine ? spine.Width / Front.Width : null;

    /// <summary>
    /// The classes that place the spine and the page block on the 3D book (app.css): <c>rtl</c> puts the spine on the right and the
    /// page block on the left; <c>show-left</c> turns the book to show its left side. The book shows its spine where there is one,
    /// else its page block.
    /// </summary>
    public string SideClasses => SpineOnRight ? (Spine is null ? "rtl show-left" : "rtl") : (Spine is null ? "" : "show-left");

    /// <summary>
    /// The parts of <paramref name="page"/> when it is a wrap-around whose front cover is <paramref name="front"/>; null for any other
    /// page: not wide, sizes unknown, no crop, or a crop that is not within one half of the page (then there is no other half to be the
    /// back).
    /// </summary>
    public static WrapAroundCover? From(PageDto? page, CoverCropDto? front)
    {
        if (page is not { Width: > 0, Height: > 0 } || front is null || page.Width < page.Height * WideRatio
            || !IsFinite(front) || front.Width <= 0 || front.Height <= 0 || front.Left < 0 || front.Left + front.Width > 1 + 1e-9)
        {
            return null;
        }
        const double tolerance = 1e-6;
        var right = front.Left + front.Width;
        bool spineOnRight;
        if (front.Left >= 0.5 - tolerance)
        {
            spineOnRight = false;
        }
        else if (right <= 0.5 + tolerance)
        {
            spineOnRight = true;
        }
        else
        {
            return null;
        }
        // the mirror image of the front at the other edge
        var back = front with { Left = Math.Max(0, 1 - right) };
        var gapLeft = spineOnRight ? right : back.Left + back.Width;
        var gapRight = spineOnRight ? back.Left : front.Left;
        var gap = gapRight - gapLeft;
        var spine = gap >= front.Width * MinSpine && gap <= front.Width * MaxSpine ? front with { Left = gapLeft, Width = gap } : null;
        return new WrapAroundCover(page, front, back, spine, spineOnRight);
    }

    private static bool IsFinite(CoverCropDto crop) =>
        double.IsFinite(crop.Left) && double.IsFinite(crop.Top) && double.IsFinite(crop.Width) && double.IsFinite(crop.Height);
}
