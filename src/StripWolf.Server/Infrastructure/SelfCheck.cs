using StripWolf.Server.Core.Images;
using StripWolf.Server.Core.Pdf;

namespace StripWolf.Server;

/// <summary>
/// <c>StripWolf.Server --self-check</c>: renders a built-in PDF page with PDFium (native library and every shared library it needs)
/// and encodes it as JPEG. Exit code 0 when everything works, 1 otherwise. Runs without configuration, data folder or network.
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
            return 0;
        }
        catch (Exception exception)
        {
            await Console.Error.WriteLineAsync("Self-check failed: " + exception);
            return 1;
        }
    }
}
