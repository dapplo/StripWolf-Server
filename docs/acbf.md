# ACBF

[ACBF](https://acbf.fandom.com/wiki/Specifications) (Advanced Comic Book Format) is an XML format for comics. It describes the book
(title, series, authors with their roles, genres, characters, summary, publisher, ISBN, reading direction) and every page: its
image, its title, its frames (the panels, in reading order) and text layers in several languages. The StripWolf app uses the frames
for guided reading. ACBF comes in two forms, and the server reads both:

- **Inside an archive**: an `.acbf` file next to the page images of a CBZ, CBR, CB7 or CBT, pointing at them by relative path.
- **Standalone**: one `.acbf` file with every image embedded as base64 in its `data` section (`<binary id="…">`), pointed at as
  `#id`.

Code: `StripWolf.Formats/Metadata/AcbfParser.cs` (reading), `StripWolf.Formats/Metadata/AcbfDocument.cs` (model and ComicInfo mapping), `StripWolf.Formats/Metadata/AcbfPages.cs` (matching pages to
images), `StripWolf.Formats/Metadata/AcbfRewriter.cs` (copies with renamed images), `Files/Archives/AcbfBookArchive.cs` (a standalone document as an archive).

## Reading

The document is read with a hand-written `XmlReader` loop (Native AOT safe, no DOM, so a standalone file of hundreds of megabytes is
streamed). Elements are matched by local name, so ACBF 1.0, 1.1 and 1.2 (different namespaces) are all read. Untrusted input: DTDs
are refused (no entity expansion, no external entities), no resolver is used, texts are cut to 10 000 characters, lists keep 500
entries, at most 20 000 pages. An `.acbf` inside an archive is read up to 16 MiB; the shallowest one counts (like ComicInfo.xml).

The **pages** are the cover page (`book-info/coverpage`) followed by the body's pages, each with its first image. An href is matched
the way the StripWolf app does (`AcbfService.MapPages`): relative to the document's folder (percent-escapes decoded, `.` and `..`
resolved, case ignored), then relative to the archive root, then by a file name that is unique in the book. `zip:` and `http(s):`
images are not followed. Hrefs and ids are only compared with entry names, never used as paths.

## Metadata

Without a `ComicInfo.xml`, the ACBF document is the book's metadata: it is mapped to ComicInfo and from there goes everywhere
ComicInfo goes (`docs/comicinfo.md`: the same library switches `importComicInfoBook`/`Series`/…, locks and the `comicInfo` block).
**A `ComicInfo.xml` always wins**: with both, ACBF is not used for metadata or page order.

The **book's language** is the first text layer that is not drawn (`languages/text-layer show="False"`: its text is part of the
images), else the first text layer, else the language of the first title. Texts that exist in several languages (title, annotation,
keywords, page titles) are taken in that language, else the one without a language, else the first.

| ACBF | ComicInfo |
|---|---|
| `book-title` | `Title` |
| first `sequence` (`title`, text, `volume`) | `Series`, `Number`, `Volume` |
| second `sequence` | `AlternateSeries`, `AlternateNumber` |
| `author` by `activity`: Writer, Adapter, none → `Writer`; Artist → `Penciller` and `Inker`; Penciller, Inker, Colorist, Letterer, CoverArtist, Translator; Editor and Assistant Editor → `Editor`; Photographer, Designer, Other are not mapped | the role fields; the name is first, middle and last name, else the nickname |
| `genre` (underscores become spaces: `science fiction`) | `Genre` |
| `characters/name` | `Characters` |
| `annotation` (its `p` elements, one per line) | `Summary` |
| `keywords` | `Tags` |
| the book's language (above) | `LanguageISO` |
| `content-rating` | `AgeRating` (as written; Komga's age table maps only its own values) |
| `reading-direction` RTL / genre `manga` / LTR | `Manga` YesAndRightToLeft / Yes / No |
| `publish-info/publisher` | `Publisher` |
| `publish-info/publish-date` (`value` attribute, else the text: `yyyy-mm-dd`, `yyyy-mm` or a year) | `Year`, `Month`, `Day` (only the parts it says) |
| `publish-info/isbn` | `GTIN` (so `isbnSource` is `COMICINFO`) |
| `databaseref` of type URL (or an http(s) value) | `Web` |
| the cover page | `Pages`: `Type="FrontCover"` on its page |
| a page's `title` | `Pages`: `Bookmark` of its page |

`document-info`, `references`, `styles`, frames and text layers are not mapped to ComicInfo (frames are kept for readers, below,
and stored as the panels of the pages, `docs/panels.md`).

## Page order

- **Archive with an `.acbf` and no ComicInfo.xml**: the images the document lists come first, in its order (an image listed twice
  comes once), then the images it does not list, in natural order. With a ComicInfo.xml the order stays natural, because ComicInfo's
  `Pages` index the naturally sorted images. A document of only panels (one author `Unknown` without an activity and the genre
  `other`, as `AcbfWriter` writes it for the panel editor's "Save panels into the file" and the StripWolf app) gives neither
  metadata nor page order (`AcbfDocument.IsPanelDocument`); only its frames are read.
- **Standalone**: the embedded images the cover page and the body point at (`#id`), in that order; an image named twice is shown
  twice, as ACBF viewers do. When they name none, every embedded image is a page, in document order. Embedded files that are no
  images (fonts) are not pages.

## Standalone .acbf books

A standalone `.acbf` is a book like a CBZ: the scanner takes `.acbf` files (library switch `scanCbx`), its format is detected from
the content (an XML document whose first element is `ACBF`), its media type is `application/x-acbf+xml` (ACBF has no registered
type; `mediaProfile` is `DIVINA`, so Komga clients read it page by page) and the format is shown as "ACBF". Uploads take it too.

XML has no index, so reaching page *n* means reading the document from the start and decoding base64: like a solid archive, the
analysis reports it as `media.solid` and the server converts it **once** to a CBZ (`ConversionSources.Acbf`, `"ACBF"`): after a scan
(`ConvertOnScan`), when a reader opens it, or on request; into the cache, or, with the library option `convertToCbz`, stored in the
library's write folder (or its writable root) for the same book, exactly like PDFs and EPUBs (`docs/architecture.md`). Unlike solid archives this does not depend on `convertSolidArchives`. Once the
CBZ exists pages come from it; until then they are decoded from the document (`AcbfBookArchive`, one forward pass per page, memory
bounded to one buffer).

The CBZ holds the page images byte for byte as `0001.jpg` …, a `ComicInfo.xml` made from the book's metadata, and **`book.acbf`**:
a copy of the document without its `data` section and with every page's href changed to the page's name in the CBZ, so frames,
page titles and text layers survive and the StripWolf app's guided reading uses them after downloading the CBZ.

A standalone document without embedded images (its pages are separate files, e.g. an unpacked CBZ) is UNSUPPORTED (download only);
one that cannot be read is ERROR.

When a solid CBR or CB7 with an `.acbf` is converted, its `.acbf` (up to 16 MiB) is copied with the hrefs of its pages changed to
their new names in the same way.

## Not done yet

- The browser reader does not use the text layers (switching the language of speech bubbles). Frames are the panels of the
  reader's panel-by-panel mode (`docs/panels.md`).
- `zip:` hrefs (pages in another archive) and external URLs are not followed.
- An archive with a ComicInfo.xml **and** an `.acbf` uses neither the ACBF metadata to fill gaps nor its page order.
