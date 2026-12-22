# Dapplo.StripWolf.Formats

The comic file formats of [StripWolf Server](https://github.com/dapplo/StripWolf-Server) and the
[StripWolf](https://github.com/dapplo/StripWolf) app, in one place so both read the same files the same way. Pure .NET without
dependencies, Native AOT and trimming safe. Every parser treats its input as untrusted: no DTDs, bounded sizes and counts.

- `StripWolf.Formats.Metadata`: ComicInfo.xml (`ComicInfo`, `ComicInfoParser`, `ComicInfoWriter`, page types in
  `ComicInfoPages`, `ComicInfoRewriter.SetPageTypes` to change page types and keep the rest) and ACBF (`AcbfParser`, `AcbfDocument` with its ComicInfo mapping, `AcbfPages` to match pages to images,
  `AcbfRewriter`), with the panel frames of each page (`AcbfPage.Frames`, polygons in image pixels) for guided reading, and
  `AcbfWriter` for a minimal ACBF that holds pages and frames (recognized by `AcbfDocument.IsPanelDocument`, which gives no book
  metadata); `AcbfRewriter.ReplaceFrames` puts new frames into an existing document and keeps the rest. Details: [comicinfo.md](https://github.com/dapplo/StripWolf-Server/blob/main/docs/comicinfo.md),
  [acbf.md](https://github.com/dapplo/StripWolf-Server/blob/main/docs/acbf.md).
- `StripWolf.Formats.Catalogues`: what an online catalogue knows about a book (`BookRecord`), merging the answers of several
  (`BookRecordMerge`), which catalogues know an ISBN (`IsbnSourceGroups`), scoring title searches (`CandidateScorer`), and the
  interface of the client in Dapplo.StripWolf.Catalogues (`IBookCatalogues`).
- `StripWolf.Formats.Ocr`: which pages of a comic may hold the imprint with its ISBN and how a book is searched by OCR
  (`ImprintSearch`, `ImprintPages`, `TextPage`), for any text recognizer (`ITextReader`; the one StripWolf uses is in
  Dapplo.StripWolf.Ocr).
- `StripWolf.Formats.Containers`: `ComicContainerDetector` tells ZIP, RAR (4 or 5), 7-Zip, TAR, PDF, EPUB and standalone ACBF
  apart by their first bytes, not the extension, so a `.cbr` that is really a ZIP is opened as a ZIP.
- `StripWolf.Formats.Archives`: the types of a comic archive reader (`IComicArchive`, `ComicArchiveEntry`, `ArchiveLimits`, the
  `ArchiveException`s, `LimitedReadStream`, `FailedEntryStream`); the readers are in
  [Dapplo.StripWolf.Archives](https://www.nuget.org/packages/Dapplo.StripWolf.Archives).
- `StripWolf.Formats.Quality`: `CopyQuality.Measure` and `Compare`, the rough quality check of two copies of one book (median page
  resolution, then bytes per page at the same image type; fewer pages is never better), as `BookQuality` and `CopyComparison`.
- `StripWolf.Formats.Panels`: panels normalized to 0..1 of the page (`Panel`, `PanelPoint`), `AcbfPanels` between ACBF frames in
  pixels and panels (clamped, tiny frames dropped), `PanelCodec` for the compact text form (`x,y,w,h|x y x y ...;...`), and
  `PanelFilePage`/`PanelFileResult` for `CbzPanelWriter` in Dapplo.StripWolf.Archives.
- `StripWolf.Formats.Sorting`: `NaturalComparer` and `NaturalPathComparer`, the page order (page numbers in read progress
  depend on it, so the app and the server must sort alike).
- `StripWolf.Formats.Images`: `ImageHeaders` reads the type, width and height of JPEG, PNG, GIF, WebP, BMP and QOI images from
  their first bytes without decoding them; `PageMediaTypes` maps extensions and file signatures to media types; `CoverCrop`
  is a part of a cover page, and `CoverCrop.Automatic` finds the front cover of a wrap-around scan (back, spine and front side by side).
  `BookCovers` holds the rules for showing a cover as a 3D book: the back cover page (`BackCoverPage`; `BackCoverCandidates` finds it before pages a scanner added), the thickness from the
  page count (`Depth`), and a wrap-around scan split into front, spine and back (`SplitWrapAround`, `WrapAroundParts`).
- `StripWolf.Formats.Epub`: `EpubReader` tells a picture-book EPUB (each spine document one image) from a text book, lists its
  page images in spine order and reads the package metadata (`EpubReader.ToComicInfo`). No HTML engine, nothing rendered.
- `StripWolf.Formats.Naming`: names of comics without (or with an incomplete) ComicInfo.xml. `BookNameParser.Parse` reads series,
  number (with a value to sort by), title, publisher and year from a file name; `SeriesNameChooser.Choose` picks the nicest series
  title from a folder name (without collection status tags like `(ic) 1-12`, see `SeriesNameChooser.WithoutStatusTags`) and its books' names; `NamingRules` holds the number words ("Band", "Tome", "Vol.", "Deel") and spellings
  (`ue` for `ü`) of German, English, French and Dutch, all together by default. `UnicodeComposition` composes names typed on macOS
  (NFD) also where `string.Normalize` does nothing (invariant globalization). Details:
  [file-names.md](https://github.com/dapplo/StripWolf-Server/blob/main/docs/file-names.md).

Versioning: semantic versioning of the public API; a change in what the parsers return for the same file is at least a minor
version.
