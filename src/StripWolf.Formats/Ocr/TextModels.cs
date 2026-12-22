namespace StripWolf.Formats.Ocr;

/// <summary>An upright text line in pixels of the page: left, top, right and bottom edge (exclusive), and its mean probability</summary>
public readonly record struct TextBox(int Left, int Top, int Right, int Bottom, float Score)
{
    public int Width => Right - Left;

    public int Height => Bottom - Top;
}

/// <summary>A line of text read from a page: where it is, the text and the mean probability of its characters</summary>
public sealed record TextLine(TextBox Box, string Text, float Score);

/// <summary>Where the time of one page went, in milliseconds</summary>
public readonly record struct PageTextTimes(long Detection, long Recognition, int Boxes, int Lines);
