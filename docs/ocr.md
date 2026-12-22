# ISBNs from imprint pages (OCR)

Library option `importOcrIsbn` (browser: "ISBN from the imprint page (text recognition)", **off** by default). Books that still
have no ISBN after the barcode search get the one printed on their **imprint page**: the page of small print near the front (or the
back) with the publisher, the credits, the copyright and "ISBN 978-…". Many scans have no back cover, or a back cover without a
readable barcode, but they do have that page. Code: `StripWolf.Formats/Ocr/` (which pages, the
text page test, the order and the end of a book's search: `ImprintSearch`) and `StripWolf.Ocr` (the models on ONNX Runtime:
`PageTextReader`), both shared with the StripWolf app ([packages.md](packages.md)); `Application/Ocr/` (`OcrService`, the background
task, over the shared `TextSearch` of `StripWolf.Helpers`, and the port `ITextRecognition`), `StripWolf.Server.Ocr` (the adapter: `OcrEngine`),
`Persistence/Repositories/OcrRepository.cs`.

It is off by default because it costs processor time: about a second per page of text on a desktop processor with one thread,
several seconds on a small NAS, and about 150 MB more memory for the minutes it runs (given back afterwards). Nothing leaves the server: the text is read locally.

## How it works

The recognition follows RapidOCR (the Python OCR pipeline around Baidu's PaddleOCR models), as Greenshot's RapidOCR plug-in ported
it to C# (Greenshot, `Greenshot.Plugin.RapidOcr`, GPL-3.0 like this project; RapidOCR's steps are Apache-2.0):

1. **Which pages.** `ImprintPages.Candidates`: the pages after the cover (pages 2 to 13), then the last three pages before the
   back cover, nearest to it first. German and Dutch albums have the imprint on page 2 to about 6, French albums often on the last
   inner page. The front cover is left out. The **back cover** (the last page, or the page before the ones a scanner added: "Added pages" below) comes last, and only when none of these pages
   had an ISBN: it is read as a whole, without the text page test (it is a picture), for the numbers printed under a barcode that
   the barcode search could not read (search version 2, `ImprintPages.Version`). It costs one OCR run of the whole page: about
   0.85 s for a 1517 × 1600 scan on the 4-core VM, against about 0.05 s for the barcode search of the same page.

   **Learned order** (`ImprintPageOrder`): every find stores its page, so each library learns where its ISBNs are. A find is
   counted as a slot: from the front (page 2, 3 …, for the front candidates) or from the back (1: the last inner page, 0: the back
   cover). Once a library has `ImprintPageOrder.MinFinds` (50) finds, its pages, the back cover included, are tried by how often
   their slot held the ISBN, most often first (ties keep the fixed order above); a library of French albums then reads the last
   inner page first, a Dutch one page 4, and a library whose ISBNs are mostly under the barcode the back cover. The same pages are
   read as before, only in another order, so the order never finds less; it saves OCR runs on the books that have an ISBN (and the
   `MaxTextPages` limit then spends its pages on the likely ones; the back cover is not counted in it, and is still read as a
   whole page without the text page test). The order is worked out at the start of each run from the stored finds; the Server page shows it per
   library ("Where the OCR finds ISBNs", `GET admin/ocr/page-order`).

   **Added pages.** Many scans end with a page the scanner added (a credit, often a landscape picture) after the real back cover.
   The back cover is found by the rule the barcode search uses too (`BookCovers.BackCoverCandidates`, see "Barcodes" in
   `docs/architecture.md`), and the plan is that of a book which ends there; the pages after it are read as a whole too, last.
   Search version 7 (`ImprintPages.AddedPagesVersion`, after Robin's Cyann 1, 2026-12-22) added this and reads again only the books
   whose last page is marked or has another shape than page 1.
   In the learned order, a find on such a back cover is counted by its page number in the file, so as the last inner page.

   **Solid archives.** A solid RAR or 7z without a converted CBZ gives its pages only in archive order, so the pages of the plan
   that still have to be read are fetched in one pass for the front pages and one for the back pages (`PagesAhead`, see "Solid
   archives" in `docs/architecture.md`). The order in which the pages are tested stays the plan's.
2. **Text pages only.** `TextPage.Measure` decodes each page small (longer edge at least 400 px, a JPEG through the scaled IDCT)
   and looks at it in 16 × 16 px tiles: a page of text only is at least 80 % plain paper, at most 15 % ink, at most 6 % of its tiles
   are mostly ink or grey (a small logo or vignette is fine, a panel is not), and at least 4 tiles have some ink (not a blank page).
   The paper may be of any shade, so light text on a dark page works too. The page's outer 4 % are left out (a scanner's dark edge).
   **One picture beside the text** is allowed (search version 6, after Robin's Aglaya 2, 2026-12-19: a photo of the two authors
   above their biographies and the imprint with "ISBN 90 343 2266 1"): when the page fails as a whole, the largest group of
   mostly-ink tiles that touch at their sides is taken as a picture if its bounding box covers at most half the page and the
   tiles fill at least 70 % of it (panels with white gutters fill less, and a second picture stays in the count); the rest of the
   page must then pass the same test, with at least 30 tiles with some ink (a caption under a drawing is no imprint). On 360 real
   pages from Robin's libraries (the first five and last four pages of 40 books) this let 11 more pages through: mostly title
   and imprint pages with a picture (Agatha Christie 5 page 2 holds its imprint beside a portrait), a few pages of art with some
   text, each costing one OCR page for nothing.
   This costs a few milliseconds per page; only pages that pass are read by OCR.
3. **Find the lines.** The detection model (PP-OCRv6 small, 8-bit) sees the page at up to 1280 px on its longer side (`StripWolf:Ocr:DetectionSide`) and gives a
   probability per pixel of being text; `TextLineFinder` turns it into line boxes as PaddleOCR's DB post-processing does
   (threshold 0.3, connected areas, mean probability at least 0.5, each box grown by area × 1.6 / perimeter). Upright boxes only:
   an imprint page is not rotated, and a slightly skewed scan still fits.
4. **Read the lines.** Each box is cut out of the page at its own resolution, scaled to 48 px high, and read by the recognition
   model (PP-OCRv6 tiny, CTC), six lines per run; lines whose characters are on average less likely than 0.5 are dropped.
5. **Find the ISBN.** `IsbnText` looks for runs of 10 to 13 digits with hyphens, spaces or dots, reading the usual OCR confusions
   inside a run (`O`/`o` as 0, `I`/`l`/`|` as 1, `S` as 5, `B` as 8, `Z` as 2). A run counts when it is a valid ISBN-13 with 978 or
   979, or a valid ISBN-10 (converted to ISBN-13). The number is what counts; the label only helps:
   - A valid ISBN-13 is taken with or without "ISBN" in front of it: 978/979 and the check digit together are rare enough.
   - An ISBN-10 is taken only after a label: one in eleven of all ten-digit numbers (a phone number) has a fitting check digit.
     On the back cover a bare ISBN-10 with hyphens counts too, as printed under the barcode ("90-6969-345-3"); OCR reads those
     numbers well, while the 13 digits beside the bars come out garbled.
   - Labels are "ISBN", "ISBN-13:", "ISBN 10", also as a box of their own left of the number, and with the edition in brackets or
     in up to three words before a colon ("ISBN (PDF):", "ISBN der Printausgabe:").
   - Several different ISBNs on a page choose in this order: a printed edition before a digital one (the label or the words in
     front of the number name "PDF", "E-Book", "eISBN", "EPUB", "digital", "Kindle", "numérique"), a labelled one before a bare
     one, then the first in reading order (the imprint of the book itself comes before the ones of other editions). A digital
     album (Splitter's PDFs print "ISBN (PDF): …" above "ISBN der Printausgabe: …") so gets the print ISBN, which the catalogues
     describe best and paper scans of the same album carry (Robin's choice, 2026-12-18).
   - The page's other ISBNs are kept as the book's other ISBNs (`book_isbn`): the lookup tries them and keeps the one the
     catalogues know best, the duplicates match them (`docs/isbn-lookup.md`, "Several ISBNs").
   - Search version 4 (`ImprintPages.Version`) made the number count without a label and added the edition labels: before it,
     a page with two such ISBNs gave none, so books without an ISBN are read again.
   - Search version 5 reads layouts found in Robin's Dutch albums: "ISBN" as a line of its own above a number that starts with a
     colon ("ISBN" / ":90-5033-018-5"), a word after a slash and a full-width colon ("ISBN/CIP：90-6793-582-4"), and a number run
     straight into the word before it ("ISBN SOFTCOVER9789088862847", "ISBN9050560148"). A run glued to a word is taken only
     with real digits (a confusable letter there is the end of the word), as an ISBN-13, or as an ISBN-10 when the word is "ISBN".
6. At most `StripWolf:Ocr:MaxTextPages` (3) text pages per book are read; the search stops at the first page with an ISBN.

The ISBN is stored like the barcode's (`metadata.isbn`, ISBN-13) with `isbnSource` `OCR`, only while the book has no ISBN and it
is not locked; a later barcode, ComicInfo or edit is never overwritten by it. `book_ocr` keeps, per book, the file state and reader
version it searched, the result (`FOUND`, `NONE`: text pages read, no ISBN; `NO_TEXT_PAGE`: none of the pages looked at holds only
text; `FAILED`: a page could not be read), the page and the line the ISBN was read from, the text pages read and the seconds it
took, the pages it read (`read_pages`: the text pages and the covers read whole, in the order read) and could not read
(`failed_pages`), and the barcode number found as text (`code`, `code_page`, next section).

### What is kept

A search by a new version must not cost a pass over the whole library again (search versions 2 to 6 came within six days in
December 2026, and each read every book without an ISBN again: about 4 seconds per book, two days for 40,000 books). So every
search keeps what it learned per page in `book_ocr_page`, for the file state of the book's `book_ocr` row:

- **The lines of each page the OCR read** (text pages and the covers read whole), as text, zlib-compressed, with
  `ImprintPages.ReadVersion`: the version of how a page becomes lines (the models, the detection and recognition, the closer look at
  an add-on). An imprint page of 3 KB of text takes about 1 KB; the covers of a comic a few hundred bytes.
- **The pages the text page test turned down**, with `TextPage.Version`.

The next search of the book (`OcrService.ScanAsync`) asks for them first (`IOcrRepository.GetPagesAsync`): a page read before
gives its lines again, a page turned down is not tested again, and the file is opened only for pages no search looked at. What the
versions mean:

| Raise | When | What the next search costs |
|---|---|---|
| `ImprintPages.Version` | Other rules for finding an ISBN or a barcode number in the lines, other candidate pages, another order | A pass over the database for books read before; only new candidate pages are read from the files |
| `TextPage.Version` | The text page test lets other pages pass | The pages turned down before are decoded small and tested again; those that pass now are read by OCR |
| `ImprintPages.ReadVersion` | The same page would give other lines (new models, another detection) | Every page is read again |

"Read again" on the book page (below) forgets what was kept and reads the file. A changed file drops its kept pages with the next
search. Books searched before this existed have nothing kept: they are read from their files once more by the next search version,
and keep their pages from then on. The time of a search that builds on kept pages is added to the book's earlier time, so
"What the OCR costs" stays what a book cost in all.

### A book's search

The book page shows admins what the OCR did with the comic ("Imprint OCR", `GET admin/books/{id}/ocr`): the result, the pages it
read and could not read, when, and how long it took, so one can see why a comic with a readable ISBN has none (Robin's Adrianus 2,
2026-12-18: page 4 holds "ISBN 9050560148", which the same search reads on any other machine). "Read again"
(`POST admin/books/{id}/ocr`) forgets the stored search and reads the book once more at once, on the quick lane ahead of the
background work and also while it is paused (`ReadBookIsbnTextTask`, `docs/architecture.md`); the row shows "waiting" or "being
read" meanwhile and the result afterwards, and a found ISBN is looked up in the catalogues like any other. It is
offered while the library searches with OCR and the book has no ISBN of its own (none, or one picked from a catalogue search, and
not locked), since a search never replaces any other ISBN. Searches stored before the page lists were kept show no page numbers.

## Finding UPCs

US comics have no ISBN: their barcode is a UPC-A with a 5-digit add-on (issue, cover, printing), the number the duplicates
(`docs/architecture.md`, "Duplicates") and the UPC lookup at Metron (`docs/isbn-lookup.md`, "UPC lookup") need. The barcode search
reads it from the bars (back cover, front cover, pages 2 and 3, in any direction); the OCR reads the digits printed with it, so
that a barcode the barcode search could not read (too small, blurred, damaged) is not lost. Search version 3
(`ImprintPages.Version`); added after Robin asked "else we are losing valuable information".

- **Which pages.** Only the pages a barcode is printed on (`BarcodePages`: the covers and pages 2 and 3), so that other numbers
  of a comic are never taken for a UPC. The pages the ISBN search reads anyway (the back cover, pages 2 and 3 when they are text
  pages) cost nothing more. The **front cover** is read as a whole at the end, but only when the book got no ISBN and the barcode
  search found no barcode at all in it (one OCR page, about 1 s on the 4-core VM), and only when something on it may be the bars of
  a barcode (`BarcodeBox.MayShow`, under 1 ms). On 441 front covers of Robin's server with a code (17 of them only the OCR can
  read) that is always so; of 154 covers without one it skips 86 (`docs/benchmarks.md`, "Barcodes"). A code with its add-on ends
  the search.
- **Sideways.** UPC boxes on covers are often printed sideways. The reader reads every box that is at least 1.5 times as high as
  wide (RapidOCR's rule) turned both ways and upright, and keeps the most likely reading (`PageTextReader.SidewaysRatio`): a few
  short extra lines per page, no orientation model.
- **The rules** (`IssueCodeText`, in the Formats package): a run of 12 digits (UPC-A, often grouped "7 59606 04202 9") or 13 (an
  EAN-13 that is no ISBN), with the same OCR confusions as ISBNs and a valid check digit. The add-on is a line of exactly five
  digits (a quiet zone mark ">" allowed) at most three lines away, or five digits right after the code on its line. A code with an
  add-on wins; several different codes without one count as none. The add-on's own checksum is only in its bars, so the OCR
  cannot check it; a code without an add-on is stored but groups no duplicates and is not looked up (`Gtin.DuplicateKey`).
- **A closer look** (`IssueCodeZoom`). The digits under the bars are a few pixels high, too small for the detection, which sees a
  page at 1280 px at most; the add-on is printed larger and is found. When a page has an add-on line but no code with it, the
  part around it (3.5 times its length every way) is cut out, enlarged until the add-on is about 90 px high (at most 5 times, at
  most 1280 px) and read again.
- **Completed from the series.** On Robin's real UPC boxes (`Fixtures/front-cover-upc.png`, `indicia-upc.png`) the OCR reads the
  add-on and the ten digits under the bars well, but not the two small digits outside them (number system and check digit),
  which are a third smaller and separate. Every issue of a series has the same twelve digits (only the add-on differs), so ten
  digits that match the middle of exactly one UPC already known in the library (from the barcode search, ComicInfo or an earlier
  OCR find with add-on: `KnownUpcs`, `IOcrRepository.KnownUpcsAsync`) are completed from it, when an add-on was read with them.
  A series of which no issue has a readable barcode stays without.
- **Stored** in `book_ocr.code` (13 digits, a space, the add-on, as `book_barcode.code`) and `code_page`, and in `book_gtin` with
  the source `OCR`: duplicates group it (shown "from text recognition"), "Find books" finds it with `upc`, and the ISBN lookup asks
  Metron for it when the library looks up details. The book page shows it as the book's barcode ("read by text recognition") when
  the barcode search read none (`GET admin/books/{id}/barcode`, `source` `OCR`). A changed file is searched again and loses the
  old code.
- **Counted**: the scan panel shows the UPCs found by the barcode search and by the OCR next to the ISBNs (`barcodesUpcs`,
  `ocrUpcs` in `ScanProgressDto`), "What the OCR costs" a column of UPCs per result (`upcs`).

## Close-up of a barcode

Some barcodes cannot be read as bars: too blurred, cut off, or broken in the scan (Robin's Echo 03, 2026-12-22: two of the 59 bars and
gaps are missing), while the digits under them are fine, only too small or printed sideways for the text detection of a whole page. The
barcode search notes the first page that shows such a barcode (`book_barcode.unread_page`, found by `BarcodeBox`), and the OCR
starts with it (search version 8, `BarcodeCloseUp`):

- The part around the bars is cut out, turned upright and enlarged to about 5 pixels per module, so the digits are about 40 pixels
  high. Upside down (or the other way sideways) is tried when it gives nothing.
- The bars are taken out first: every dark line longer than a digit is high. The long guard bars between the digit groups are
  read as a 1 otherwise. The groups on one line are joined to one number.
- A number (an ISBN, a UPC or another EAN-13, with a valid check digit) counts when it is read at two sizes of four; a digit lost
  at one size is mostly read at another.

When it gives an ISBN, or a UPC with its add-on, no other page is read; otherwise the search goes on as usual. On 77 back covers
with a readable barcode (used as the truth, bars not read) the close-up gives the barcode's ISBN on 66, reading the whole page
on 51, in 0.4 s instead of 0.5 s; on three more it reads the Dutch ISBN printed above another edition's barcode, which is
right. Of 97 covers version 6 of the barcode reader could not read, 19 show a barcode-like area; the close-up reads 13 of them, one
of them wrong (a label at 1.8 pixels per module, two digits misread with a fitting check digit).

A new search version reads again only the books with an `unread_page` (`OcrRepository.Current`).

## When it runs

- **Which books**: like the barcode search (READY, in the catalogue, no ISBN, none locked, no ComicInfo `GTIN`), no code from the
  barcode search that names the issue (`UpcSql.BookHasCode`, the codes kept in `book_gtin`: a UPC, a magazine's press code or ISSN
  with its issue add-on, a shop's EAN-13; a US single issue carries no ISBN, its UPC is its number and the UPC lookup at Metron
  gives its details, and a German kiosk issue such as "4192225109951 10" is named by its press code and issue; reading their pages
  would cost hours for nothing, Robin 2026-12-19: "If there is a barcode, why should an imprint scan be done?"; such books are not
  counted in the OCR's progress either), and only after the
  barcode search is done with the book when the library reads barcodes (the barcode is cheaper and more reliable): done by the
  current barcode reader, so when `ComicBarcodes.Version` grows the books it retries wait for that retry first. Books whose
  barcode names no issue (a magazine's code without its add-on) are the OCR's too, so the OCR can count more books than the
  barcode retry. A
  book is read again only when its file changes, or when nothing was found and `ImprintPages.Version` grew (a UPC the OCR read
  itself counts as found here).
- **When**: a `ReadIsbnTextTask` per library, queued after each analysis that analyzed books, after the barcode search, when the
  option is switched on, and at startup. It is the queue's lowest tier, like the barcode search: it waits while
  conversions run, gives way as soon as another task is queued (and continues later), and pauses while someone reads. Within that
  tier it comes last: it starts only when no barcode search of any library waits and gives way to one queued meanwhile, so all
  barcodes are read first (about 0.05 s a book against 0.85 s for OCR). A found ISBN
  queues the ISBN lookup when the library has it on; the lookup runs on its own network lane beside the OCR, which never stops for it.
- **In which order** (`EvidenceOrder`): a code is printed in the books of a series or in none of them far more often than in
  some: on Robin's libraries about nine of ten ISBNs the OCR found were in a series where another book had an ISBN already (93 %
  of the English, 88 % of the Dutch, 89 % of the German finds). So a run reads the books of **series with a code** first (a book
  of the series has an ISBN that is not a guess from a title search, or a barcode number in `book_gtin`), then **three books of
  every other series** (its first, middle and last waiting book: a series that got its codes late shows them in the last one),
  then the rest. A find in one of those three moves the waiting books of its series to the front at once. Every book is still
  read, only the order differs: a run over a large library that takes days has found most of what there is to find in its first
  part, and the lookups of those ISBNs start that much earlier. A run that gives way starts again with the order worked out
  anew, so finds made meanwhile (the barcode search, ISBNs someone entered) count.
- **Books at the same time**: as many as the server setting `StripWolf:IdentificationSpeed` gives (`QUIET` one, `BALANCED` half
  the processors, `FAST` all but one; one while someone reads), but no more than one per 512 MB of memory the server may use
  after its first gigabyte, so a 2 GB container reads two books at the same time at most. Each book read at the same time has
  models and a page buffer of its own. Measured on 32 real comics (CBR, 4-core VM, the whole run with its start): 50.4 s with one
  book at a time, 26.4 s with two, 19.0 s with three; the server's peak memory was 600 MB, 834 MB and 903 MB.
- **Threads**: the decoding goes through the background image slots (readers first); the OCR itself runs on one background thread
  per book of low priority (nice 10). `StripWolf:Ocr:Threads` gives ONNX Runtime more threads for one page: faster, but those threads run at
  normal priority.
- **Memory**: the models are loaded when a run starts and unloaded when it ends (about 30 MB per book read at the same time). A page is decoded into one grey
  buffer reused for the whole run (one per book read at the same time) (about 3 MB for a 1600 × 2200 page; lines are cut from this 1600 px page, the detection model sees a smaller copy); the model inputs and outputs live in ONNX Runtime's native
  memory, and its memory arena gives its working memory back after every model run (`memory.enable_memory_arena_shrinkage`, memory
  patterns off: every page has another size). The working memory of a page has two parts:
  - the detection model's feature maps, which grow with the square of `DetectionSide`: about 120 MB at 1280 (70 MB at 960, 195 MB
    at 1600, 480 MB at 2560);
  - the recognition, which grows with the width of the lines it reads (about 11 MB per 1000 pixels of line, each line 48 pixels
    high). This is bounded whatever the page holds: a box longer than 64 times its height (small print across a spread, or a thin
    border on a cover taken for text and read sideways: 20 × 3000 pixels is a line 7,200 pixels wide) is read in pieces of 64
    heights that overlap by 16 (about 30 characters, so an ISBN with its label or a UPC with its add-on is whole in one piece), and
    a batch of lines reads at most 8,192 pixels of width together (6 short lines, or 2 of the longest pieces): at most about
    90 MB. Before, six such sideways boxes of a cover were read as one batch of six 7,200 pixel lines, about 550 MB at
    once, and more with a larger `DetectionSide`.

  As many pages are read at a time in the whole server as the search reads books (one with `QUIET`): an import or an upload that
  identifies a new file by OCR takes turns with the library's search per page, so their working memory adds up to no more than
  the setting allows. After each book (and when the models are unloaded) the freed
  native memory goes back to the operating system (`malloc_trim`), so the process does not creep up over a long run.
  Measured with the reader on generated pages (1280, one thread, 4-core VM; RSS 78 MB with the models loaded): every page, from a
  normal imprint (1988 × 2700) over a full page of small print, a 7000 × 10000 PNG scan and a 3190 px spread with lines across it
  to a cover with 12 lines of tiny print running down it, peaks at 204-217 MB (before: 215-412 MB); a run of 24 such pages stays
  at about 300 MB at most, about 190 MB between books (before: 470 MB and 380 MB). Reading is as fast as before (lines up to
  64 heights are read whole; a long line in pieces costs a fifth more for that line).
  1280 is the default because a slightly skewed test page loses lines at 1024 (the ISBN was still found on every test page).
  On a NAS with little memory, the OCR adds about 150 MB while it runs; it is off by default (library option), and `DetectionSide`
  960 saves another 50 MB at some risk for small print. Above 1600 it needs a lot more memory for little gain.

### What it costs

Every search stores how long it took and how many text pages it read (`book_ocr.seconds`, `pages`). The Server page adds them up per
library and result ("What the OCR costs", `times` of `GET admin/ocr/page-order`): books, text pages read, time in all and per
book. The time is the whole search of a book: reading the candidate pages from the file, the text page tests and the OCR. Books
with the result "No text page" had only their covers read by OCR, so their time per book is close to one or two OCR pages on this
machine plus the page reads; "Text read, no ISBN" books are the most expensive (up to `MaxTextPages` pages and the back cover).

Progress: counted with the library's last tracked task, else a task of its own of kind `OCR` (`ocrTotal`, `ocrDone`, `ocrFound` in
`ScanProgressDto`), for the whole library from the stored results like the barcodes, so a rescan or a moved file keeps them; the
library card says "Reading imprint pages (OCR): 12 of 40 books", and its ISBN row counts the books "from
imprint (OCR)" and those still to read (`booksIsbnOcrCount`, `booksOcrPendingCount` in `GET admin/libraries/stats`). "Find books" can
list the books by ISBN source `OCR`. The capability `ocrIsbn` is listed only when this server can run OCR.

## Models and platforms

| Part | Where | Size |
|---|---|---|
| ONNX Runtime 1.32 (`Microsoft.ML.OnnxRuntime`, MIT) | `libonnxruntime.so` / `onnxruntime.dll` / `libonnxruntime.dylib` next to the binary | 27 MB (linux-arm64), 35 MB (linux-x64) |
| `PP-OCRv6_det_small_int8.onnx` (detection, Apache-2.0) | `ocr/` next to the binary | 2.9 MB |
| `PP-OCRv6_rec_tiny.onnx` (recognition, Apache-2.0) | `ocr/` next to the binary | 4.5 MB |

- The models are RapidOCR's PP-OCRv6 models as Greenshot publishes them (release `rapidocr-models-1` of greenshot/greenshot; the
  detection model quantized to 8 bit by Greenshot, about 2.5 times faster for the same text). The build downloads them once into
  `src/StripWolf.Server/obj/ocr-models`, checks their SHA-256 and copies them into `ocr/` with their licenses (build, tests, publish,
  Docker image, standalone downloads). `-p:SkipOcrModels=true` builds without them; OCR is then reported as not available.
- The recognition model is the "tiny" one: it reads digits and Latin letters with accents as well as the "small" one on imprint
  pages (the same lines on the test pages), at a fifth of the size, and reads the lines about five times faster.
- No OpenCV: the few image steps RapidOCR takes from OpenCV (resize, threshold, connected areas, boxes) are plain C#, so nothing
  else native is needed. ONNX Runtime's managed API is source-generated P/Invoke and trim- and AOT-clean.
- Platforms: linux-x64 and linux-arm64 (Docker), win-x64, osx-arm64. ONNX Runtime has no build for Intel Macs (osx-x64): there
  OCR is reported as not available and the option does nothing. `StripWolf.Server --self-check` loads ONNX Runtime and the models
  and reads a blank page; the Docker build and the release smoke test run it.

## Configuration

| Setting | Default | |
|---|---|---|
| `StripWolf:Ocr:ModelPath` | `ocr` next to the binary | the folder with the two model files |
| `StripWolf:IdentificationSpeed` | `QUIET` | books read at the same time, with the barcode search: `QUIET` one, `BALANCED` half the processors, `FAST` all but one (fewer with little memory) |
| `StripWolf:HelpersReplaceServer` | `false` | the server's own search rests while a helper has books ([helpers.md](helpers.md)) |
| `StripWolf:IdentificationSlot` | (none) | a time slot of every day (`23:00-07:00`, server time zone) with a speed of its own |
| `StripWolf:IdentificationSlotSpeed` | `FAST` | the speed inside the time slot |
| `StripWolf:IdentificationReadAhead` | false | read the next book into the file cache while one is read (Linux; the test on the scan speed page measures whether it helps) |
| `StripWolf:Ocr:Threads` | 1 | ONNX Runtime threads for one page (more is faster, but runs at normal priority) |
| `StripWolf:Ocr:MaxTextPages` | 3 | text pages read per book at most |
| `StripWolf:Ocr:DetectionSide` | 1280 | long edge in pixels for finding the lines; memory grows with its square (about 120 MB at 1280, 70 MB at 960, 195 MB at 1600, 480 MB at 2560; small print may want 1600) |

## Limits

- Text that is upside down is not read, and text at an angle other than 90° only as far as its upright box allows: there is no
  orientation model (sideways boxes are read turned both ways, see "Finding UPCs").
- Very small print on a low-resolution scan (letters under about 8 px high) is read poorly. The example from a real album (1988 ×
  2700, `tests/StripWolf.Server.Tests/Core/Fixtures/make_imprint.py` makes a similar page) is read line for line.
- The text page test is a heuristic: an imprint page with a picture over more than half of it, or with several pictures, is not
  read, and a sparse page of art may be read
  for nothing (it costs time, not correctness: without an ISBN line nothing is stored).
