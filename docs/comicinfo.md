# ComicInfo.xml

StripWolf Server reads every element of the [ComicInfo v2.1 schema](https://github.com/anansi-project/comicinfo) from a book's
`ComicInfo.xml` (`StripWolf.Formats/Metadata/ComicInfoParser.cs`: no DTD, at most 2 MiB, at most 20 000 `Page` elements,
`Page` attributes cut to 256 characters). What Komga maps goes where Komga puts it; everything else is kept as well, in
`book_comicinfo` (one row per book that has a ComicInfo.xml), the side tables `book_character`, `book_team`, `book_location`, and
the columns `page_type`, `double_page`, `bookmark` of `media_page`.

Without a ComicInfo.xml, an ACBF document (an `.acbf` in the archive, or a standalone `.acbf` book) is mapped to ComicInfo and
used in its place, with the same rules; a ComicInfo.xml always wins. See `docs/acbf.md`.

Rules:

- **When**: on every analysis (new or changed file) and every metadata refresh (`POST .../metadata/refresh`), if the library's
  "import ComicInfo book metadata" flag is on. With the flag off, or without a ComicInfo.xml, `metadata.comicInfo` is `null` and the
  pages carry no ComicInfo data.
- **Komga fields** follow Komga's rules and locks: a field locked by a manual edit is never overwritten.
- **The `comicInfo` block is read-only**: no locks, not patchable (`PATCH /api/stripwolf/v1/books/{id}/metadata` ignores a `comicInfo`
  property); it is replaced as a whole whenever the file's ComicInfo is read, so it always says what the file says.
- **Bounds** (untrusted input): text values are trimmed and cut (500 characters; Notes, Review, ScanInformation 10 000), lists keep
  200 distinct entries (case-insensitive), a community rating outside 0..5 is dropped, declared page dimensions outside
  1..100 000 are ignored. The values mapped like Komga are bounded the same way (a deviation: Komga stores them whole): title,
  number, series, publisher and each author, tag and genre 500 characters, the summary 10 000, 200 authors per role, 200 tags,
  200 genres; one book names at most 50 collections (`SeriesGroup`) and 50 read lists (`StoryArc`), so a crafted file cannot
  create thousands.
- **Pages**: `Image` is the 0-based index into the archive's naturally sorted image list, which is the server's page order, so page
  number = `Image` + 1. A `Page` without a numeric `Image`, with an index outside the book or repeating an index (the first one
  wins) is ignored. `Type` is a space separated list (`xs:list`): entries are matched case-insensitively to the enumeration
  (FrontCover, InnerCover, Roundup, Story, Advertisement, Editorial, Letters, Preview, BackCover, Other, Deleted), unknown ones
  are dropped, duplicates removed, and the canonical names are stored separated by single spaces.

| ComicInfo element | Stored in | Exposed as | Used for |
|---|---|---|---|
| `Title` | `book_metadata.title` | `metadata.title` | book title, full-text search |
| `Series` | series title (most frequent of the books; Komga's volume rule) and `book_comicinfo.series` | `series.metadata.title`, `metadata.comicInfo.series` | series title |
| `Number` | `book_metadata.number`, `number_sort` | `metadata.number`, `numberSort` | book order |
| `Count` | `series_metadata.total_book_count` (highest) and `book_comicinfo.count` | `series.metadata.totalBookCount`, `metadata.comicInfo.count` | "complete" series condition; book details |
| `Volume` | series title suffix ("Series (2)") and `book_comicinfo.volume` | `metadata.comicInfo.volume` | series title; book details |
| `AlternateSeries`, `AlternateNumber` | read list membership and `book_comicinfo.alternate_series`, `alternate_number` | read lists, `metadata.comicInfo.alternateSeries`, `alternateNumber` | read lists; book details |
| `AlternateCount` | `book_comicinfo.alternate_count` | `metadata.comicInfo.alternateCount` | book details |
| `Summary` | `book_metadata.summary` | `metadata.summary` | book page |
| `Notes` | `book_comicinfo.notes` | `metadata.comicInfo.notes` | book details |
| `Year`, `Month`, `Day` | `book_metadata.release_date` | `metadata.releaseDate` | release date conditions and sorts |
| `Writer`, `Penciller`, `Inker`, `Colorist`, `Letterer`, `CoverArtist`, `Editor`, `Translator` | `book_author` (roles writer, penciller, inker, colorist, letterer, cover, editor, translator) | `metadata.authors` | author condition, full-text search, book and series page (each name links to all books of that person). Notes catalogues put into names are left out: `... Franquin`, `Adam Kubert [10434]`, `Bruno (strips) Marchand` (`CreatorNames`, Formats) |
| `Publisher` | `book_metadata.publisher` (the book's own, lockable) and `series_metadata.publisher` (most frequent) | `metadata.publisher` (StripWolf API), `series.metadata.publisher` | publisher filters, book page (links to all books of the publisher); see "Publisher" below |
| `Imprint` | `book_comicinfo.imprint` | `metadata.comicInfo.imprint` | book details |
| `Genre` | `series_genre` (union, lower case) | `series.metadata.genres` | genre filter |
| `Tags` | `book_tag` (lower case) | `metadata.tags` | tag condition, full-text search |
| `Web` | `book_link` (http/https only, at most 50) | `metadata.links` | book page links |
| `PageCount` | `book_comicinfo.page_count` | `metadata.comicInfo.pageCount` | book details when it differs from the counted pages (`media.pagesCount` is what the server counted) |
| `LanguageISO` | `series_metadata.language` (normalized BCP 47) and `book_comicinfo.language_iso` (as written) | `series.metadata.language`, `metadata.comicInfo.languageIso` | language filter |
| `Format` | `book_comicinfo.format` | `metadata.comicInfo.format` | book details |
| `BlackAndWhite` | `book_comicinfo.black_and_white` (`Yes`/`No`/`Unknown`) | `metadata.comicInfo.blackAndWhite` | book details |
| `Manga` | the book's own reading direction (`No` → LEFT_TO_RIGHT, `YesAndRightToLeft` → RIGHT_TO_LEFT, `book_metadata.reading_direction`, lockable), the series reading direction (the most frequent of its books') and `book_comicinfo.manga` (raw) | `metadata.readingDirection` (StripWolf API), `series.metadata.readingDirection`, `metadata.comicInfo.manga` | reader direction (the book's own, else the series'); book details |
| `Characters` | `book_character` | `metadata.comicInfo.characters` | `character` search condition, full-text search, book details (links to the search) |
| `Teams` | `book_team` | `metadata.comicInfo.teams` | `team` search condition, full-text search, book details (links) |
| `Locations` | `book_location` | `metadata.comicInfo.locations` | `location` search condition, full-text search, book details (links) |
| `MainCharacterOrTeam` | `book_comicinfo.main_character_or_team` | `metadata.comicInfo.mainCharacterOrTeam` | book details |
| `ScanInformation` | `book_comicinfo.scan_information` | `metadata.comicInfo.scanInformation` | book details |
| `StoryArc`, `StoryArcNumber` | read lists (one per arc, numbered) and `book_comicinfo.story_arc`, `story_arc_number` (raw) | read lists, `metadata.comicInfo.storyArc`, `storyArcNumber` | read lists, full-text search (arc), book details |
| `SeriesGroup` | collections and `book_comicinfo.series_group` (raw) | collections, `metadata.comicInfo.seriesGroup` | collections; book details |
| `AgeRating` | `series_metadata.age_rating` (minimum age, highest of the books) and `book_comicinfo.age_rating` (as written) | `series.metadata.ageRating`, `metadata.comicInfo.ageRating` | age restrictions, age filter |
| `CommunityRating` | `book_comicinfo.community_rating` (0..5) | `metadata.comicInfo.communityRating` | book details |
| `Review` | `book_comicinfo.review` | `metadata.comicInfo.review` | book details |
| `GTIN` | `book_metadata.isbn` (only a valid ISBN, as ISBN-13; `isbn_source` `COMICINFO`) and `book_comicinfo.gtin` (as written) | `metadata.isbn`, `metadata.isbnSource`, `metadata.comicInfo.gtin` | full-text search (also by ISBN with hyphens or as ISBN-10); book details when it is not the ISBN. A book without `GTIN` may get its ISBN from the barcode on its last page instead (`importBarcodeIsbn`, `isbn_source` `BARCODE`; `docs/architecture.md`, "Barcodes"); a book with any `GTIN` is not searched. A `GTIN` that is not an ISBN groups duplicates (`GTIN` groups of `GET admin/duplicates`, `book_gtin`) |
| `Pages/Page@Image` | the page number (Image + 1) | `GET /api/stripwolf/v1/books/{id}/pages` (`number`) | mapping of the attributes below |
| `Pages/Page@Type` | `media_page.page_type` (normalized, space separated) | `PageDto.type` | cover (first `FrontCover`, else the first page the reader does not skip); the browser reader skips `Deleted` pages and, with "skip advertisements" (on by default), `Advertisement` pages, and the 3D book takes none of them for its back cover; thumbnail labels; `pageType` search condition |
| `Pages/Page@DoublePage` | `media_page.double_page` | `PageDto.doublePage` | browser reader: a declared double page is shown alone in double-page mode (else a landscape page is) |
| `Pages/Page@Bookmark` | `media_page.bookmark` | `PageDto.bookmark` | browser reader: bookmark list (toolbar, key B) and marks on the page slider |
| `Pages/Page@ImageWidth`, `ImageHeight` | `media_page.width`, `height`, only where the server measured none | `PageDto.width`, `height` | page layout |
| `Pages/Page@ImageSize` | not stored (the archive's own entry size is used) | `PageDto.sizeBytes` is the archive's | - |
| `Pages/Page@Key` | not stored (no known use) | - | - |
| `PageProgressionDirection` (not in the schema; some tools write it) | not stored (`Manga` gives the direction) | - | - |

A page type or double-page flag set in the panel editor (`page_edit`, `docs/panels.md`) wins over `Page@Type` and `Page@DoublePage`
and is written into the file's ComicInfo.xml when the panels are saved into it.

Page numbers are never changed by ComicInfo: a `Deleted` page stays in the page list, so page *n* is the same image for every
client (StripWolf, Komga clients, the browser), and read progress stays comparable.

## Publisher

A long series can change its publisher (Storm: Oberon, later the Don Lawrence Collection), so a book keeps its own, from its
ComicInfo.xml, a catalogue (docs/isbn-lookup.md) or an edit. The publisher that applies to a book, in the searches, on the book page and in
files the server writes: the book's own; without one, or when a person edited the series' publisher but not the book's, the series'
(`BookPublisher`, Domain). Books scanned before the server kept it got it from the catalogue answers the server had stored; those with a
ComicInfo.xml get it with "Refresh metadata".

## Generated ComicInfo.xml

A CBZ that the server makes from a solid RAR or 7z archive keeps the archive's own ComicInfo.xml byte for byte (its `Pages` indices
still fit: the page images keep their order). A CBZ that the server makes from a PDF or comic EPUB, or from a solid archive without
a ComicInfo.xml (`docs/stripwolf-api.md`, "CBZ from PDF and EPUB") gets a ComicInfo.xml written by `StripWolf.Formats/Metadata/ComicInfoWriter.cs`, in schema order: `Title` (for a PDF whose book title is still the file name: the
PDF's `/Title`; usually the scan has filled the book title from it already, docs/architecture.md, "PDF metadata"), `Series`, `Number`, `Summary` (else the PDF's `/Subject`), `Notes` ("Converted by StripWolf Server from PDF",
"EPUB", "a solid RAR archive", "a solid 7z archive", "a RAR archive", "a 7z archive" or "a TAR archive"), `Year`/`Month`/`Day`, the author roles (`Writer` defaults to the PDF's `/Author`), `Publisher`, `Genre`, `Tags` (else the
PDF's `/Keywords`), `Web`, `PageCount`, `LanguageISO`, `GTIN`, `Manga` (`YesAndRightToLeft` for a right-to-left series) and
`Pages`: the page the cover is made from is `FrontCover` unless the book says otherwise, page types and double pages as stored, and the PDF's
outline (bookmarks) as `Bookmark` on the page each entry points to. EPUB metadata (OPF) is read as if it were a ComicInfo.xml:
`dc:title` → `Title`, `dc:creator` by MARC relator (`aut` → `Writer`, `art`/`ill` → `Penciller`, `clr` → `Colorist`, `cov` →
`CoverArtist`, `edt` → `Editor`, `trl` → `Translator`), `dc:publisher`, `dc:language`, `dc:date`, `dc:description`, `dc:subject`
→ `Tags`, an ISBN identifier → `GTIN`, `calibre:series`/`belongs-to-collection` → `Series` with its index as `Number`, and a
right-to-left spine → `Manga`.

## ComicInfo.xml in downloads

A CBZ downloaded through the StripWolf API (`GET /api/stripwolf/v1/books/{id}/file`, the default download and `?rendition=cbz`)
carries what the server knows about the book in its ComicInfo.xml, also when it learned it after the file was made: a CBZ converted
from a PDF before a catalogue answered, details a person edited, a CBZ without any ComicInfo.xml. The file on disk is never changed;
`StripWolf.Server.Files/Archives/CbzComicInfoPatch.cs` puts the sent copy together from the file's own bytes: the entries as they are
(compressed or not), the old ComicInfo.xml entry cut out, the new one stored at the end, a new central directory. Only the central
directory and the old ComicInfo.xml are read, the length is known up front, so `Range` requests work. A ZIP this cannot patch safely
(ZIP64, data before the ZIP, entries that overlap, an encrypted, unreadable or too large ComicInfo.xml) is sent as it is.
`?rendition=original` and the Komga API (`/api/v1/books/{id}/file`, as Komga) always send the file byte for byte.

Which values go in (`StripWolf.Server.Application/Reading/DownloadComicInfo.cs`): the file's own ComicInfo.xml is the base and every
element it has stays as written (also unknown ones and `Pages`) unless the server's value differs **and** either the file has none or
the value is locked (a person edited it). A locked empty value removes the file's element. Values are compared the way a scan reads
them (tags and genres ignoring case, `Series` with `Volume`), so a scan of the download gives the same details again. The elements:
`Title` (not a title the scanner made from the file name), `Summary`, `Number`, `Year`/`Month`/`Day`, the author roles (as a whole),
`Tags`, `Web` (the links), `GTIN` (the ISBN; a `GTIN` that is no ISBN, such as a UPC, is never replaced or removed), `Publisher` (the one that applies to the book, see "Publisher"), and from the
series `Series`, `LanguageISO`, `Genre`, `Count`, and `Manga` from the book's own reading direction, else the series'
(only right to left, or a locked direction). Unlocked values
that differ from what the file says come from a library that does not import ComicInfo: the file's own values are kept. A CBZ without
a ComicInfo.xml gets one only when the server knows more than its file and folder names (number and series title). Element changes go
through `ComicInfoRewriter.SetElements` (Formats), which keeps the rest of the document and puts new elements in schema order.

## Writing details into the files

The server can also write those details into the files themselves, so a library keeps everything it knows when it moves to another
server or app (back to Komga, for example): the book's ComicInfo.xml then says what the server says, without the server.
`StripWolf.Server.Application/FileDetails/FileDetailsService.cs`, on three ways:

- **One book**: "Write details to file" on the book page (admins), `POST /api/stripwolf/v1/admin/books/{id}/file-details`
  (`docs/stripwolf-api.md`). `GET` on the same path says whether the file can take them and which elements it lacks; the button
  shows only when it lacks some, and asks before it writes.
- **A series**: "Write details to files" on the series page, `POST /api/stripwolf/v1/admin/series/{id}/file-details`: every book of the
  series, in the background (a task that survives a restart).
- **By itself**: the library option `writeDetailsToFiles` (library editor: "Write details into the files by itself", **off by
  default**, with a warning: it changes the comic files). Every 10 minutes (and at every start) a run looks for the books whose details
  or series details changed since their file was last compared with them (edits, catalogue lookups, scans) and writes what their files
  lack, at low priority, one book at a time, pausing with the background work and while someone reads. A book whose file cannot take
  them is not looked at again until its details change.

Which values go in is the rule of the downloads above: what the file lacks, and what a person locked; the file's own values stay
(unknown elements and `Pages` too). Only the ComicInfo.xml entry changes: the CBZ is put together as for a download
(`CbzComicInfoPatch`: every other entry is copied byte for byte, compressed or not) into a hidden temp file in the same folder, flushed
and renamed over the file (`LibraryFiles.Replace`), so a failure leaves the file as it was. One file is written at a time.

Which file: a CBZ where the server may change files (in the library's write folder, or anywhere in a library whose root is
writable). Another format (PDF, EPUB, RAR, 7z) is never changed: when its library converts to CBZ, the details go into the CBZ the
server keeps of it in the write folder (`CONVERTED`); when that CBZ is not made yet, writing one book starts its conversion, which writes
the details anyway (`CONVERT`, `CONVERTING`). A CBZ of a read-only library without such a folder (`READ_ONLY`), a book of another format
whose library does not convert (`FORMAT`), and a ZIP the patch cannot change safely or a ComicInfo.xml it cannot read
(`UNSUPPORTED`) stay as they are.

**The same book afterwards**: a written CBZ is not a new or replaced book. The book keeps its id, reading progress, lists and edited
details, and its file hash: `fileHash` (both APIs) stays the hash from before the server's first write (table `book_file_write`,
`content_hash`), so the StripWolf app, which compares `fileHash` to notice a replaced file, keeps syncing its reading progress, and the
duplicates still match the book. The book takes the file's new size and time at once, so a scan sees no changed file and no new
analysis runs. The table also keeps the written file's hash (`written_hash`): when the file is hashed again later (a new analysis, a
move), that hash, or one of an earlier version, keeps the book's; any other hash means someone else replaced the file, and the book takes it as usual. A file the
server wrote and then found under a new path (a move) is matched by that hash too, as is an upload of it (`uploads/check`). The
hashes of earlier writes are kept as well (`docs/data-layer.md`, "Checksums of a book"). When the
library imports ComicInfo, the ComicInfo values the book's details do not hold (`Count`, `LanguageISO`, `GTIN`, `Manga`) are stored
as the file has them now. Saving panels into the file (`docs/panels.md`) records its writes the same way.

Not done yet: writing into a CBZ that the patch cannot change (a full repack would be needed), and the values a library that does not
import ComicInfo holds differently from the file (they are left as the file has them, as in downloads).

