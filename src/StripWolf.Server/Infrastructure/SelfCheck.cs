using StripWolf.Server.Application.Imaging;
using StripWolf.Server.Files.Images;
using StripWolf.Server.Imaging;
using StripWolf.Server.Application.Pdf;
using StripWolf.Server.Files.Pdf;

namespace StripWolf.Server;

/// <summary>
/// <c>StripWolf.Server --self-check</c>: renders a built-in PDF page with PDFium (native library and every shared library it needs)
/// and encodes it as JPEG, then loads ONNX Runtime and the OCR models and reads a blank page. Exit code 0 when everything works, 1 otherwise. Runs without configuration, data folder or network.
/// </summary>
public static class SelfCheck
{
    public static async Task<int> RunAsync()
    {
        try
        {
            if (!PdfService.IsAvailable)
            {
                await Console.Error.WriteLineAsync("PDF support is not available: " + PdfService.UnavailableReason);
                return 1;
            }
            using var images = new ImageService();
            using var pdf = new PdfService(new PdfOptions(), images);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            // The chiseled image may have no /tmp: then the data folder (writable by the app user) takes the check file
            var folder = Directory.Exists(Path.GetTempPath()) ? null : Environment.GetEnvironmentVariable("StripWolf__DataPath");
            Console.WriteLine(await pdf.SelfCheckAsync(folder, timeout.Token));
            return CheckOcr();
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync("Self-check failed: " + exception);
            return 1;
        }
    }

    /// <summary>
    /// Loads ONNX Runtime and the OCR models next to the binary and reads a blank page (docs/ocr.md). ONNX Runtime has no build for
    /// Intel Macs: there OCR is reported as not available instead of failing.
    /// </summary>
    private static int CheckOcr()
    {
        var models = Path.Combine(AppContext.BaseDirectory, "ocr");
        try
        {
            using var reader = new StripWolf.Server.Ocr.PageTextReader(Path.Combine(models, Ocr.OcrEngine.DetectionFile), Path.Combine(models, Ocr.OcrEngine.RecognitionFile), 1);
            var blank = new Application.Imaging.LuminanceImage(Enumerable.Repeat((byte)255, 256 * 256).ToArray(), 256, 256);
            var lines = reader.Read(blank, out var times);
            Console.WriteLine($"OCR: ONNX Runtime and the models load, a blank page read in {times.Detection + times.Recognition} ms ({lines.Count} lines)");
            return 0;
        }
        catch (Exception exception) when (System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier == "osx-x64"
                                          && exception is DllNotFoundException or TypeInitializationException)
        {
            Console.WriteLine("OCR: not available on this platform (no ONNX Runtime for osx-x64)");
            return 0;
        }
    }
}
