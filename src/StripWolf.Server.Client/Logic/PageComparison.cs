namespace StripWolf.Server.Client.Logic;

/// <summary>
/// Which pages of two books stand side by side. Both sides turn together; <paramref name="Shift"/> is how many pages the right side is
/// ahead of the left one, because one scan may have pages the other lacks (a scanner's page, a missing advertisement). At the ends one
/// side may have no page while the other still does.
/// </summary>
/// <param name="LeftCount">The pages of the left book (at least 1)</param>
/// <param name="RightCount">The pages of the right book (at least 1)</param>
/// <param name="Left">The left side's page (1-based); outside of its book when only the right one has a page here</param>
/// <param name="Shift">The right side's page minus the left side's</param>
public readonly record struct PageComparison(int LeftCount, int RightCount, int Left = 1, int Shift = 0)
{
    public int Right => Left + Shift;

    /// <summary>The first and last value of <see cref="Left"/> at which at least one side has a page</summary>
    public int First => Math.Min(1, 1 - Shift);

    /// <inheritdoc cref="First"/>
    public int Last => Math.Max(LeftCount, RightCount - Shift);

    public bool HasLeft => Left >= 1 && Left <= LeftCount;

    public bool HasRight => Right >= 1 && Right <= RightCount;

    /// <summary>The comparison an address asks for, with what does not fit these books corrected</summary>
    public static PageComparison Open(int leftCount, int rightCount, int left, int shift)
    {
        // the two books overlap by at least one page
        var comparison = new PageComparison(leftCount, rightCount, 1, Math.Clamp(shift, 1 - leftCount, rightCount - 1));
        return comparison.GoTo(left);
    }

    /// <summary>Both sides turned, so that the left one shows <paramref name="left"/></summary>
    public PageComparison GoTo(int left) => this with { Left = Math.Clamp(left, First, Last) };

    /// <summary>Both sides turned by <paramref name="pages"/></summary>
    public PageComparison Turn(int pages) => GoTo(Left + pages);

    /// <summary>Only the left side turned; the right one keeps its page</summary>
    public PageComparison TurnLeft(int pages)
    {
        var left = Math.Clamp(Left + pages, 1, LeftCount);
        return this with { Left = left, Shift = Right - left };
    }

    /// <summary>Only the right side turned; the left one keeps its page</summary>
    public PageComparison TurnRight(int pages) => this with { Shift = Math.Clamp(Right + pages, 1, RightCount) - Left };

    /// <summary>The same pages with the sides swapped</summary>
    public PageComparison Swap() => new(RightCount, LeftCount, Right, -Shift);
}

/// <summary>Links to the page that shows two books side by side (<c>Pages/Compare.razor</c>)</summary>
public static class CompareLinks
{
    /// <summary>In place of a book's id: the other side's book, read from its own file instead of its smaller copy</summary>
    public const string Original = "original";

    public static string Books(string left, string right, int page = 1, int shift = 0, string? copy = null)
    {
        var url = $"compare/{Uri.EscapeDataString(left)}/{Uri.EscapeDataString(right)}";
        var query = (page != 1 ? $"&page={Number(page)}" : "") + (shift != 0 ? $"&shift={Number(shift)}" : "") + (copy is not null ? $"&copy={Uri.EscapeDataString(copy)}" : "");
        return query.Length > 0 ? url + "?" + query[1..] : url;
    }

    /// <summary>A book's original and its smaller copy</summary>
    public static string WithOriginal(string bookId) => Books(Original, bookId);

    /// <summary>
    /// The pages of a book that were tried out beside their originals, before a smaller copy is made
    /// </summary>
    /// <param name="copy">The kind of copy to show (<c>SmallerCopyResolutions</c>)</param>
    /// <param name="page">Which of the pages tried out (1-based)</param>
    public static string WithTrial(string bookId, string copy, int page = 1) => Books(Original, bookId, page, copy: copy);

    /// <summary>True for a page (base-relative) that is a comparison: its back button skips those</summary>
    public static bool IsComparison(string page) => page.StartsWith("compare/", StringComparison.Ordinal);

    private static string Number(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
