using StripWolf.Formats.Images;

namespace StripWolf.Formats.Ocr;

/// <summary>A loaded text recognizer (<c>PageTextReader</c> of Dapplo.StripWolf.Ocr); not thread safe</summary>
public interface ITextReader : IDisposable
{
    /// <summary>The longer side of a page as the detection model sees it by default</summary>
    public const int MaxDetectionSide = 1280;

    /// <summary>The lines of the page, top to bottom, and where the time went</summary>
    List<TextLine> Read(LuminanceImage page, out PageTextTimes times, CancellationToken cancellationToken = default);
}
