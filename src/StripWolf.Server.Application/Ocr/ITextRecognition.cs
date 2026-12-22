
namespace StripWolf.Server.Application.Ocr;

/// <summary>Port to the text recognition (OCR) of imprint pages; implemented by the Ocr adapter</summary>
public interface ITextRecognition
{
    /// <summary>Why OCR cannot run here (missing models or native library), null when it can</summary>
    string? UnavailableReason { get; }

    bool IsAvailable => UnavailableReason is null;

    /// <summary>Loads the models; dispose the reader when done</summary>
    ITextReader Load();
}
