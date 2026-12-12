using Microsoft.Extensions.Logging;
using StripWolf.Server.Application.Configuration;



namespace StripWolf.Server.Ocr;

/// <summary>
/// The OCR models of this installation (docs/ocr.md): where they are, whether ONNX Runtime and the models load here, and the loaded
/// models for one run. The models are loaded when a run starts and unloaded when it ends (about 30 MB plus the working memory of a
/// page), so a server that is not reading imprint pages holds nothing. One run at a time (the task worker runs one task).
/// </summary>
public sealed class OcrEngine(StripWolfOptions options, ILogger<OcrEngine> logger) : ITextRecognition
{
    /// <summary>The detection model (PP-OCRv6 small, quantized to 8 bit; RapidOCR's model as Greenshot publishes it)</summary>
    public const string DetectionFile = "PP-OCRv6_det_small_int8.onnx";

    /// <summary>The recognition model (PP-OCRv6 tiny, RapidOCR 3.10; latin, digits and many other scripts)</summary>
    public const string RecognitionFile = "PP-OCRv6_rec_tiny.onnx";

    private readonly object _lock = new();
    private string? _unavailable;
    private bool _checked;

    /// <summary>The folder of the models</summary>
    public string ModelPath => string.IsNullOrWhiteSpace(options.Ocr.ModelPath) ? Path.Combine(AppContext.BaseDirectory, "ocr") : options.Ocr.ModelPath;

    /// <summary>Why OCR cannot run here (no models, ONNX Runtime missing for this platform), null when it can; checked once</summary>
    public string? UnavailableReason
    {
        get
        {
            lock (_lock)
            {
                if (!_checked)
                {
                    _unavailable = Check();
                    _checked = true;
                    if (_unavailable is not null)
                    {
                        logger.LogWarning("Text recognition (OCR) of imprint pages is not available: {Reason}", _unavailable);
                    }
                }
                return _unavailable;
            }
        }
    }

    /// <summary>True when the models and ONNX Runtime are there</summary>
    public bool IsAvailable => UnavailableReason is null;

    /// <summary>Loads the models for one run (dispose it to unload them)</summary>
    /// <exception cref="InvalidDataException">A model could not be loaded.</exception>
    public ITextReader Load() =>
        new PageTextReader(Path.Combine(ModelPath, DetectionFile), Path.Combine(ModelPath, RecognitionFile), Math.Clamp(options.Ocr.Threads, 1, Environment.ProcessorCount),
            options.Ocr.DetectionSide);

    private string? Check()
    {
        foreach (var file in new[] { DetectionFile, RecognitionFile })
        {
            if (!File.Exists(Path.Combine(ModelPath, file)))
            {
                return $"the model {file} is missing in {ModelPath}";
            }
        }
        try
        {
            // loads the native library (onnxruntime) and its dependencies
            using var probe = new Microsoft.ML.OnnxRuntime.SessionOptions();
            return null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or TypeInitializationException)
        {
            return "ONNX Runtime is not available for this platform: " + exception.Message;
        }
    }
}
