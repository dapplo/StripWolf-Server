# Dapplo.StripWolf.Ocr

The text recognition of [StripWolf Server](https://github.com/dapplo/StripWolf-Server), shared with the
[StripWolf](https://github.com/dapplo/StripWolf) desktop app: it reads the small print of a comic's imprint page, where the ISBN is.
RapidOCR's PP-OCR models on ONNX Runtime, by way of Greenshot's C# port.

```csharp
using StripWolf.Formats.Images;
using StripWolf.Ocr;

// only when the native library is not in the application's folder
OnnxRuntimeLibrary.UseFile("/path/to/libonnxruntime.so");
if (OnnxRuntimeLibrary.Problem() is null)
{
    using var reader = new PageTextReader("PP-OCRv6_det_small_int8.onnx", "PP-OCRv6_rec_tiny.onnx", threads: 1);
    var lines = reader.Read(new LuminanceImage(greyPixels, width, height), out var times);
}
```

- **Not in the package:** ONNX Runtime's native library (reference `Microsoft.ML.OnnxRuntime` to ship it, or name a file with
  `OnnxRuntimeLibrary.UseFile`) and the models (`OcrModels` has their file names and SHA-256 hashes).
- The version of the native library must be the one of the `Microsoft.ML.OnnxRuntime.Managed` package this one depends on.
- Which pages of a comic to read, and finding the ISBN or UPC in the lines, is in
  [Dapplo.StripWolf.Formats](https://www.nuget.org/packages/Dapplo.StripWolf.Formats): `StripWolf.Formats.Ocr.ImprintSearch`.
- `PageTextReader` is not thread-safe: one page at a time per instance.
