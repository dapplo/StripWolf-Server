# Dapplo.StripWolf.Barcodes

The comic barcode reader of [StripWolf Server](https://github.com/dapplo/StripWolf-Server), shared with the
[StripWolf](https://github.com/dapplo/StripWolf) app so both find the same ISBNs and UPCs. Native AOT and trimming safe, works on
Android and iOS (plain .NET, no other library).

```csharp
using StripWolf.Barcodes;
using StripWolf.Formats.Identifiers;
using StripWolf.Formats.Images;

// the pages' sizes find the back cover before a credit page a scanner added at the end; Candidates(pageCount) takes the last page
foreach (var number in BarcodePages.Candidates(pageShapes))         // back cover, front cover, pages 2 and 3
{
    LuminanceImage page = ...;                                     // 8-bit grey, longest edge >= ComicBarcodes.MinLongEdge if the scan has it
    if (ComicBarcodes.Find(page) is { } found)                     // or FindInPixels(bgra, width, height, 4)
    {
        // found.Code: 13 digits; found.Isbn: the ISBN-13 when it is one; found.AddOn: "00111" (issue 1 of a US comic)
        break;
    }
}
```

- EAN-13 only (UPC-A is read as EAN-13 with a leading 0); the check digit must be right.
- Rows over the whole page, then columns (codes printed sideways), each read in both directions; several must agree. Small, grey,
  thin and thick bars of real scans are read down to about 1.5 pixels per module.
- `ComicBarcodes.Version` changes whenever detection improves: store it with a "nothing found" result and read such pages again
  with a newer version.
- No image decoding: hand in greyscale (`LuminanceImage`) or BGR/BGRA pixels. `Isbn`, `Gtin`, `IssueCodes` and `IsbnText` (ISBNs in
  OCR or PDF text) are in [Dapplo.StripWolf.Formats](https://www.nuget.org/packages/Dapplo.StripWolf.Formats).
