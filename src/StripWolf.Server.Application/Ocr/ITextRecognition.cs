
namespace StripWolf.Server.Application.Ocr;

/// <summary>Port to the text recognition (OCR) of imprint pages; implemented by the Ocr adapter</summary>
public interface ITextRecognition
{
    /// <summary>The longer side of a page as the detection model sees it by default</summary>
    public const int MaxDetectionSide = 1280;

    /// <summary>Why OCR cannot run here (missing models or native library), null when it can</summary>
    string? UnavailableReason { get; }

    bool IsAvailable => UnavailableReason is null;

    /// <summary>Loads the models; dispose the reader when done</summary>
    ITextReader Load();
}

/// <summary>A loaded text recognizer; not thread safe</summary>
public interface ITextReader : IDisposable
{
    List<TextLine> Read(LuminanceImage page, out PageTextTimes times, CancellationToken cancellationToken = default);
}
