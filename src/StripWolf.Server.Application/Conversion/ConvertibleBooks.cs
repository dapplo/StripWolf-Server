namespace StripWolf.Server.Application.Conversion;

/// <summary>
/// Which books (and files that are no book yet) are converted to CBZ, and what kind of file each is: rules about the file only. Whether a
/// library stores the CBZ is for <see cref="ConversionTargets"/>.
/// </summary>
public static class ConvertibleBooks
{
    /// <summary>True for books that can be converted: READY PDFs, READY comic EPUBs, READY solid RAR and 7z archives, READY standalone ACBF</summary>
    public static bool CanConvert(BookFileInfo info) =>
        IsReadable(info) && (PdfPages.IsPdf(info) || (PdfPages.IsEpub(info) && info.ContentKind == BookContentKinds.Comic) || IsSequential(info));

    /// <summary>True for a solid RAR (CBR) or 7z (CB7) archive: page n needs every entry before it decompressed</summary>
    public static bool IsSolidArchive(BookFileInfo info) =>
        info.Solid && BookFormats.FromMediaType(info.MediaType) is BookFormat.Cbr or BookFormat.Cb7;

    /// <summary>
    /// True for a RAR (CBR), 7z (CB7) or TAR (CBT) archive that is not solid: its pages are read one by one like those of a CBZ, so it is
    /// converted only into a library's write folder, with <see cref="Library.ConvertArchives"/>, never into the cache (<see cref="CanConvert"/> is false)
    /// </summary>
    public static bool IsPlainArchive(BookFileInfo info) => IsPlainArchive(info.MediaType, info.Solid);

    internal static bool IsPlainArchive(string? mediaType, bool solid) =>
        !solid && BookFormats.FromMediaType(mediaType) is BookFormat.Cbr or BookFormat.Cb7 or BookFormat.Cbt;

    /// <summary>
    /// True when the library wants a CBZ of the book in its write folder: it converts to CBZ (<c>convertToCbz</c>) and this kind of book
    /// (whether it has a place for it: <see cref="ConversionTargets.StoresCbzs"/>)
    /// </summary>
    internal static bool IsWantedBy(Library library, BookFileInfo info)
    {
        if (!library.ConvertToCbz)
        {
            return false;
        }
        if (IsPlainArchive(info))
        {
            return library.ConvertArchives && IsReadable(info);
        }
        return CanConvert(info) && (info.ContentKind != BookContentKinds.Text || (library.ConvertTextBooks && PdfPages.IsPdf(info)))
            && (!IsSolidArchive(info) || library.ConvertSolidArchives);
    }

    private static bool IsReadable(BookFileInfo info) => info.MediaStatus == "READY" && info.PageCount > 0 && !info.Deleted;

    /// <summary>True for a standalone ACBF document: its pages are base64 inside one XML file, found by reading it from the start</summary>
    public static bool IsAcbf(BookFileInfo info) => BookFormats.FromMediaType(info.MediaType) == BookFormat.Acbf;

    /// <summary>
    /// A book whose pages are read in one sequential pass (solid archives, standalone ACBF): converted by repacking (<see cref="IComicFiles.Repack"/>),
    /// and its pages come from the CBZ once there is one. Unlike solid archives, ACBF does not depend on <c>convertSolidArchives</c>.
    /// </summary>
    public static bool IsSequential(BookFileInfo info) => IsSolidArchive(info) || IsAcbf(info);

    /// <summary>What a book's conversion converts: one of <see cref="ConversionSources"/>, "" when it cannot be converted</summary>
    public static string SourceOf(BookFileInfo? info) => info is null ? "" : PdfPages.IsPdf(info) ? ConversionSources.Pdf
        : PdfPages.IsEpub(info) ? ConversionSources.Epub
        : IsSolidArchive(info) ? (BookFormats.FromMediaType(info.MediaType) == BookFormat.Cbr ? ConversionSources.SolidRar : ConversionSources.Solid7z)
        : IsAcbf(info) ? ConversionSources.Acbf
        : IsPlainArchive(info) ? BookFormats.FromMediaType(info.MediaType) switch
        {
            BookFormat.Cbr => ConversionSources.Rar,
            BookFormat.Cb7 => ConversionSources.SevenZip,
            _ => ConversionSources.Tar,
        }
        : "";

    /// <summary><see cref="SourceOf(BookFileInfo?)"/> of a conversion of this kind: a smaller copy is made of any archive</summary>
    internal static string SourceOf(BookFileInfo? info, string kind) => kind == ConversionKinds.Smaller ? ConversionSources.Smaller : SourceOf(info);

    /// <summary>
    /// True for books a smaller copy can be made of: READY archives (CBZ, CBR, CB7, CBT, solid ones too) and standalone ACBF. A PDF's
    /// pages are rendered for its CBZ anyway, and an EPUB is more than its images.
    /// </summary>
    public static bool CanMakeSmaller(BookFileInfo info) =>
        IsReadable(info) && !PdfPages.IsPdf(info) && !PdfPages.IsEpub(info);

    /// <summary>
    /// True when a file that is no book yet (a file of an import folder) is converted to CBZ before it is placed, as the library's
    /// conversions would convert it as a book: a PDF, a comic EPUB, a RAR, 7z or TAR (when the library converts those) and a standalone
    /// ACBF, in a library that converts to CBZ
    /// </summary>
    public static bool ConvertsBeforePlacing(Library library, BookFormat format, BookAnalysis analysis) =>
        library.ConvertToCbz && analysis.Pages.Count > 0 && format switch
        {
            BookFormat.Pdf => analysis.ContentKind == BookContentKind.Comic || (analysis.ContentKind == BookContentKind.Text && library.ConvertTextBooks),
            BookFormat.Epub => analysis.ContentKind == BookContentKind.Comic,
            BookFormat.Cbr or BookFormat.Cb7 or BookFormat.Cbt => analysis.IsSolid ? library.ConvertSolidArchives : library.ConvertArchives,
            BookFormat.Acbf => true,
            _ => false,
        };
}
