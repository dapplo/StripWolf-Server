using System.Runtime.InteropServices;

namespace StripWolf.Server.Files.Pdf;

/// <summary>
/// The PDFium functions the server uses, bound with source-generated <see cref="LibraryImportAttribute"/> (no runtime marshalling
/// code, Native AOT safe). Every handle is an opaque pointer; every struct is blittable. C <c>unsigned long</c> is
/// <see cref="CULong"/> (64-bit on Linux, 32-bit on Windows). The native library (<c>libpdfium.so</c>, <c>pdfium.dll</c> or
/// <c>libpdfium.dylib</c>) comes from the <c>bblanchon.PDFium.Linux</c>/<c>Win32</c>/<c>macOS</c> package and is copied next to the
/// binary by the publish.
/// <para><b>PDFium is not thread-safe</b>: call these only from <see cref="PdfService"/>'s PDFium thread.</para>
/// </summary>
internal static unsafe partial class PdfiumNative
{
    private const string Library = "pdfium";

    public const int ErrorPassword = 4;
    public const int ErrorSecurity = 5;
    public const int ObjectText = 1;
    public const int ObjectImage = 3;
    public const int ObjectForm = 5;
    public const int TextRenderInvisible = 3;
    public const int BitmapBgr = 2;
    public const int BitmapBgrx = 3;
    public const int BitmapBgra = 4;
    public const int RenderAnnotations = 0x01;
    public const int RenderLimitedImageCache = 0x200;
    public const int RenderToBeContinued = 1;
    public const int RenderDone = 2;
    public const int ActionGoTo = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct SizeF
    {
        public float Width;
        public float Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Matrix
    {
        public float A, B, C, D, E, F;
    }

    /// <summary><c>IFSDK_PAUSE</c>: version 1, the callback, a user pointer</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Pause
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<Pause*, int> NeedToPauseNow;
        public void* User;
    }

    /// <summary><c>FPDF_FILEWRITE</c> (version 1, the callback) followed by our own fields: the memory it writes to</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct FileWrite
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<FileWrite*, void*, CULong, int> WriteBlock;
        public byte* Memory;
        public long Capacity;
        public long Length;
    }

    /// <summary><c>FPDF_LIBRARY_CONFIG</c> version 2 (no V8, no user font paths)</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct LibraryConfig
    {
        public int Version;
        public IntPtr UserFontPaths;
        public IntPtr Isolate;
        public uint V8EmbedderSlot;
    }

    [LibraryImport(Library, EntryPoint = "FPDF_InitLibraryWithConfig")]
    public static partial void InitLibraryWithConfig(LibraryConfig* config);

    [LibraryImport(Library, EntryPoint = "FPDF_LoadDocument", StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr LoadDocument(string path, string? password);

    [LibraryImport(Library, EntryPoint = "FPDF_GetLastError")]
    public static partial CULong GetLastError();

    [LibraryImport(Library, EntryPoint = "FPDF_CloseDocument")]
    public static partial void CloseDocument(IntPtr document);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageCount")]
    public static partial int GetPageCount(IntPtr document);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageSizeByIndexF")]
    public static partial int GetPageSizeByIndexF(IntPtr document, int index, SizeF* size);

    [LibraryImport(Library, EntryPoint = "FPDF_LoadPage")]
    public static partial IntPtr LoadPage(IntPtr document, int index);

    [LibraryImport(Library, EntryPoint = "FPDF_ClosePage")]
    public static partial void ClosePage(IntPtr page);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageWidthF")]
    public static partial float GetPageWidthF(IntPtr page);

    [LibraryImport(Library, EntryPoint = "FPDF_GetPageHeightF")]
    public static partial float GetPageHeightF(IntPtr page);

    [LibraryImport(Library, EntryPoint = "FPDFPage_GetRotation")]
    public static partial int GetPageRotation(IntPtr page);

    [LibraryImport(Library, EntryPoint = "FPDFPage_CountObjects")]
    public static partial int CountPageObjects(IntPtr page);

    [LibraryImport(Library, EntryPoint = "FPDFPage_GetObject")]
    public static partial IntPtr GetPageObject(IntPtr page, int index);

    [LibraryImport(Library, EntryPoint = "FPDFPageObj_GetType")]
    public static partial int GetObjectType(IntPtr pageObject);

    [LibraryImport(Library, EntryPoint = "FPDFTextObj_GetTextRenderMode")]
    public static partial int GetTextRenderMode(IntPtr textObject);

    [LibraryImport(Library, EntryPoint = "FPDFPageObj_GetBounds")]
    public static partial int GetObjectBounds(IntPtr pageObject, float* left, float* bottom, float* right, float* top);

    [LibraryImport(Library, EntryPoint = "FPDFPageObj_GetMatrix")]
    public static partial int GetObjectMatrix(IntPtr pageObject, Matrix* matrix);

    [LibraryImport(Library, EntryPoint = "FPDFFormObj_CountObjects")]
    public static partial int CountFormObjects(IntPtr formObject);

    [LibraryImport(Library, EntryPoint = "FPDFFormObj_GetObject")]
    public static partial IntPtr GetFormObject(IntPtr formObject, CULong index);

    [LibraryImport(Library, EntryPoint = "FPDFImageObj_GetImagePixelSize")]
    public static partial int GetImagePixelSize(IntPtr imageObject, uint* width, uint* height);

    [LibraryImport(Library, EntryPoint = "FPDFImageObj_GetImageFilterCount")]
    public static partial int GetImageFilterCount(IntPtr imageObject);

    [LibraryImport(Library, EntryPoint = "FPDFImageObj_GetImageFilter")]
    public static partial CULong GetImageFilter(IntPtr imageObject, int index, byte* buffer, CULong length);

    [LibraryImport(Library, EntryPoint = "FPDFImageObj_GetImageDataRaw")]
    public static partial CULong GetImageDataRaw(IntPtr imageObject, byte* buffer, CULong length);

    /// <summary>The colour profile of an image; false without one. Sizes are C <c>size_t</c></summary>
    [LibraryImport(Library, EntryPoint = "FPDFImageObj_GetIccProfileDataDecoded")]
    public static partial int GetImageIccProfile(IntPtr imageObject, IntPtr page, byte* buffer, nuint length, nuint* needed);

    /// <summary>Gives an image other pixels (copied); it stays in its place</summary>
    [LibraryImport(Library, EntryPoint = "FPDFImageObj_SetBitmap")]
    public static partial int SetImageBitmap(IntPtr* pages, int count, IntPtr imageObject, IntPtr bitmap);

    [LibraryImport(Library, EntryPoint = "FPDF_CreateNewDocument")]
    public static partial IntPtr CreateDocument();

    [LibraryImport(Library, EntryPoint = "FPDF_ImportPagesByIndex")]
    public static partial int ImportPages(IntPtr destination, IntPtr source, int* indexes, CULong count, int at);

    [LibraryImport(Library, EntryPoint = "FPDF_SaveAsCopy")]
    public static partial int SaveCopy(IntPtr document, FileWrite* file, CULong flags);

    [LibraryImport(Library, EntryPoint = "FPDFText_LoadPage")]
    public static partial IntPtr LoadTextPage(IntPtr page);

    [LibraryImport(Library, EntryPoint = "FPDFText_CountChars")]
    public static partial int CountChars(IntPtr textPage);

    [LibraryImport(Library, EntryPoint = "FPDFText_ClosePage")]
    public static partial void CloseTextPage(IntPtr textPage);

    [LibraryImport(Library, EntryPoint = "FPDF_GetMetaText")]
    public static partial CULong GetMetaText(IntPtr document, byte* tag, byte* buffer, CULong length);

    [LibraryImport(Library, EntryPoint = "FPDFBookmark_GetFirstChild")]
    public static partial IntPtr GetFirstChildBookmark(IntPtr document, IntPtr bookmark);

    [LibraryImport(Library, EntryPoint = "FPDFBookmark_GetNextSibling")]
    public static partial IntPtr GetNextSiblingBookmark(IntPtr document, IntPtr bookmark);

    [LibraryImport(Library, EntryPoint = "FPDFBookmark_GetTitle")]
    public static partial CULong GetBookmarkTitle(IntPtr bookmark, byte* buffer, CULong length);

    [LibraryImport(Library, EntryPoint = "FPDFBookmark_GetDest")]
    public static partial IntPtr GetBookmarkDest(IntPtr document, IntPtr bookmark);

    [LibraryImport(Library, EntryPoint = "FPDFBookmark_GetAction")]
    public static partial IntPtr GetBookmarkAction(IntPtr bookmark);

    [LibraryImport(Library, EntryPoint = "FPDFAction_GetType")]
    public static partial CULong GetActionType(IntPtr action);

    [LibraryImport(Library, EntryPoint = "FPDFAction_GetDest")]
    public static partial IntPtr GetActionDest(IntPtr document, IntPtr action);

    [LibraryImport(Library, EntryPoint = "FPDFDest_GetDestPageIndex")]
    public static partial int GetDestPageIndex(IntPtr document, IntPtr dest);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_CreateEx")]
    public static partial IntPtr CreateBitmap(int width, int height, int format, void* firstScan, int stride);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_FillRect")]
    public static partial int FillRect(IntPtr bitmap, int left, int top, int width, int height, CULong color);

    [LibraryImport(Library, EntryPoint = "FPDFBitmap_Destroy")]
    public static partial void DestroyBitmap(IntPtr bitmap);

    [LibraryImport(Library, EntryPoint = "FPDF_RenderPageBitmap_Start")]
    public static partial int RenderStart(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags, Pause* pause);

    [LibraryImport(Library, EntryPoint = "FPDF_RenderPage_Continue")]
    public static partial int RenderContinue(IntPtr page, Pause* pause);

    [LibraryImport(Library, EntryPoint = "FPDF_RenderPage_Close")]
    public static partial void RenderClose(IntPtr page);
}
