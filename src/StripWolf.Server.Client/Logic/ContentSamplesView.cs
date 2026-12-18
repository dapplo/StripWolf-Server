using StripWolf.Server.Contracts.Admin;

namespace StripWolf.Server.Client.Logic;

/// <summary>
/// Why a PDF needs a look (or counts as a text book) on the ignored files list: the pages the server sampled, what each looked like
/// and what the book would have needed. Mirrors the server's rules (docs/architecture.md, "PDF and EPUB"): a page is a comic page
/// with pictures over 85 % of it (or one picture fitted to its height or width) and at most 40 characters of text; the book is a
/// comic with 80 % comic pages, a text book with half text pages and at most 20 % comic pages.
/// </summary>
public static class ContentSamplesView
{
    /// <summary>The share of the page pictures cover from which a page counts as covered</summary>
    public const int FullPicturePercent = 85;

    /// <summary>A comic page may have this many characters of text (a page number, a credit line)</summary>
    public const int ComicPageLetters = 40;

    public const string KindComic = "COMIC";
    public const string KindText = "TEXT";

    /// <summary>True when pictures cover the page: the page would be a comic page without its text</summary>
    public static bool FullPicture(ContentSampleDto sample) => sample.Pictures >= FullPicturePercent || sample.Fitted;

    /// <summary>A page covered by pictures with at most this many lines across 40 % of its width counts as lettered (a comic page)</summary>
    public const int MaxLetteringWideLines = 2;

    /// <summary>Running text over a full-page picture: what keeps a covered page from being a comic page</summary>
    public static bool RunningTextOnPicture(ContentSampleDto sample) =>
        FullPicture(sample) && sample.Letters > ComicPageLetters && sample.WideLines > MaxLetteringWideLines;

    /// <summary>Text in short lines over a full-page picture: the lettering of a digital comic (a comic page)</summary>
    public static bool Lettering(ContentSampleDto sample) =>
        FullPicture(sample) && sample.Letters > ComicPageLetters && sample.WideLines <= MaxLetteringWideLines;

    /// <summary>Comic, text and unclear pages among the samples</summary>
    public static (int Comic, int Text, int Unclear) Count(IReadOnlyList<ContentSampleDto> samples)
    {
        var comic = samples.Count(sample => sample.Kind == KindComic);
        var text = samples.Count(sample => sample.Kind == KindText);
        return (comic, text, samples.Count - comic - text);
    }

    /// <summary>The comic pages a book of <paramref name="sampled"/> sampled pages needs to be a comic (80 %)</summary>
    public static int ComicPagesNeeded(int sampled) => (int)Math.Ceiling(sampled * 0.8 - 1e-9);

    /// <summary>The text pages (half) and the most comic pages (20 %) a book of <paramref name="sampled"/> sampled pages may have to be a text book</summary>
    public static (int TextPages, int MostComicPages) TextBookNeeds(int sampled) => ((int)Math.Ceiling(sampled * 0.5 - 1e-9), (int)Math.Floor(sampled * 0.2 + 1e-9));

    /// <summary>What a sampled page looked like, in words: the pictures' share and the text that kept it from being a comic page</summary>
    public static string Describe(ContentSampleDto sample) =>
        RunningTextOnPicture(sample) ? Services.Text.SampleRunningText(sample.WideLines, sample.Letters)
        : Lettering(sample) ? Services.Text.SampleLettering(sample.Letters)
        : FullPicture(sample) ? Services.Text.SamplePictures(sample.Pictures)
        : Services.Text.SampleSmallPictures(sample.Pictures, sample.Letters);
}
