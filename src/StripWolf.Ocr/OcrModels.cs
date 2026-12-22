namespace StripWolf.Ocr;

/// <summary>
/// The models <see cref="PageTextReader"/> was made for, as Greenshot publishes them (its release rapidocr-models-1). They are not in
/// the package: StripWolf Server and the StripWolf app bring them along, checked by these SHA-256 hashes.
/// </summary>
public static class OcrModels
{
    /// <summary>The detection model (PP-OCRv6 small, quantized to 8 bit; RapidOCR's model as Greenshot publishes it)</summary>
    public const string DetectionFile = "PP-OCRv6_det_small_int8.onnx";

    /// <summary>The recognition model (PP-OCRv6 tiny, RapidOCR 3.10; latin, digits and many other scripts)</summary>
    public const string RecognitionFile = "PP-OCRv6_rec_tiny.onnx";

    /// <summary>The SHA-256 of <see cref="DetectionFile"/></summary>
    public const string DetectionHash = "ef1cc35437cd3038a6909da6b37a6813f9ac513ce1d42b6c9466e3b9e8684239";

    /// <summary>The SHA-256 of <see cref="RecognitionFile"/></summary>
    public const string RecognitionHash = "e16e242de5937ad92609223f19bc2aff3727ee40b095f996907c24749bad251b";
}
