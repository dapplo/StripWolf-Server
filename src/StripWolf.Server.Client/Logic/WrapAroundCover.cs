using StripWolf.Formats.Images;
using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Contracts.StripWolf;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// A cover page that is a wrap-around scan (back cover, spine and front cover side by side), split into its parts so the 3D book can
/// show the real back cover and spine. The server already knows the front: the part of the page the cover is made from
/// (<c>GET books/{id}/cover</c>: the crop a person chose, else the one it would choose, Formats <c>CoverCrop.Automatic</c>). The back
/// is the same strip at the other edge (mirrored, so a margin a person left around the front is left around the back too), the spine
/// is what lies between them. A right-to-left book (a manga) has its front on the left of the scan, so its spine is on the front's
/// right. The rules are Formats' <see cref="BookCovers"/>, shared with the StripWolf app; this keeps the page and the API's crops.
/// </summary>
/// <param name="Page">The cover page (its sizes are known)</param>
/// <param name="Front">The front cover's part of the page</param>
/// <param name="Back">The back cover's part of the page</param>
/// <param name="Spine">The spine's part of the page; null when the parts meet or the gap is too wide to be a spine</param>
/// <param name="SpineOnRight">The spine is on the front cover's right (the front is the left part of the scan: a right-to-left book)</param>
public sealed record WrapAroundCover(PageDto Page, CoverCropDto Front, CoverCropDto Back, CoverCropDto? Spine, bool SpineOnRight)
{
    /// <summary>A cover page counts as a wrap-around when it is at least this much wider than high (Formats <c>CoverCrop.WideRatio</c>)</summary>
    public const double WideRatio = CoverCrop.WideRatio;

    /// <summary>The widest spine as a part of the front cover's width (Formats <see cref="WrapAroundParts.MaxSpine"/>)</summary>
    public const double MaxSpine = WrapAroundParts.MaxSpine;

    /// <summary>The narrowest spine as a part of the front cover's width (Formats <see cref="WrapAroundParts.MinSpine"/>)</summary>
    public const double MinSpine = WrapAroundParts.MinSpine;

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
        // the split is Formats' BookCovers.SplitWrapAround, shared with the StripWolf app
        if (page is null || front is null
            || BookCovers.SplitWrapAround(page.Width, page.Height, new CoverCrop(front.Left, front.Top, front.Width, front.Height)) is not { } parts)
        {
            return null;
        }
        return new WrapAroundCover(page, Dto(parts.Front), Dto(parts.Back), parts.Spine is { } spine ? Dto(spine) : null, parts.SpineOnRight);
    }

    private static CoverCropDto Dto(CoverCrop crop) => new(crop.Left, crop.Top, crop.Width, crop.Height);
}
