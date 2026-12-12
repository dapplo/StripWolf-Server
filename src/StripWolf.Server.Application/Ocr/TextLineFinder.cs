/*
 * Parts of this file are ported from RapidOCR (https://github.com/RapidAI/RapidOCR), Copyright (c) 2021 RapidOCR Authors,
 * licensed under the Apache License, Version 2.0 (see THIRD-PARTY-NOTICES.md), by way of Greenshot's C# port
 * (https://github.com/greenshot/greenshot, Greenshot.Plugin.RapidOcr/Recognition/TextBoxFinder.cs, GPL-3.0).
 * Changed for StripWolf Server: upright boxes only (imprint pages are not rotated), no convex hull or rotated rectangle.
 */

using System.Buffers;

namespace StripWolf.Server.Application.Ocr;

/// <summary>An upright text line in pixels of the page: left, top, right and bottom edge (exclusive), and its mean probability</summary>
public readonly record struct TextBox(int Left, int Top, int Right, int Bottom, float Score)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}

/// <summary>
/// Turns the probability map of the text detection model (Differentiable Binarization) into text lines, as the DBPostProcess of
/// PaddleOCR and RapidOCR: threshold, dilate, the connected areas, their mean probability, then each box grown by
/// area × ratio / perimeter. Upright boxes only: a slightly skewed line still fits in its upright box, and the recognition model
/// reads such a crop well. Allocation: one mask of the map's size from the shared pool, and the boxes.
/// </summary>
public static class TextLineFinder
{
    internal const float Threshold = 0.3f;
    internal const float BoxThreshold = 0.5f;
    internal const float UnclipRatio = 1.6f;
    internal const int MaxCandidates = 1000;
    private const int MinSize = 3;

    // The states of a pixel in the mask
    private const byte Off = 0, On = 1, Seen = 2;

    /// <summary>The lines in the map, scaled to a page of <paramref name="pageWidth"/> × <paramref name="pageHeight"/>, top to bottom</summary>
    /// <param name="probabilities">the map, row after row</param>
    /// <param name="width">width of the map</param>
    /// <param name="height">height of the map</param>
    /// <param name="pageWidth">width of the page the boxes are for</param>
    /// <param name="pageHeight">height of the page the boxes are for</param>
    public static List<TextBox> Find(ReadOnlySpan<float> probabilities, int width, int height, int pageWidth, int pageHeight)
    {
        var boxes = new List<TextBox>();
        var length = width * height;
        if (width <= 0 || height <= 0 || probabilities.Length < length)
        {
            return boxes;
        }
        var mask = ArrayPool<byte>.Shared.Rent(length);
        var stack = ArrayPool<int>.Shared.Rent(4096);
        try
        {
            Dilate(probabilities, width, height, mask);
            double scaleX = (double)pageWidth / width, scaleY = (double)pageHeight / height;
            for (var start = 0; start < length && boxes.Count < MaxCandidates; start++)
            {
                if (mask[start] != On)
                {
                    continue;
                }
                // one 8-connected area: its bounding box and the sum of the probabilities of its pixels
                int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
                var count = 0;
                mask[start] = Seen;
                stack[count++] = start;
                while (count > 0)
                {
                    var index = stack[--count];
                    int x = index % width, y = index / width;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                    for (var dy = -1; dy <= 1; dy++)
                    {
                        var ny = y + dy;
                        if (ny < 0 || ny >= height)
                        {
                            continue;
                        }
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            var nx = x + dx;
                            if (nx < 0 || nx >= width || (dx == 0 && dy == 0))
                            {
                                continue;
                            }
                            var next = ny * width + nx;
                            if (mask[next] != On)
                            {
                                continue;
                            }
                            mask[next] = Seen;
                            if (count == stack.Length)
                            {
                                var larger = ArrayPool<int>.Shared.Rent(stack.Length * 2);
                                Array.Copy(stack, larger, count);
                                ArrayPool<int>.Shared.Return(stack);
                                stack = larger;
                            }
                            stack[count++] = next;
                        }
                    }
                }
                // the box of the pixel centres, as OpenCV's minAreaRect of the contour
                double boxWidth = right - left, boxHeight = bottom - top;
                if (Math.Min(boxWidth, boxHeight) < MinSize)
                {
                    continue;
                }
                var score = MeanInside(probabilities, width, left, top, right, bottom);
                if (score < BoxThreshold)
                {
                    continue;
                }
                var distance = boxWidth * boxHeight * UnclipRatio / (2 * (boxWidth + boxHeight));
                double grownLeft = left - distance, grownTop = top - distance, grownRight = right + distance, grownBottom = bottom + distance;
                if (Math.Min(grownRight - grownLeft, grownBottom - grownTop) < MinSize + 2)
                {
                    continue;
                }
                var box = new TextBox(
                    Clamp(grownLeft * scaleX, pageWidth), Clamp(grownTop * scaleY, pageHeight),
                    Clamp(grownRight * scaleX, pageWidth), Clamp(grownBottom * scaleY, pageHeight), score);
                if (box.Width > 3 && box.Height > 3)
                {
                    boxes.Add(box);
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(stack);
            ArrayPool<byte>.Shared.Return(mask);
        }
        return Sort(boxes);
    }

    /// <summary>Top to bottom; a box less than 10 pixels lower than the one before is on its line: left to right per line</summary>
    internal static List<TextBox> Sort(List<TextBox> boxes)
    {
        var byTop = boxes.OrderBy(box => box.Top).ToList();
        var lines = new int[byTop.Count];
        for (var i = 1; i < byTop.Count; i++)
        {
            lines[i] = lines[i - 1] + (byTop[i].Top - byTop[i - 1].Top >= 10 ? 1 : 0);
        }
        return byTop.Select((box, index) => (box, line: lines[index])).OrderBy(entry => entry.line).ThenBy(entry => entry.box.Left)
            .Select(entry => entry.box).ToList();
    }

    /// <summary>Above the threshold, dilated with a 2×2 kernel (as OpenCV: a pixel is set when it or its left/top neighbours are)</summary>
    private static void Dilate(ReadOnlySpan<float> probabilities, int width, int height, byte[] mask)
    {
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var on = probabilities[row + x] > Threshold
                         || (x > 0 && probabilities[row + x - 1] > Threshold)
                         || (y > 0 && probabilities[row - width + x] > Threshold)
                         || (x > 0 && y > 0 && probabilities[row - width + x - 1] > Threshold);
                mask[row + x] = on ? On : Off;
            }
        }
    }

    /// <summary>The mean probability inside the box (box_score_fast)</summary>
    private static float MeanInside(ReadOnlySpan<float> probabilities, int width, int left, int top, int right, int bottom)
    {
        double sum = 0;
        for (var y = top; y <= bottom; y++)
        {
            var row = probabilities.Slice(y * width + left, right - left + 1);
            foreach (var value in row)
            {
                sum += value;
            }
        }
        return (float)(sum / ((right - left + 1) * (bottom - top + 1)));
    }

    private static int Clamp(double value, int max) => (int)Math.Round(Math.Clamp(value, 0, max));
}
