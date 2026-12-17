/*
 * Parts of this file are ported from RapidOCR (https://github.com/RapidAI/RapidOCR), Copyright (c) 2021 RapidOCR Authors,
 * licensed under the Apache License, Version 2.0 (see THIRD-PARTY-NOTICES.md), by way of Greenshot's C# port
 * (https://github.com/greenshot/greenshot, Greenshot.Plugin.RapidOcr/Recognition, GPL-3.0).
 * Changed for StripWolf Server: greyscale pages, sideways lines read turned both ways instead of an orientation model, no word boxes, a limit on the detection size.
 */

using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace StripWolf.Server.Ocr;

/// <summary>
/// Reads the text of a greyscale page with the PP-OCR models of RapidOCR on ONNX Runtime (docs/ocr.md): the detection model finds
/// the lines, each line is cut out of the page and read by the recognition model (CTC). No orientation model: imprint pages are
/// upright; a line printed sideways (a high box, as a UPC beside the barcode on a cover) is read turned both ways and upright, and
/// the most likely reading is kept. The page is searched for lines at most <see cref="MaxDetectionSide"/> pixels on its longer side, the lines are read at
/// the page's own size.
/// <para>
/// Memory: the model inputs and outputs are ONNX Runtime values in native memory (read and written as spans), nothing large lands
/// on the managed heap; the memory arena gives its working memory back at the end of each run. Loaded, both models take about
/// 30 MB (detection int8, recognition "tiny") plus the working memory of the run in progress. Not thread-safe: one page at a time
/// per instance (the background service has one).
/// </para>
/// </summary>
public sealed class PageTextReader : ITextReader
{
    /// <summary>
    /// The default longer side of the page as the detection model sees it (multiples of 32); smaller pages stay as they are. The
    /// working memory of the detection grows with its square (docs/ocr.md, "Memory")
    /// </summary>
    public const int MaxDetectionSide = ITextRecognition.MaxDetectionSide;

    /// <summary>Lines whose characters are less likely than this on average are dropped</summary>
    internal const float TextScore = 0.5f;

    private const int LineHeight = 48;
    private const int MinLineWidth = 320;
    private const int BatchSize = 6;

    private readonly InferenceSession _detector;
    private readonly InferenceSession _recognizer;
    private readonly string _detectorInput;
    private readonly string _recognizerInput;
    private readonly string[] _characters;
    private readonly int _detectionSide;

    /// <summary>Loads both models</summary>
    /// <param name="detectionModel">the path of the detection model (.onnx)</param>
    /// <param name="recognitionModel">the path of the recognition model (.onnx, with its character list in the metadata "character")</param>
    /// <param name="threads">the threads ONNX Runtime may use for one model run (at least 1)</param>
    /// <param name="detectionSide">the longer side of the page as the detection model sees it (at least 320, default <see cref="MaxDetectionSide"/>)</param>
    /// <exception cref="InvalidDataException">A model could not be loaded or has no character list.</exception>
    public PageTextReader(string detectionModel, string recognitionModel, int threads, int detectionSide = MaxDetectionSide)
    {
        _detectionSide = Math.Max(320, detectionSide);
        using var options = new SessionOptions
        {
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            // memory patterns are planned per input shape, and every page has another one
            EnableMemoryPattern = false,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Math.Max(1, threads),
            InterOpNumThreads = 1,
        };
        try
        {
            _detector = new InferenceSession(detectionModel, options);
        }
        catch (OnnxRuntimeException exception)
        {
            throw new InvalidDataException("The text detection model could not be loaded: " + exception.Message, exception);
        }
        try
        {
            _recognizer = new InferenceSession(recognitionModel, options);
            if (!_recognizer.ModelMetadata.CustomMetadataMap.TryGetValue("character", out var characters))
            {
                throw new InvalidDataException("The text recognition model has no character list");
            }
            // CTC: 0 is the blank, the space comes last
            _characters = ["", .. characters.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'), " "];
        }
        catch (OnnxRuntimeException exception)
        {
            _detector.Dispose();
            throw new InvalidDataException("The text recognition model could not be loaded: " + exception.Message, exception);
        }
        catch
        {
            _detector.Dispose();
            _recognizer?.Dispose();
            throw;
        }
        _detectorInput = _detector.InputMetadata.Keys.First();
        _recognizerInput = _recognizer.InputMetadata.Keys.First();
    }

    /// <summary>The lines of the page, top to bottom, and where the time went</summary>
    public List<TextLine> Read(LuminanceImage page, out PageTextTimes times, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var boxes = Detect(page);
        var detection = watch.ElapsedMilliseconds;
        cancellationToken.ThrowIfCancellationRequested();
        var lines = Recognize(page, boxes, cancellationToken);
        times = new PageTextTimes(detection, watch.ElapsedMilliseconds - detection, boxes.Count, lines.Count);
        return lines;
    }

    /// <summary>The text lines of the page, in its pixels</summary>
    internal List<TextBox> Detect(LuminanceImage page)
    {
        var scale = Math.Min(1.0, (double)_detectionSide / Math.Max(page.Width, page.Height));
        var width = Math.Max(32, (int)Math.Round(page.Width * scale / 32.0) * 32);
        var height = Math.Max(32, (int)Math.Round(page.Height * scale / 32.0) * 32);
        using var input = OrtValue.CreateAllocatedTensorValue(OrtAllocator.DefaultInstance, TensorElementType.Float, [1, 3, height, width]);
        var tensor = input.GetTensorMutableDataAsSpan<float>();
        WriteNormalized(page, 0, 0, page.Width, page.Height, tensor, height * width, width, width, height);
        using var outputs = Run(_detector, _detectorInput, input);
        var output = outputs[0];
        var shape = output.GetTensorTypeAndShape().Shape;
        return TextLineFinder.Find(output.GetTensorDataAsSpan<float>(), (int)shape[^1], (int)shape[^2], page.Width, page.Height);
    }

    /// <summary>
    /// A box at least this many times as high as it is wide is a line printed sideways (as RapidOCR decides it): it is read turned
    /// both ways, and upright too (a box of one or two characters is also high), and the most likely reading is kept
    /// </summary>
    internal const double SidewaysRatio = 1.5;

    /// <summary>The text of each box (lines whose text is too unlikely are left out)</summary>
    internal List<TextLine> Recognize(LuminanceImage page, List<TextBox> boxes, CancellationToken cancellationToken)
    {
        var lines = new TextLine?[boxes.Count];
        // what to read: every box upright, a high box also turned clockwise (1) and counter-clockwise (-1)
        var jobs = new List<(int Box, int Turn)>(boxes.Count);
        for (var index = 0; index < boxes.Count; index++)
        {
            jobs.Add((index, 0));
            if (boxes[index].Height >= SidewaysRatio * boxes[index].Width)
            {
                jobs.Add((index, 1));
                jobs.Add((index, -1));
            }
        }
        // the width and height of a box as read (turned: swapped)
        double Ratio((int Box, int Turn) job) =>
            job.Turn == 0 ? (double)boxes[job.Box].Width / boxes[job.Box].Height : (double)boxes[job.Box].Height / boxes[job.Box].Width;
        Span<int> widths = stackalloc int[BatchSize];
        // similar widths together: the batch is padded to the widest
        var order = jobs.OrderBy(Ratio).ToArray();
        for (var start = 0; start < order.Length; start += BatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = order.AsSpan(start, Math.Min(BatchSize, order.Length - start));
            var maxRatio = (double)MinLineWidth / LineHeight;
            foreach (var job in batch)
            {
                maxRatio = Math.Max(maxRatio, Ratio(job));
            }
            var imageWidth = (int)(LineHeight * maxRatio);
            var plane = LineHeight * imageWidth;
            using var input = OrtValue.CreateAllocatedTensorValue(OrtAllocator.DefaultInstance, TensorElementType.Float, [batch.Length, 3, LineHeight, imageWidth]);
            var tensor = input.GetTensorMutableDataAsSpan<float>();
            // the padding right of the narrower lines
            tensor.Clear();
            for (var b = 0; b < batch.Length; b++)
            {
                var box = boxes[batch[b].Box];
                widths[b] = Math.Min(imageWidth, (int)Math.Ceiling(LineHeight * Ratio(batch[b])));
                if (batch[b].Turn == 0)
                {
                    WriteNormalized(page, box.Left, box.Top, box.Width, box.Height, tensor[(b * 3 * plane)..], plane, imageWidth, widths[b], LineHeight);
                }
                else
                {
                    WriteTurned(page, box, batch[b].Turn, tensor[(b * 3 * plane)..], plane, imageWidth, widths[b], LineHeight);
                }
            }
            using var outputs = Run(_recognizer, _recognizerInput, input);
            var output = outputs[0];
            var shape = output.GetTensorTypeAndShape().Shape;
            int steps = (int)shape[1], classes = (int)shape[2];
            var values = output.GetTensorDataAsSpan<float>();
            for (var b = 0; b < batch.Length; b++)
            {
                // the steps right of the line only see the padding
                var used = Math.Min(steps, (int)Math.Ceiling((double)widths[b] * steps / imageWidth) + 1);
                var (text, score) = Decode(values.Slice(b * steps * classes, used * classes), used, classes);
                var index = batch[b].Box;
                if (!string.IsNullOrWhiteSpace(text) && score >= TextScore && (lines[index] is null || lines[index]!.Score < score))
                {
                    lines[index] = new TextLine(boxes[index], text.Trim(), score);
                }
            }
        }
        return [.. lines.OfType<TextLine>()];
    }

    /// <summary>
    /// One run of a model. The memory arena gives its memory back at the end of the run ("memory.enable_memory_arena_shrinkage"),
    /// else it keeps the largest working memory of every page until the models are unloaded
    /// </summary>
    private static IDisposableReadOnlyCollection<OrtValue> Run(InferenceSession session, string inputName, OrtValue input)
    {
        using var runOptions = new RunOptions();
        runOptions.AddRunConfigEntry("memory.enable_memory_arena_shrinkage", "cpu:0");
        return session.Run(runOptions, [inputName], [input], session.OutputNames);
    }

    /// <summary>
    /// Greedy CTC: the most likely class per step, repeats and blanks removed; the score is the mean probability of the characters
    /// </summary>
    private (string Text, float Score) Decode(ReadOnlySpan<float> values, int steps, int classes)
    {
        var text = new System.Text.StringBuilder();
        double sum = 0;
        var count = 0;
        var previous = -1;
        for (var step = 0; step < steps; step++)
        {
            var best = ArgMax(values.Slice(step * classes, classes), out var value);
            var selected = best != previous && best != 0;
            previous = best;
            if (!selected || best >= _characters.Length)
            {
                continue;
            }
            text.Append(_characters[best]);
            sum += value;
            count++;
        }
        return (text.ToString(), count == 0 ? 0 : (float)(sum / count));
    }

    /// <summary>The index of the largest value (the first of equal ones): one of about 18,000 characters, with vector instructions</summary>
    internal static int ArgMax(ReadOnlySpan<float> row, out float max)
    {
        max = float.MinValue;
        var scalarStart = 0;
        if (Vector.IsHardwareAccelerated && row.Length >= Vector<float>.Count)
        {
            var vectors = MemoryMarshal.Cast<float, Vector<float>>(row);
            var vectorMax = vectors[0];
            for (var i = 1; i < vectors.Length; i++)
            {
                vectorMax = Vector.Max(vectorMax, vectors[i]);
            }
            for (var i = 0; i < Vector<float>.Count; i++)
            {
                max = Math.Max(max, vectorMax[i]);
            }
            scalarStart = vectors.Length * Vector<float>.Count;
        }
        for (var i = scalarStart; i < row.Length; i++)
        {
            max = Math.Max(max, row[i]);
        }
        return Math.Max(0, row.IndexOf(max));
    }

    /// <summary>
    /// A part of the page, resized (bilinear) to <paramref name="width"/> × <paramref name="height"/>, written into the three
    /// planes of the tensor normalized to -1..1 (the models were trained with mean 0.5 and deviation 0.5 per channel; grey is the
    /// same value in all three)
    /// </summary>
    private static void WriteNormalized(LuminanceImage page, int left, int top, int sourceWidth, int sourceHeight, Span<float> tensor, int plane, int rowLength,
        int width, int height)
    {
        var row = ArrayPool<float>.Shared.Rent(width);
        try
        {
            double scaleX = (double)sourceWidth / width, scaleY = (double)sourceHeight / height;
            for (var y = 0; y < height; y++)
            {
                var sy = Math.Clamp((y + 0.5) * scaleY - 0.5, 0, sourceHeight - 1);
                var y0 = (int)sy;
                var y1 = Math.Min(y0 + 1, sourceHeight - 1);
                var fy = (float)(sy - y0);
                var upper = page.Pixels.AsSpan((top + y0) * page.Width + left, sourceWidth);
                var lower = page.Pixels.AsSpan((top + y1) * page.Width + left, sourceWidth);
                for (var x = 0; x < width; x++)
                {
                    var sx = Math.Clamp((x + 0.5) * scaleX - 0.5, 0, sourceWidth - 1);
                    var x0 = (int)sx;
                    var x1 = Math.Min(x0 + 1, sourceWidth - 1);
                    var fx = (float)(sx - x0);
                    var top0 = upper[x0] + (upper[x1] - upper[x0]) * fx;
                    var bottom0 = lower[x0] + (lower[x1] - lower[x0]) * fx;
                    row[x] = (top0 + (bottom0 - top0) * fy) / 127.5f - 1f;
                }
                var target = y * rowLength;
                var values = row.AsSpan(0, width);
                values.CopyTo(tensor.Slice(target, width));
                values.CopyTo(tensor.Slice(plane + target, width));
                values.CopyTo(tensor.Slice(2 * plane + target, width));
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(row);
        }
    }

    /// <summary>
    /// A box printed sideways, turned upright (<paramref name="turn"/> 1: the page turned clockwise, for text that runs top to bottom;
    /// -1: counter-clockwise, for text that runs bottom to top), resized (bilinear) to <paramref name="width"/> × <paramref name="height"/>
    /// and written like <see cref="WriteNormalized"/>. Only for the few high boxes, so per pixel rather than per row.
    /// </summary>
    private static void WriteTurned(LuminanceImage page, TextBox box, int turn, Span<float> tensor, int plane, int rowLength, int width, int height)
    {
        // turned, the box is box.Height wide and box.Width high
        double scaleX = (double)box.Height / width, scaleY = (double)box.Width / height;
        for (var y = 0; y < height; y++)
        {
            var ty = Math.Clamp((y + 0.5) * scaleY - 0.5, 0, box.Width - 1);
            var target = y * rowLength;
            for (var x = 0; x < width; x++)
            {
                var tx = Math.Clamp((x + 0.5) * scaleX - 0.5, 0, box.Height - 1);
                // clockwise: the turned pixel (tx, ty) is the box's (ty, Height - 1 - tx); counter-clockwise: (Width - 1 - ty, tx)
                var (sx, sy) = turn > 0 ? (ty, box.Height - 1 - tx) : (box.Width - 1 - ty, tx);
                var value = Sample(page, box.Left, box.Top, box.Width, box.Height, sx, sy) / 127.5f - 1f;
                tensor[target + x] = value;
                tensor[plane + target + x] = value;
                tensor[2 * plane + target + x] = value;
            }
        }
    }

    /// <summary>The bilinear value of the point (<paramref name="x"/>, <paramref name="y"/>) of a part of the page</summary>
    private static float Sample(LuminanceImage page, int left, int top, int sourceWidth, int sourceHeight, double x, double y)
    {
        var x0 = (int)x;
        var y0 = (int)y;
        var x1 = Math.Min(x0 + 1, sourceWidth - 1);
        var y1 = Math.Min(y0 + 1, sourceHeight - 1);
        float fx = (float)(x - x0), fy = (float)(y - y0);
        var pixels = page.Pixels;
        int upper = (top + y0) * page.Width + left, lower = (top + y1) * page.Width + left;
        var top0 = pixels[upper + x0] + (pixels[upper + x1] - pixels[upper + x0]) * fx;
        var bottom0 = pixels[lower + x0] + (pixels[lower + x1] - pixels[lower + x0]) * fx;
        return top0 + (bottom0 - top0) * fy;
    }

    public void Dispose()
    {
        _detector.Dispose();
        _recognizer.Dispose();
    }
}
