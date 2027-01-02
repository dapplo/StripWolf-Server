# Features

StripWolf Server is a self-hosted comic book server. It scans folders of comic files, keeps a catalogue of series and books
with their metadata, and serves them to the [StripWolf](https://github.com/dapplo/StripWolf) app and to a reader in the browser.
It runs as one small Docker image, made for a NAS.

It is meant for people who keep a comic collection on their own storage and want to read it on a tablet, phone or computer
without a cloud service. It speaks the [Komga](https://komga.org) REST API, so StripWolf (and other clients that use the same
endpoints) can use it in place of Komga; on top of that it has a few StripWolf endpoints for fast syncing, uploads and
conversions.

![The home page: the rows Keep reading and Up next, with the library navigation on the left](images/guide-home.png)
*The home page in the browser (light theme).*

This page describes what the server does and how an admin sets it up. For people who only want to read, there is the
[user guide](user-guide.md).

Contents: [Formats](#supported-formats) · [Libraries and scanning](#libraries-and-scanning) · [Metadata](#metadata) ·
[Duplicates](#duplicates) · [Collections and read lists](#collections-and-read-lists) ·
[Labels and shelves](#labels-and-shelves) · [Browsing and selecting many](#browsing-and-selecting-many) ·
[Reading in the browser](#reading-in-the-browser) · [Uploads, replacing, deleting](#uploads-replacing-and-deleting) ·
[Conversions and ignored files](#conversions-and-ignored-files) · [Users and the app](#users-rights-and-the-stripwolf-app) ·
[Syncing from other servers](#syncing-from-other-servers) · [Import folders](#import-folders) ·
[Import from a remote server](#import-from-a-remote-server) · [Moving books](#moving-books-to-another-series) ·
[Loose books](#loose-books) · [Missing books](#missing-books) · [API clients](#for-api-clients) · [Running it](#running-it) ·
[Background work](#background-work) · [Helpers](#helpers) · [Watching the server](#watching-the-server) ·
[Access attempts](#access-attempts) · [Settings](#settings-in-the-browser) · [Not there yet](#not-there-yet)

## Supported formats

A file is a book candidate when it has one of the extensions `.cbz .zip .cbr .rar .cb7 .7z .cbt .tar .pdf .epub`. The real
format is then **detected from the file's first bytes** (magic numbers), not from the extension: a CBR that is really a ZIP is
read as a ZIP. (One exception, as in Komga: a `.epub` that is a plain ZIP without EPUB structure is marked as an error.)

| Format | Detected by | How pages are read | Converted to CBZ? |
|---|---|---|---|
| **CBZ / ZIP** | `PK` ZIP signature | Image entries in natural sort order (`2.jpg` before `10.jpg`); each page is streamed straight from its entry | Never needed |
| **CBR / RAR** (RAR4 and RAR5) | `Rar!` signature (version from the header) | As above | **Solid** archives; the others with a library option, see below |
| **CB7 / 7z** | 7z signature | As above | **Solid** archives (7-Zip writes solid archives by default, so most CB7 files are); the others with a library option |
| **CBT / TAR** | `ustar` header, or a valid old-style TAR header checksum | As above | With a library option |
| **PDF** | `%PDF-` in the first 1 KiB | Each page is sent as a JPEG: the page's own JPEG when the page is exactly one plain JPEG image, else rendered with PDFium (long edge 2000 px) and cached on disk | Comic PDFs, right after the scan |
| **EPUB** | ZIP whose first entry is `mimetype` = `application/epub+zip` | Comic EPUBs (fixed layout, or one image per document): the images in spine order, streamed like CBZ pages | Comic EPUBs, right after the scan |

Junk is skipped inside archives: `__MACOSX` folders, dot files, and entries that are not images. Entries without an extension
are checked by content.

**Page image types**: JPEG, PNG, GIF, WebP, BMP, TIFF, AVIF and JPEG XL (detected by content). Pages are sent as they are; the
browser reader asks the server for a JPEG only when the browser cannot show the type (for example TIFF).

### PDFs and EPUBs: comic or text?

At scan time the server looks at up to ten pages spread over a PDF (nothing is rendered): pages covered by one large image with
almost no text count as image pages (also a scan fitted to a page of another shape with margins; an invisible OCR text layer under a scan does not count as text), pages with a lot of text as
text pages. The book is classified **comic**, **text** or
**unknown**. An EPUB is a comic when it is fixed layout with image pages, or when every document shows one image with almost no
text; a reflowable EPUB is text.

- **Comic** PDFs and EPUBs are read page by page like any comic, in the browser and in the app, and are converted to CBZ in the
  background right after the scan (see [Conversions](#conversions-and-ignored-files)), so later reading does not need PDFium.
- **Text** PDFs and EPUBs are **kept out of the catalogue**: they do not appear in lists, search, counts or the API. They are
  shown under **Libraries**, *your library*, **Clean up**, **Ignored files**, where an admin can include any of them anyway ("Treat as comic").
  A library can also include all its text books (library option "Include text books"). An included text PDF is read page by page
  (rendered images of the pages, gray pages as gray JPEGs) and, unlike a comic, is not converted to CBZ just because someone
  opens it; a text EPUB stays download only, because the server has no text reader.
- **Unknown** PDFs stay in the catalogue and are also listed on Ignored files for a decision; they are converted only when
  someone opens them.

A PDF's own document information fills the book details that are still empty: its title (unless it is only a placeholder such as
"Untitled", "Scan 0012" or a program's name), its author as writer, its subject as summary and its keywords as tags. ComicInfo.xml,
your edits and locked fields always win, and an ISBN lookup replaces what came from the PDF.

![A comic PDF open in the browser reader, with the page slider and thumbnail strip](images/reader-pdf.png)
*A comic PDF in the browser reader: pages look and behave like those of a CBZ.*

### Solid RAR and 7z archives

In a **solid** archive the files are compressed as one stream, so the server has to decompress everything from the start of the
archive to reach page *n*. On a NAS that makes paging through a large solid CBR or CB7 slow and CPU heavy. The analysis notes
which RAR and 7z archives are solid, and the server converts each one **once** to a CBZ in the background: the page images are
copied byte for byte (no re-encoding), in page order, together with the archive's own `ComicInfo.xml`. After that, pages come
from the CBZ. Until the CBZ exists, or if the conversion fails, pages are read from the original archive.

The library option "Convert solid CBR and CB7 archives to CBZ" is on by default. Originals are never changed.

Archives that are not solid read well as they are. "Convert the other CBR, CB7 and CBT archives to CBZ too" (off by default) converts
them anyway, for a library whose files should all hold their own details: the server can write details only into a CBZ. The write folder
needs about as much space as these books take, until you replace the originals under Libraries, Conversions. A large library takes
days; other work goes first.

![The library editor with a write folder, Root is writable off, and the options Convert PDFs and comic EPUBs to CBZ and Convert solid CBR and CB7 archives to CBZ, saying the CBZ files are stored in the write folder](images/library-editor-conversion.png)
*The conversion options of a read-only library with a write folder.*

### ACBF comics

ACBF is an XML comic format that describes the book and every page, including its panels. The server reads it in two forms:

- An **`.acbf` file inside a CBZ** (or CBR, CB7, CBT): when the archive has no `ComicInfo.xml`, the ACBF document gives the book
  its title, series and number, authors, genres, characters, summary, publisher, release date, ISBN and language, the cover, and the
  page order. A `ComicInfo.xml` always wins.
- A **standalone `.acbf` file**, with the page images embedded in it: it is a book of its own, scanned like a CBZ. Like a solid
  archive it is converted once to a CBZ in the background; that CBZ keeps the panel data in a `book.acbf`, so the StripWolf app's
  guided reading still works after a download.

Details: `docs/acbf.md`.

### Limits and safety

Files and archive contents are treated as untrusted:

- **Zip bombs**: an archive may have at most 20 000 entries, and an entry may unpack to at most 200 MB (checked against the header
  and again while reading, in case the header lies). Uploads and conversions are also refused when the archive would unpack to
  more than 20 times its size plus 64 MiB. Entry names are only used to look entries up, never as paths on disk.
- **Huge images**: decoding (covers, page thumbnails, conversion of formats the browser cannot show) is refused for images over
  `MaxImagePixels` (100 megapixels by default). PDF pages with an oversized image or more than 200 000 objects are not rendered
  (scans stored as baseline JPEG, JPEG 2000, CCITT or JBIG2 may have eight times as many pixels, because PDFium decodes them in
  parts), rendering a page is stopped after `PdfRenderTimeoutSeconds` (30 s; `PdfConversionRenderTimeoutSeconds`, 120 s, for
  conversions), and PDFs with more than `PdfMaxPages` (5 000) pages are not
  read.
- **Encrypted files**: password-protected ZIP, RAR, 7z and PDF files get the status **UNSUPPORTED** ("encrypted") and have no pages.
  They stay in the catalogue with that status (as in Komga), can be downloaded, appear on the Ignored files list for a look, and are
  never converted. Multi-volume RAR sets are UNSUPPORTED as well.
- **Damaged files** get the status **ERROR** with a reason; the book stays visible and is listed on Ignored files. An archive with
  some unreadable images keeps its readable pages and notes the failed entries. A RAR cut off at the end (an interrupted download
  or copy) keeps every whole entry before the cut; only what was in the missing tail is lost.
  Old RAR 2.x archives with a comment in their headers are read.

## Libraries and scanning

A **library** is a folder inside the container (for example `/comics`), added by an admin on the "Libraries" page. Inside it, as in
Komga:

- every folder that directly contains book files is a **series**, named after the folder;
- each book file is a **book** of that series;
- files directly in the library root are **one-shots** (a series of one book each). A library can also name a one-shots folder
  whose files are each treated as one-shots.

**Read-only, write folder and writable.** The server never creates, changes, renames or deletes anything in a library's root
unless an admin switches on "Root is writable"; read-only is the right mode for a collection you manage elsewhere (mount it
`:ro`). A library can get a **write folder** instead: a folder of its own outside the root (for example `/library/comics`)
that extends the library. Uploads, imports, replacement files and stored CBZ conversions go there, and its series folders join the
root's: `Saga/` in the write folder is the same series as `Saga/` in the root. In a writable library, uploads, imports and
replacement files go straight into the root, also when it has a write folder; that one then only keeps the stored CBZ conversions until
they replace their originals. See "Files on disk" below.

**When a scan runs**: at server start (`ScanOnStartup`, on by default), on each library's scan interval (hourly, every 6 hours
(default), every 12 hours, daily or weekly, or disabled), and when an admin presses "Scan for changes" (or "More › Deep scan") on the Libraries page or the library's own page ("More" is only there), and by itself when files change (below).

**Watching for changes** (library option "Watch for changes", on by default). The server notices new, changed, moved, renamed
and deleted files on its own, without waiting for the next scan, and scans only the folders where something changed. It does not
import anything while you are still busy: a change is taken only when nothing has changed in that folder (and below it) for the
**settle time** (60 seconds by default, 2 to 3600, set per library), and a book file that was written to within the settle time,
or that another program still holds open, waits another round. So copying a large book, moving a series folder in, or renaming a
few files one after the other ends up as one import of the finished result, and folders where nothing happens are imported
while another folder is still being copied. Temporary files of copy tools and browsers (`.part`, `.crdownload`, `.tmp`,
`~$...`, names starting with a dot) and excluded folders (`@eaDir`, `#recycle` and the library's own exclusions) are ignored.
A renamed or moved book stays the same book (same read progress, edits and lists), as long as its size and time did not change
(this holds for every scan, not only for watching), also when it moves to another library (only from a library whose root is
there, so an unmounted share never hands its books to copies elsewhere). A copy that got a new file time is recognised by its
hash once hashing ran ("Hash files"): when the original's book is in the trash and the new book has no history of its own yet, the
original's book takes the new file. "Empty trash after scan" waits for the next full scan, so a book moved in two steps is still
recognised; keep it off where moves should always be recognised.

**Series follow their books.** A renamed or moved series folder (also into another library) stays the same series: same id,
labels, collections, edited metadata and covers, as long as all of its books moved with it. Its name and path follow the folder; a
title from the files or typed by a user stays. Labels follow books in other cases too: a series that is split (some books moved
into a new folder) gives its labels to the new series, and a series whose last books moved into another one (a merge) hands its
labels to that series. Labels are never removed by a scan.
The scan progress panel shows such a scan as "Scan of changed folders".

Watching has limits; keep a scan interval (daily, say) as a safety net:

- **Network shares**: changes made on the NAS itself (also through its own SMB/AFP shares) are seen, because the files are on the
  same machine as the server. A library whose root is a network share mounted *into* the server (SMB, NFS) usually does not
  report changes made by other computers; there the scan interval is what finds them.
- **Folder limit**: Linux needs one "watch" per folder. When the limit is reached, the log says so and names the setting to raise
  on the NAS (`fs.inotify.max_user_watches`); until then the library is scanned in full every hour instead.
- **Many changes at once**: when more than a few thousand paths change (or the system drops events), the library gets one full
  scan once it is quiet.
- **Missing root**: when the library folder disappears (an unmounted disk), watching stops and nothing is deleted; when it is back,
  watching resumes with a full scan. Changes made while the server was stopped are found by the scan at startup or the interval.

**What a scan costs.** A scan walks the folders and compares path, size and modification time with the database. An unchanged
file costs one database lookup and is not opened, so a rescan of an unchanged library is cheap. Only new or changed books are
**analyzed**: format detection, page list, image sizes (read from the first kilobytes of each image), `ComicInfo.xml`, and the
cover thumbnail (a JPEG of at most 300 × 300 pixels, Komga's default size; a JPEG cover is decoded at reduced size). Several books are analyzed in parallel (`ScanWorkers`, by default the
number of processors, at most 4), while image work is limited by `ImageWorkers`. A **deep scan** analyzes every book again.

**Scan speed.** Each library's "Scan speed" page ("Libraries" in the administration) lists its finished scans with their duration, books, MB/s,
processor time and the settings they ran with, and has a **test run**: a sample of the library's books (100 by default) is read
and analyzed like a scan, once per setting tried and with the file cache dropped before every run, without changing anything. It
tries 1, 2, 4, 8 books read at once, then more workers, then larger or smaller reads, and goes on only while a step is at least
5 % faster; the fastest settings can then be applied to the library with one click. The same page has a **Barcode and OCR test**: it
measures the barcode search and the OCR of a sample at each speed setting and with read-ahead, and recommends the setting that
is worth its processors and memory on this server. Details: [scan-speed.md](scan-speed.md).

**Folder structure.** Libraries sorted into deeper folders are read at any depth. On "Folder structure" (the library's "More"
menu) an admin says what the folders around the series stand for: a **group** of series, an **author** (the writer of the books
below it that have none) or **one series** split over several folders. It is picked per depth, for example Group / Author / Series for 3 levels and Author / Series for 2,
and single folders can differ. The page shows what would change before it is saved; no file is
moved. A folder name that says nothing alone, such as "Annuals", gets the name of the folder above it in the title. Details:
[folder-structure.md](folder-structure.md).

**Arrange files.** For a writable library an admin can choose how its folders are laid out: one folder per series, or author / series
("Arrange files" in the same menu). New comics follow it. Existing files only move after the admin approved the list of the moves, and the
moves can be undone. Books keep their reading progress. Details: [folder-structure.md](folder-structure.md).

**Library statistics.** Each library's "Statistics" page ("Libraries", the library's "More" menu) shows what the library holds in detail: books, series,
pages, size on disk, average file and pages as tiles; a table of the **file formats** by extension (books, share, total, smallest,
average and largest file, pages on average with the fewest and most), noting files whose content is another format than their
extension says (a `.cbr` that is a ZIP archive); bars of the **file sizes** and **pages per book** with smallest, median, average
and largest; the **page images** per image type (pages, smallest, average and largest page in bytes, average and largest pixel
size, landscape pages); what the files are (detected formats, analysis state, books per series, ComicInfo.xml, solid archives,
converted CBZs, ignored files, books in the trash); the **identified books** (an ISBN or an issue UPC: how many, the share, how
each was identified, the books not identified (the number opens them in "Find books"), what is still to be searched, and what the online catalogues found); and the **books that stand out** (largest files, most and fewest pages, each
linking to its book). It counts from the database only, but over every book and page of the library, so it has its own page and
is counted when the page opens or "Count again" is pressed (`GET /api/stripwolf/v1/admin/libraries/{id}/details`).

**Hashing.** With the library option "Hash files" (on by default) each new or changed file gets an XXH128 hash, as in Komga.
The hash is what finds [identical files](#duplicates).

**Local artwork** (library option "Local artwork (cover files)", on by default, as in Komga). Cover images next to the books are
used as posters: `cover`, `default`, `folder`, `poster` or `series` (`.jpg`, `.jpeg`, `.png`, `.webp`, `.gif`, `.tbn`) in a series
folder for the series, and an image named like the book (`Saga 01.jpg`, or `Saga 01-2.jpg` for more than one) for that book.
Such a file becomes the selected cover unless an admin chose an uploaded poster; the server makes a 300 × 300 cover from it (the
original stays where it is and is not copied). A changed file is picked up by the next scan, a removed one gives its place back to
the next cover file or the generated cover. "Refresh metadata" reads the files again. One-shots in the library root get book
covers only.

**Picking folders.** The library editor's root folder and write folder have a **Browse** button: it opens the server's folders
right under the field (as Komga's file browser does), starting at the folder already typed in. Click a folder to open it, the
arrow to go up, and "Use this folder" to fill the field. Only folders a library could use are shown: with `StripWolf:LibraryRoots`
set, just those folders and what is inside them; never the server's data folder. A folder the server is not allowed to read is
shown greyed out with a lock and "no permission" (on a Synology this usually means the shared folder gives the user the container
runs as no read access), and saving a library with such a folder says so instead of "does not exist".

**Live updates.** What a scan finds shows up in open browser tabs without reloading: the server pushes Komga's server-sent
events (`/api/stripwolf/v1/events`), and the library grid, home shelves, series and book pages load again within seconds (at most every
five seconds while a scan keeps changing things); admins see the number of running background tasks next to "Libraries".

**The Libraries page.** The admin page "Libraries" lists the libraries, each as a short card: its totals, its last or running scan, and
under "Needs attention" what waits for your decision there, as links that lead straight to it. The background work of the whole server stands
above the cards. Two more tabs hold what belongs to no single library: **Sync from other servers** and **Remote servers**.

**A library's page.** The name of a library (or "Manage library" there and on the library's list of series) opens its own page, where
everything is about that library only, in five tabs: **Overview** (the library card below), **Clean up** (ignored files, duplicates,
repeated pages, files on disk), **Series** (loose books, missing books), **Conversions**, and **Import** (its import folder, import from a
remote server; what you import goes into this library). A number on a tab says how many things wait for your decision. Duplicates
also show the copies that lie in another library. An address without a library, such as the links to the earlier separate pages, asks which library you mean.

**Library cards.** The "Overview" tab of a library's page shows first its totals as four tiles (**series**, **books**,
**pages** and the size **on disk**: every file of the library the server knows, from the database, no folder is walked), then its
settings with labels: **Location** (the root folder), **Files** (read-only: StripWolf never changes files there; or writable:
uploads and converted books are stored there), **Scan schedule** in words ("Every 6 hours", "Daily, and at server start",
"Manual only" when Komga's interval is `DISABLED`), **Watching for changes** ("On, imports changes after 1 min of quiet" or "Off"),
**Last scan** (the scan panel below, or the date and time of the last complete scan), **Formats** (which files are scanned and
whether text books are listed), **Conversion to CBZ** (what is converted and where the CBZs go: books of a library, or the
server's cache only), the library's **CBZ conversions** and **ignored files** (when there are any), **Metadata import**,
**Excluded folders**, **Identified** (how many books have an ISBN or an issue UPC: "1,412 of 1,830 books (77 %)", with a "How?" link to the statistics),
**Your reading** ("7 read · 2 in progress · 15 unread") and **Needs attention** (books not analyzed yet,
books that cannot be shown, linking to the ignored files list, books in the trash, and [groups of duplicates](#duplicates)). On a phone the labels stand above their
values and the tiles form two columns. The totals come from `GET /api/stripwolf/v1/admin/libraries/stats` (admins only;
`docs/stripwolf-api.md`) when the page opens, when a scan ends, and every few seconds while a scan or conversions run.

**Scan progress.** While a scan runs, its card on the Libraries page and on the library's own page shows it in the row "Scanning now": what it does (looking for files, comparing
with the database, analyzing books and making covers, finishing), a progress bar, the books still to go ("428 of 640 books left"; every count on the card counts down what is left), the speed (books and MB per
second over the last half minute), the time left, how long it has been running, and what it found (files, new, changed, removed,
errors). Until the walk is over the total is not known, so the bar moves without a number. When someone reads, the scan takes one
book at a time so the reader stays fast; the page then says "Slowed down while someone reads". After the end the row is "Last scan"
and keeps the result ("Done in 2 min 05 s", how long ago, the counts and the average speed of the analysis), the books it ignored (text books), and the
conversions to CBZ it queued as they go on ("1 of 4 left to convert to CBZ", then "4 converted to CBZ"; waiting, converting, failed). A library's page also shows,
when no scan runs, its **CBZ conversions** ("13 of 240 books left to convert", waiting, converting, failed, not pre-converted
because the cache is full) and its **ignored files** (kept out of the catalogue, need a look, unreadable), linking to the
"Conversions" page and to the ignored files list of that library. In the
navigation, "Libraries" carries the percentage of the running analysis (with a pause sign while slowed down; its tooltip
names the library, the books and the time left) instead of the task count. The numbers come live from the server's event stream
(`StripWolfScanProgress`), and from `GET /api/stripwolf/v1/admin/tasks/progress` when the page opens.

![The library cards: the card of "Comics" with its totals (96 series, 2,400 books, 9,318 pages, 850.5 MB on disk), its labelled settings (location, read-only, every 6 hours, watching for changes) and a scan in progress in the row "Scanning now" (1,494 of 2,400 books left, the speed, the time left, "Slowed down while someone reads"; the navigation shows 37 %), and below it the card of "Graphic novels" after its scan](images/scan-progress.png)

![The card of "Graphic novels" on a phone: the totals as two rows of tiles, then each setting with its label above the value](images/library-card-phone.png)

**Missing files.** A file that disappears is soft-deleted (kept in the trash until "Empty trash", or automatically with the
library's "Empty trash after scan"); the browser's library pages, search and home page leave the trash out. A series whose books
all moved elsewhere (a one-shot moved into a series folder) holds nothing to restore: the scan removes it right away. When a library's root folder is missing (an unmounted disk), the library is marked
unavailable and nothing is deleted.

Admins also have per library, under the card's "More" menu with a line on what each does: "Deep scan" (a scan that reads every
book again, also unchanged ones), "Analyze" (re-read every book, no walk), "Refresh metadata" (ComicInfo.xml and local artwork
again, no pages read) and "Scan speed". "Empty trash (n)" appears on the card only while books wait in the trash. Plus Komga's library options
(scan interval, scan on startup, excluded folder names, one-shots folder, series cover, formats to scan, ComicInfo and EPUB import
switches, local artwork, "series time from its newest file" (Komga's "force modified time"), hashing, image dimensions, empty trash
after scan, barcode ISBNs), and StripWolf's "Watch for changes" with its settle time and "Books read from disk at once" (how many
books a scan reads from the disk at the same time; 0 uses the server setting, and spinning disks can be faster with 2 or 1). Which Komga options are supported: [komga-compatibility.md](komga-compatibility.md#library-options).

## Metadata

### ComicInfo.xml

When a book contains a `ComicInfo.xml`, the server reads every element of the ComicInfo v2.1 schema:

- The fields Komga knows go where Komga puts them: title, number, summary, release date, authors by role, tags, web links, ISBN
  (book); series title, publisher, age rating, language, genres, reading direction (from `Manga`) and total book count (series).
- Everything else is **kept too** and shown in the collapsible "Details" block of the book page: characters, teams, locations,
  story arc, series group, imprint, format, notes, review, community rating, black and white, scan information and more.
  Characters, teams and locations link to a search for other books with them.
- The `Pages` list gives each page its **type** (front cover, story, advertisement, letters, back cover, deleted, …), a
  **double-page** flag and a **bookmark** title. The cover is the first page typed `FrontCover`, else the first
  page the reader does not skip. The reader uses these: see below.

Every element and where it ends up is listed in [comicinfo.md](comicinfo.md). EPUB metadata (title, creators, publisher, language,
date, description, ISBN, subjects, Calibre series) is read the same way. The ISBN is an identifier marked as one
(`opf:scheme="ISBN"`, `urn:isbn:`) or, failing that, a plain identifier that is a valid ISBN-13, as many publishers write it. A CBZ that the server makes from a PDF or EPUB gets a
generated `ComicInfo.xml`, including the PDF's outline as bookmarks.

### Names from file names

Books without `ComicInfo.xml` (or without a title or number in it) get their names from the file names, which are often written
by different people in different styles. A folder `Comic  die.schiffbruechigen.von.ythaq` with
`die.schiffbruechigen.von.ythaq.01--terra.incognita.(splitter.2006).cbr` and
`Die Schiffbrüchigen von Ythaq 12 - Die Schlüssel des Nichts (Splitter 2015-02) (2560-600) (T_Cecc).cbr` becomes the series
**Die Schiffbrüchigen von Ythaq** with **#1 Terra incognita** to **#12 Die Schlüssel des Nichts**, in that order:

- Dots and underscores are spaces (a dot between digits is a decimal point, `12.5`); `--`, ` - ` and `:` separate number and
  title; a name written all in lower case gets a capital first letter (nothing else is guessed: `Der spiegel der luegen` stays).
- The **number** is the one before such a separator, else the one at the end, else the first standalone one; a number in the
  title after the separator (`LTB 177 - Die Jagd auf Karte Nr. 1`) only counts when written with `#`. Leading zeros go
  (`01` is 1), `12a` sorts after 12, a year (`1989`) is never a number. Words like `Band`, `Bd.`, `Heft`, `Tome`, `Vol.`, `#` before
  it belong to neither series nor title.
- **Bracket groups** with a year are publisher and date (`(Splitter 2015-02)`); all other groups are release or scanner tags
  (`(2560-600)`, `(T_Cecc)`) and are dropped.
- The **series title** is the folder name made readable, or, when the books' names spell the same name (the folder may add words
  in front, like `Comic`), the nicest spelling among them: umlauts and accents first (`ü` over `ue`), then capitals.
- Books are **sorted by number** when every book of the series has one (from ComicInfo or the file name), else by name as Komga does.
- **ComicInfo always wins**, and so does anything typed in and locked. The file's own name (`name` in the API) is never changed.

Each library has the **languages of its file names** (German, English, French, Dutch). They decide which words announce a number
(German `Band`, `Heft`; French `Tome`, `T.`; English `Vol.`, `Issue`; Dutch `Deel`) and whether `ue` matches `ü`. None ticked means
"fits most": every language's rules together, the default. Changing them renames the books at the next scan. Details:
[file-names.md](file-names.md).

### Editing and locks

Admins edit series metadata ("Edit metadata" on the series page) and book metadata ("Edit details" on the book page). A field
edited by hand is **locked**: a rescan or metadata refresh does not overwrite it. The lock can be released in the editor. The
ComicInfo "Details" block itself is read-only: it always shows what the file says.

**Fetch details** (book editor) helps a book without an ISBN: it searches the album by its title in the national library of the
book's language, lists the editions found, and fills in the one you pick; nothing is saved until you save the editor. See
[isbn-lookup.md](isbn-lookup.md), "Fetch details".

**Change cover** (book and series pages, admins) picks what the cover shows: automatic, another page of the book (optionally a
part of it, drawn as a frame), an uploaded image, or for a series the cover of one of its books. Wrap-around scans (back, spine and
front on one wide page) show only their front automatically. "Automatic cover" in the multi-select bar makes the covers of the
selected books or series automatic again. Your files are never changed for this.

**Writing details into the files.** "Write details to file" (book page) and "Write details to files" (series page) put the details the
server knows into the books' ComicInfo.xml, so the files keep them when they move to another server or app; the library option
"Write details into the files by itself" (off by default) does it whenever details change. Only the ComicInfo.xml entry changes,
only in CBZs the server may change (a writable library or the write folder), and the book stays the same book. See
[comicinfo.md](comicinfo.md), "Writing details into the files".

### ISBNs from back-cover barcodes

Most printed comics carry their ISBN as a barcode (EAN-13, the "978…" or "979…" code) on the back cover, and most scans include
the back cover as the last page. With the library option **"ISBN from the barcode on the back cover"** (Komga's `importBarcodeIsbn`, on
by default as in Komga) the server looks for that barcode and uses it as the book's ISBN when nothing better is known:

- Only books **without an ISBN** are searched: a book whose `ComicInfo.xml` has a `GTIN` (or an EPUB with an ISBN) keeps that one,
  and an ISBN typed in by hand or a locked (even empty) ISBN is never touched.
- The **back cover** (the last page, or the one before a picture the scanner added at the end) is read first; when it has no barcode, the **front cover** and **pages 2 and 3**, where
  US comics print their UPC (in a corner box of the cover, often sideways, or next to the indicia). For a PDF the pages are
  rendered, for an EPUB its page images are used; greyscale and, for very large scans, at half size. The issue add-on of a UPC
  (the small 5-digit code right of it) is read too, so issues of one US series can be told apart. A barcode that is seen but cannot be read is left to the OCR, when it is on, which
  reads the number printed under it. Only a code with a valid ISBN check digit that is read the same way on several lines of the
  image is taken; other product codes (a magazine's EAN) are noted but not used as an ISBN.
- It is the **last thing the server does**: after the scan, the analysis and all conversions to CBZ. Any
  other task jumps ahead of it, and it pauses while someone reads. How many books it searches at the same time is the server
  setting **Speed of the barcode and OCR search** (Settings, Scanning): *Quiet* (the default) one book, *Balanced* as many as half
  the processors, *Fast* all processors but one. The OCR follows the same setting and reads fewer books at the same time on a
  server with little memory (each needs about 200 MB). While someone reads it is always one book at a time. A synthetic test set of scanned back covers takes about 50 ms
  per book on one core (numbers in [benchmarks.md](benchmarks.md#barcodes)).
- Every book is searched **once**: the server remembers per book whether it found a code, found none, or could not read the page,
  and searches again only when the file changes (or a later server version reads barcodes better and nothing was found before).
  An interrupted run (restart, cancel) continues where it stopped.

While it runs, the library card says "Reading barcodes: 120 of 400" with the ISBNs found. The card's **Identified** row counts the
library's books with an ISBN or (a comic without one) an issue UPC: "387 of 400 books (97 %) (4 back covers still to read)". The
library's Statistics page shows how: per ISBN source (ComicInfo.xml or EPUB metadata, barcode, imprint OCR, picked in a catalogue
search, entered by hand) and UPC source, the books not identified (with another barcode number only, or no number at all; the
number opens the list of them in "Find books"), and
what the online catalogues found for the identified ones.
The book page shows the ISBN with its source ("from the barcode on the back cover") and links it to a search, and the search box finds a
book by its ISBN, with or without hyphens, as ISBN-13 or ISBN-10. A **Barcode** line on the book page shows the code the search read
(with its add-on), what kind of code it is (ISBN, ISSN of a magazine, North American UPC, a product code and the country it was
registered in, ...) and the page it was found on. Only North American UPCs (the ones comic databases know) count as UPCs; Find
books lists them with **"Has a UPC (US comic)"**, and the library card counts them.

**What ISBNs are good for.** An ISBN names one edition of a book world-wide, independent of the file name:

- **Duplicates**: two files with the same ISBN are the same edition, even when the scans differ (see below).
- **Search**: type or paste the number from a shop or a list to find out whether the book is already in the collection.
- **Find books** (`docs/book-search.md`) lists the books that are not identified, those without an ISBN, or those whose barcode search found
  nothing (tick "Expert filters").
- **Metadata from outside**: tools that fill in metadata from online catalogues (Komga's metadata plugins, ComicTagger, Calibre,
  Open Library, Google Books, national library catalogues) look a book up most reliably by its ISBN; the server itself can do
  that too (see "Book details from online catalogues" below).
- **Collection and wish-list apps** (CLZ Comics, LibraryThing, Goodreads, …) import and match books by ISBN, so a list exported
  from the server lines up with what they know.
- **Editions and translations**: books with the same title but different ISBNs are different editions (hardcover, softcover,
  translation, reprint), which the ISBN tells apart where the file name does not.
- **Clients**: the ISBN is part of Komga's book metadata, so the StripWolf app and other Komga clients show and use it.

### ISBNs from imprint pages (text recognition)

Not every scan has a back cover with a readable barcode, but most albums print the ISBN once more on the **imprint page**, the
page of small print near the front (or the back) with the publisher, the translator, the copyright and "ISBN: 978-3-…". With the
library option **"ISBN from the imprint page (text recognition)"** (off by default) the server reads that page itself:

- Only books still **without an ISBN** after the barcode search are read, and only pages that hold **text only** (no panels, no
  pictures): the pages after the cover and the last ones before the back cover. A quick look at a small copy of each page decides;
  only those pages are read by text recognition (OCR), at most three per book, and the search stops at the first ISBN.
- Only a number with a valid ISBN check digit counts, one after "ISBN" first; the usual misreadings (an "O" for a zero, an "l" for
  a one) are corrected. The ISBN gets the source "read by text recognition on the imprint page"; a barcode, ComicInfo or an edit
  always wins.
- Everything happens on the server, nothing is sent anywhere. It costs about a second per text page on a desktop processor (several
  on a small NAS) and about 200 MB of memory while it runs, in the background once the barcodes of all libraries are read, with the lowest priority.
- Every book is read **once** (again only when its file changes), and an interrupted run continues where it stopped.

**A faster computer can help**: the same program on a PC, with **Help another server** chosen on its first page, takes books off a
slow NAS, for this search and the barcodes. An admin adds it on the page Helpers with a code; see [helpers.md](helpers.md).

The library card shows "Reading imprint pages (OCR): 28 of 40 books left" while it runs, and the ISBN row counts the books "from imprint
(OCR)". How it works, the models and its limits: [ocr.md](ocr.md).

### Book details from online catalogues (by ISBN)

With the library option **"Fill in book details by ISBN (online)"** (off by default, because it sends the ISBNs to these
services) the server looks every book's ISBN up in the national library of its country first (the **Deutsche Nationalbibliothek**
for German ISBNs, 978-3, which has every German comic album, Splitter, Carlsen and Egmont included; the **Bibliothèque nationale de
France** for French ones, 978-2 and 979-10; the Dutch **KB** for 978-90 and 978-94; the **Library of Congress** for English ones, 978-0, 978-1 and 979-8), then in
**Open Library** and **Google Books** (configurable per ISBN group), and fills in what is still empty: the title (while it is just
the file name), summary, volume number, release date, authors with their roles, links to the catalogue pages, and the series'
publisher and language. What the file's ComicInfo.xml says and what you typed in always wins, and locked fields are never
touched. It runs in the background after the barcode search, asks each catalogue at most about once a second, remembers every
answer (books with the same ISBN ask once), and tries again later when a catalogue was not reachable. On a book page, admins can
also press **"Fill in by ISBN"** to do it at once. Details: [isbn-lookup.md](isbn-lookup.md).

**US comics by their UPC.** Single issues of US comics usually carry a UPC with a 5-digit add-on instead of an ISBN. With the same
library option and a free [Metron](https://metron.cloud) account (an API token in `MetronApiToken`, also on the Settings page),
books without an ISBN whose barcode (or ComicInfo `GTIN`) is such a UPC are looked up in Metron the same way: what is empty is
filled in, the book page names Metron as the source, and books with the same UPC ask once. Metron allows 20 requests a minute, so
the server asks at most about every 3 seconds (some 1,700 comics a day). Without an account Metron is never asked. Details:
[isbn-lookup.md](isbn-lookup.md#upc-lookup-metron).

### Duplicates

Admins find books that are in the collection more than once under **Libraries**, *your library*, **Clean up**, **Duplicates** (also linked
from the library card when a library has some). A group lists its books side by side with library, series, path,
whether the library is writable, size, format, pages and your read state, each linking to the book and series, and says in one
sentence **why** the books are duplicates.

**What the server does with duplicates: nothing by itself.** Every copy stays in its series and in the apps until you remove
the file. To clean up:

1. Pick the copy to **keep** in each group (the "Keep" button of a book). The group then says how many copies are left to clean
   up; "Undo choice" makes it undecided again. The chips "Not decided" and "Decided" filter the groups.
2. Download the **cleanup list**: the copies you do not keep, as CSV (path, library, path in the library, size, format, reason,
   hash, ISBN or barcode number, the kept file, whether the library is writable) or as plain text with one full path per line for a script. The
   paths are the server's: in Docker they are the paths inside the container (for example `/comics/...`), so map them to your
   NAS folders. A book you keep in one group is never on the list because another group kept a different file.
3. Delete or move those files yourself and scan the library. Read-only libraries are never changed by the server. Only when
   every other copy of a group is in a **writable** library does the page offer "Delete the other copies" (after a confirmation).

If the kept file disappears (deleted, moved, its ISBN or barcode number changed), the group is undecided again.

![The Duplicates page: a group of three identical files with one kept and two to clean up, and a same-ISBN group](images/duplicates-keep.png)
*Duplicates with the copy to keep chosen: each group says why it is a group and which copies are left to clean up.*

- **Identical files**: books whose files have the same content hash (needs "Hash files", on by default), also across libraries,
  under any name.
- **Same ISBN**: books with the same ISBN (from ComicInfo, a barcode or edited by hand) whose files are not all identical: the same
  edition scanned twice, or a CBR next to its CBZ.
- **Same barcode**: books with the same barcode number that is not an ISBN (an EAN or UPC from ComicInfo or read from a cover), whose files are not all identical; some albums, newspaper and supermarket editions carry only such a code. Codes that
  every issue of a magazine or a US comic series shares (ISSN, press codes, US UPCs without the issue add-on) are never grouped.

Groups can be filtered by library and by reason. A library card shows how many groups have a book in that library. A converted
CBZ is never a duplicate: it belongs to its book (stored in the write folder), and the book is labelled "converted CBZ". Books
that share only some pages (an issue and the collection containing it) are not grouped.

Below the groups, **Series with the same name** lists the series that exist twice in one library, for example because their
books lie in two folders.

### Repeated pages (scanner credits, adverts)

Many scanned comics carry the same extra page: a scan group's credit page, a "scanned by" banner, a publisher's advert. Turn on
**Find repeated pages** in a library's settings (Edit, Scan; Komga's option "hash pages", off by default) and the server lists
such pages under **Libraries**, *your library*, **Clean up**, **Repeated pages**: each image with how many books and series have it and a
thumbnail. **Skip everywhere** makes the browser reader and the StripWolf app leave that page out of every
book that has it, also of books added later; **Keep** takes it off the list; **Undo** on the Skipped or Kept tab reverses a
decision. Files are never changed: the page keeps its number and the book its page count.

Finding them costs almost nothing: CBZ, CBR, CB7 and EPUB files store a checksum for every page, which the scan reads anyway. Only
pages whose checksum and size turn up in at least three different books are read once more, in the background, to confirm that
they are the same image. PDF pages are not compared.

### Collections and read lists

- A **collection** groups series (for example "Wolf Universe"). ComicInfo's `SeriesGroup` creates and fills collections.
- A **read list** is an ordered list of books across series (for example a crossover event). ComicInfo's `StoryArc` with
  `StoryArcNumber`, and `AlternateSeries` with `AlternateNumber`, create and fill read lists.

Both can be switched off per library (the "import ComicInfo" options). A library made in the browser starts with the read list
import off: these fields come from whoever tagged the file, not from the reader, so read lists stay the reader's own unless the
admin ticks the option. A read list or collection with no covers to show has no poster (no black square). Admins also create and edit collections and read lists by
hand ("Add to collection" on a series, "Add to read list" on a book). Reading from a read list moves to the next book of that list.

### Labels and shelves

A **label** is a word an admin gives a series (for example `bedtime` or `scary`): in the series' metadata editor, or by putting
the series on a shelf. Labels show on the series page (for admins) and are a filter of the library grid. They belong to the
series, not to a library, and follow its books when folders are renamed or moved, split or merged (see above); a scan never
removes one.

A **shelf** is a named view over labels, genres and tags: it shows every series with *any* of its wanted labels, genres or
tags, except series that have one of its *left-out* labels, genres or tags (leaving out always wins), optionally only from some
libraries. For example "genre science fiction, but never the label nudity". Tags count the series' own and its books' tags. A
shelf of only genres and tags fills itself from the metadata; to put series on a shelf by hand it needs a label. A shelf can mix series from several libraries. Admins make shelves on
the "Shelves" page or straight from a series page ("Shelves", then "Create and add"), and put a series on or take it off a shelf
from the series page or the shelf's own page; putting a series on a shelf gives it the shelf's first label.

A user can be limited to shelves (user editor, "Sees": "Only these shelves"): they then see only the series on those shelves, in
the libraries they may use, everywhere, also in the StripWolf app and through the Komga API. Libraries without anything on their
shelves are left out of their library list. This is how a child gets a hand-picked library; the shelves are not only for
children, and there is no separate age setting. Changing a shelf or its series takes effect at once, also in the app's next sync.
Each shelf counts by its own rule, so what one shelf leaves out does not hide the series of another. A Komga client sees the
same series; the user's Komga label rules (`labelsAllow`, `labelsExclude`) show the shelves' labels.

**Gone from disk.** When a series with labels is deleted for good (its trash emptied, its library removed), the server keeps a
small record of it: title, library, labels and the file hashes of its books. The shelf's page lists these under "Gone from disk".
When one of those files turns up again, anywhere and under any name, the series it lands in gets the labels back once the file is
hashed (library option "Hash files"), so the pick returns by itself. An admin can also forget a record.

![The Shelves page with the shelf "Bedtime" holding the series Paper Kites](images/shelves.png)
*The Shelves page.*

![The user editor's "Sees" choice: everything in the libraries above, or only the ticked shelves](images/user-shelves.png)
*Limiting a user to shelves.*

![A series page on a phone: cover, actions, metadata and the start of the book list](images/series-phone.png)
*A series page on a phone (390 px wide): the navigation folds into a menu.*

## Browsing and selecting many

**Library pages.** "All libraries" and each library show their series as a grid of covers with the number of unread books. It
can be sorted by title, date added, date updated, release date or number of books, in both directions, and filtered by read
status, genre, tag, publisher, language, age rating and label; the letters above it jump to the series that start with one. Sort
and filters are part of the address, so a list can be bookmarked. Going back from a series returns to the place in the list;
buttons at the edge lead back, to the top and to the bottom of a long page.

**Folders.** A library with folders inside folders has a "Folders" button: it opens the library folder by folder, as it is arranged
on disk.

**People and publishers** on series and book pages are links to everything by that person or publisher.

**Find books** (`/books/search`) looks for single books by many conditions at once: words, title, author, publisher, library,
read status, date added, and with **Expert filters** also file name, format, ISBN, barcode, page count and size, and more.
Details: [book-search.md](book-search.md).

**Selecting many.** "Select" above a list, the tick on a cover under the mouse, or a long press on a touch screen starts
selecting; Shift with a click ticks a range, "Select all" everything. Everyone can mark the selection as read or unread. Admins
can also:

- add series to a collection and put them on or take them off a shelf; add books to a read list or move them to another series;
- **Edit metadata** for all of them: add or remove single tags, genres, labels and authors, set status, reading direction,
  publisher, language or age rating, or shift book numbers. Empty fields change nothing, changed fields are locked;
- choose the cover automatically again ("Automatic cover").

**Comparing two books side by side.** To judge two scans of the same comic, or a smaller copy against its original:

- **Compare** when exactly two books are selected in a list, for example on "Find books" after a search;
- **Compare with…** in the **⋯** menu of a book page, which lists the books with the same ISBN or title first and searches for any other;
- **Compare** next to a book in a group of duplicates, with the copy to keep (else the first one);
- **Compare the pages tried out** before "Make smaller", and **Compare with the original** after it, and for an uploaded book that replaced another.

Both sides turn, zoom and move together. The arrows below one side turn only that one, for a scan with an extra or missing page;
from there on both turn together again. Each side shows its format, file size, and the page's pixels and bytes. Comparing is no
reading: no progress changes. It needs a tablet or a computer; phones do not offer it.

![Two scans of a comic side by side, the right one with an extra page in front, smaller and yellowed](images/compare.png)
*The same page of two scans.*

## Reading in the browser

How to read, step by step and with all settings and keys, is in the [user guide](user-guide.md#read). This section lists what
the reader can do.

The browser client is a single-page app served by the server itself. It has a home page (keep reading, up next, recently added
books and series, recently updated series), library and series browsing with filters, full-text search, collections, read lists, and book pages with all
metadata. A theme switch in the top bar toggles light and dark; until you choose, it follows the system setting. The layout
adapts to phones: the navigation folds into a menu and pages stack into one column.

**Customize** on the home page chooses which rows it shows and in which order, per user in the browser. "Up next" ("on deck" in
Komga) holds the next unread book of each series you have started and have no book in progress of. The recently added and updated
rows show the newest first and page back to the oldest with the arrows (or by swiping). **Mark new as seen** empties them: from then
on they show how many comics and series are new since, on every device you sign in on ("Undo" right after
takes it back). An admin can also clear them for everyone under Customize (useful after the first scan) and undo that. No
books are deleted, and the Komga API's lists stay as Komga's.

**Want to read** is each user's own list: the star on a book's or series' page, or "Want to read" for a selection, puts it there. It is
a row on the home page and a page in the menu, and reading ends it by itself. A series can be **set aside**: it stays out of
"Keep reading" and "Up next" until you read in it again. **Reading history** lists what you read and when, by day; you can remove
entries or clear it. All three are private to the user and part of the StripWolf API; the Komga API does not have them.

The library button next to **Customize** (with more than one library) narrows the whole home page, every row, to the libraries you
tick; **Only** keeps just one. The choice is saved per user in the browser, and a library added later is shown until you untick it.
**Mark new as seen** still counts for every library, also those not shown.

The UI is in **English, German (Deutsch) or Dutch (Nederlands)**: the first of the browser's languages that StripWolf has, else
English. **Account › Language** overrides it for that browser. Numbers follow the language (1.234 in German and Dutch); dates stay
`yyyy-MM-dd`. Your comics' own texts (titles, summaries) are never translated.

The **reader**:

- **Modes**: single page, **double page** (two pages side by side; the cover alone, like a printed book, optional), and
  **continuous scroll** (vertical strip, for webtoons).
- **Reading direction**: left to right, right to left (manga) and vertical. The default comes from the series metadata
  (ComicInfo `Manga`, an EPUB's `page-progression-direction`; the series takes the direction most of its books state, shown
  as "Reading direction" on the series page); webtoon series open in continuous scroll. A book can have its own direction (read
  from its file, or set and locked in the book editor; empty: the series' applies), which wins over the series'; the book page shows
  the direction the reader uses and whether it comes from the series. The account page's "Read manga right to left" (on by default,
  saved per user in the browser) can open right-to-left series and books left to right instead. A direction picked in the reader is
  remembered for the series (for a book with its own direction: for that book) and wins over all of these.
- **Screen stays on** while a book is open (Screen Wake Lock API): the account page's "Keep the screen on while reading" chooses
  off, 5 to 60 minutes after the last page turn or touch (10 by default) or as long as a book is open. Leaving the reader or
  hiding the tab gives the screen back to the device's timeout. Needs a browser with the API and HTTPS (or localhost); without
  them the device's timeout simply applies. The StripWolf app has the same setting.
- **Reading offline**: a comic you open is stored on the device while you read it, so reading goes on when the connection or the
  server goes away, also after closing the browser and opening the comic's address again. The progress is sent when the server is back; the newest reading of all
  devices wins. The comics opened last stay, up to a limit chosen on the account page (off, 512 MB to 10 GB, 1 GB by default);
  signing out removes them. **"Keep offline"** on a book or a series (all books or the unread ones) stores comics on purpose: they are loaded one after the other
  while the site is open, stay until removed and do not count towards the limit. The **Downloads** page lists what is on the device, its size and
  progress. Opened without a connection, the home page shows these comics, and the reader leads on to the next book if it is there, too.
  The reader's page thumbnails carry a tick when their page is on the device. Needs HTTPS (or localhost). Browsing the library needs the server.
- **Fit**: screen, width, height or original size; background black, gray or white.
- **Double pages**: in double-page mode a page declared a double page in ComicInfo, or a landscape page, is shown alone.
- **Hide white borders** (reader settings, key T; off by default, remembered per series): the empty light border around a scanned page is
  not shown, so the page is larger on the screen. Nothing is changed in the file. Careful on purpose: only a plain light border goes, a
  page number stays, and no side loses more than a fifth of the page. In single and double page mode; continuous scroll and panel by
  panel show the pages as they are. The StripWolf app has the same setting with the same rules.
- **Page types**: pages typed `Deleted` are always skipped; pages typed `Advertisement` (such as a scan group's page at the
  end) are skipped too, and not used as the back of the 3D book, unless "Skip advertisements" is turned off on the account page or in
  the reader (on by default, one choice for all series). An admin sets a page's type in the panel editor; it counts at once.
  Page numbers never change, so progress stays the same on every device.
- **Bookmarks**: the bookmark button (key B) marks the page on screen for you alone (also Shift+B), with a note if you like, and lists your
  bookmarks and those inside the comic (ComicInfo); both are marks on the page slider. The book page shows your bookmarked pages,
  and "My bookmarks" in the menu shows those of all books. They are shared with the StripWolf app through the server.
- **Panel by panel** for comics with panels (the frames of an ACBF document, `docs/panels.md`): the panels button in the top bar
  or key P zooms to one panel at a time and darkens the rest (following the outline of a panel that is not a box); turning goes to the next panel, then to the next page. Single page
  mode only. The book search finds such comics ("With panels").
- **Panel editor** ("Edit panels" on the book page, for admins and users with "Edit panels"): draw the panels of each page as
  boxes or, with the polygon tool, as outlines corner by corner (corners can be moved, added and removed), put them into reading
  order and mark the page checked, with the keys of StripWolf's PanelBench label editor. Saved as you go; only checked pages are
  read panel by panel. In the reader, the pencil (or key E) opens the page being read in this editor, and leads back to it.
  "Save panels into the file" writes the checked pages' panels into the CBZ's ACBF document (a new `book.acbf` when it has none)
  for books in a writable library. The side bar also sets each page's type (cover, story, ad, ...) and double page; they win
  over ComicInfo.xml and go into it with the panels. See `docs/panels.md`.
- **Thumbnail strip** under the page slider, with labels for special pages (cover, ad, letters, back cover, …); it can be hidden.
- **Pan and zoom** in single and double page mode: pinch, double tap (or double click) where to zoom in, Ctrl+wheel or a
  touchpad pinch, and + / − on the keyboard; up to 500 %. A zoomed page moves with a finger, by dragging with the mouse, with the
  wheel and with ↓ ↑ / Space (which turn the page once its end is on screen); a swipe that starts at the page's edge turns it. A
  badge shows the zoom and brings back the whole page (also 0 or another double tap). A new page starts unzoomed. Continuous
  scroll keeps the browser's own zoom.
- **Navigation**: keyboard, tap or click zones (left and right third turn pages, the centre shows the toolbar; in the paged modes a tap waits a quarter of a second for a possible double tap), swipes, mouse
  wheel, the slider and "go to page". At the end of a book it offers the next book of the series (or read list); "Close" on that card (and on the one at the start of
a book) leaves the reader for the book details, a tap outside it or Esc keeps reading.
- **Keyboard**: arrows (they follow the reading direction), Space / Shift+Space, Page Up / Page Down, Home / End, F (fullscreen),
  D (double page), C (continuous), R (direction), W (fit), T (hide white borders), G (go to page), B (bookmarks),
  Shift+B (bookmark this page), P (panel by panel), E (edit this page, with "Edit panels"), M (toolbar), + / − / 0 (zoom), ? or H (help), Esc (close).
- **Full screen** stays on from book to book and while a page is edited; it ends when the reader is left. Browsers end it themselves when
  another app or tab is opened.
- **Progress** is saved while reading (also when the tab closes) and shared with the StripWolf app through the server. Reaching the
  last page marks the book read.
- The next pages are preloaded. Settings are remembered per series in the browser.
- Reading stays fast while a scan or conversion runs: the first page is loaded before anything else, and the server gives
  readers priority over background work (see "Readers before background work" in `docs/architecture.md`).

On a book page the cover stands as a **3D book** whose thickness follows the page count; it turns with the mouse or a finger, and
shown full size it can be turned over to its back cover (a wrap-around scan shows its own back and spine). Wide covers stay flat.
**Account › Show the book cover as a 3D book** turns it off.

The **search** box in the top bar searches everything you may see; with more than one library, or with shelves, **Search in** limits
it to one library or shelf.

![Two pages side by side in double-page mode, as in an open book](images/reader-double-page.png)
*Double-page mode: two pages as one spread.*

![The reader with the bookmarks panel open; the thumbnail strip labels the inner cover, cover, ad, letters and back cover pages](images/reader-bookmarks.png)
*Bookmarks and page types from ComicInfo.xml: the bookmark list, marks on the slider and labelled thumbnails.*

![A book page with one row of actions (Read, and icons for mark as read, keep offline, download and edit) and the open More menu with the actions for reading, details and the file](images/book-page.png)
*A book page as an admin sees it, with its **⋯** menu open: the row holds what is used most, the menu the rest. The "Details" block below holds the extra ComicInfo fields.*

## Uploads, replacing and deleting

**Uploading** (users with the "Upload comics" right, and admins): the "Upload" page takes CBZ, CBR, CB7, CBT, PDF, EPUB and ACBF files
by drag and drop or a file picker, into a library, and asks where the books go: **Detect automatically** (the default) places each file like the
[import folder](#import-folders) does: into the series its ComicInfo.xml or file name points to ("Asterix 05.cbz" joins Asterix),
renamed to "Series 05 - Title", and as a one-shot when that is not clear. **Into a series** takes a series folder (an existing one
or a new name, autocompleted) and keeps the file names. **As one-shots** puts the files into the library's one-shots folder (a
folder per book when it has none). Nothing lands directly in the library's top folder. The file goes into the library's root when that is writable, else into its write folder; a series that already
exists in the library is joined, even when its files are in the read-only root. Files are sent in chunks: large files work, uploads can be paused and resumed (also after a lost connection),
and they continue while you browse. The server checks each file again: size (`UploadMaxBytes`, 2 GiB), format by content, the
archive must have pages, not be encrypted and not be a zip bomb, and enough free disk space must remain. A name that already exists
in the folder is refused; files are never overwritten. The StripWolf app ("Upload to server" in a comic's information) first asks
the server whether the library already has the comic (`POST uploads/check`: the same file, or the same ISBN or barcode) and shows
the doubles before it uploads; the server itself never refuses a double.

![The upload page with a library and series folder chosen, the drop zone, and a queue with one finished and two refused files](images/upload.png)
*Uploading: refused files say why (here: not a comic format).*

![The upload page on a phone](images/upload-phone.png)
*The same page on a phone.*

**Replacing a book** ("Replace with another file…" on the book page; needs the "Replace books" right on top of "Upload comics",
or an admin): the new file is uploaded into a library's write folder as a **new book**, and the original is **only hidden**, never
overwritten or deleted. This works for books in read-only libraries too. The replacement takes the original's place: number,
hand-edited details, every user's read progress and read list positions. Deleting the replacement brings the original back.
Replacing a replacement builds a chain. A file name alone never makes an upload a replacement.

![The confirmation before replacing: the original file is never changed or deleted, only hidden](images/replace-confirm.png)
*Replacing asks for confirmation and says what will happen.*

**Deleting** ("Delete file", confirmed): only files in a write folder or a writable root, by an admin or the user who uploaded the book. The file is
deleted from disk and the book from the catalogue. This is the only way the server ever removes a file.

## Conversions and ignored files

**Conversions** (**Libraries**, *your library*, **Conversions**). One background worker converts books to CBZ, one at a time, and always gives
way to readers: comic PDFs, comic EPUBs and solid RAR/7z archives, right after each scan (`ConvertOnScan`, on by default). Where
the CBZ goes:

- if the library option "Convert PDFs and comic EPUBs to CBZ" is on and the library has a write folder (or a writable root):
  stored there, in `.stripwolf-converted/`, **for the same book** (`Saga 1.pdf` becomes `Saga 1.cbz`, or `Saga 1.pdf.cbz` when a
  `Saga 1.epub` beside it has that name already). The book stays where it is, in its library and series, with
  its read progress, details, collections and read lists; from then on its pages and its CBZ download come from the stored
  CBZ. The original file is never changed;
- otherwise into the server's conversion cache in `/data/cache/converted` (bounded by `ConvertedCacheMaxBytes`, 5 GiB; up to
  80 % of it for conversions made ahead of time). When that share is full, the remaining books are converted the first time someone
  opens them.

In the library editor, "Write folder" takes the folder, and a line under "Convert PDFs and comic EPUBs to CBZ" says where the
CBZs will go (the write folder, the root, or the server's cache only). The server checks the folder (400 when it lies inside a
library or cannot be written). If the write folder goes missing later (an unmounted disk), nothing is stored and nothing is
deleted: the books are converted into the cache as for a library without the option, the server logs it once, and the
Conversions page names the library and the reason until the folder is back. A stored CBZ whose original file was deleted is
removed after the next scan. Folders left empty in the write folder and the import folders are removed within about two hours.

The page shows the running book with its progress, the waiting books ("Convert now"), failures with their reason ("Retry"), and
the cache use. Anyone with the download right can also get any comic PDF, EPUB or solid archive as CBZ ("Download as CBZ" on the
book page).

![The Conversions page: what is being converted now, the waiting books, the cache use and failed conversions](images/conversions.png)
*The Conversions page when the queue is empty.*

**Make a book smaller** (book page, admins). Some books take several times the bytes anyone can see. When a comic archive is larger than
300 MB, takes more than 2 MB per page and is likely to get much smaller, its page says so; other books show nothing. **Try to make it
smaller** writes a few pages again and shows what you can choose from, each with its expected size and a page beside its original:

- **Lighter pages** (recommended, for books with very large pages): those pages are scaled down to the size of an ordinary scan. They
  also show faster in the browser and the app.
- **Full resolution**: every page keeps its size, for zooming in far.
- **Smallest file**: every larger page is scaled down to the height of a 4K screen. A whole page stays sharp, but you lose detail when
  you zoom in.

**Compare the pages tried out** opens all of them side by side with their originals: turn and zoom as in any comparison, switch between
the choices above the pages, and make the copy from there (not on a phone, whose screen is too small to judge a scan).

The server picks the format for each page: colour pages stay in colour, black and white line art is stored with 16 greys. No page gets
larger. Pages in printing colours (CMYK, as in files made for a print shop) get screen colours: they look the same on a screen, but the
information for printing is lost once the original is deleted. The page says so before you decide. **Make smaller** then writes the copy, ahead of all background work, and the book is read and downloaded as that
smaller copy. **The original stays** until you have checked the result: **Compare with the original** shows both side by side. Then

- "Back to the original" deletes the smaller copy, or
- "Delete the original" (after a confirmation) keeps only the smaller copy. In a library the server only reads, delete the original
  file by hand; the next scan puts the smaller copy in its place in the write folder. See also "Files on disk" below.

Either way it stays the same book, with its read progress, details and lists. The library needs a write folder (or a writable
root); PDFs and EPUBs are not offered. After a restart of the server, a copy that was still waiting has to be asked for again.

![The choices for a manga of very large pages: lighter pages or full resolution, with a page of the original beside the smaller one](images/make-smaller-choices.png)
*What a smaller copy would be like, after a few pages were tried out.*

![The note on the book page of an oversized comic after "Make smaller": both sizes, and the buttons to go back or to delete the original](images/make-smaller.png)
*The smaller copy is ready; the original is still there.*

**Files on disk** (**Libraries**, *your library*, **Clean up**, admins). It shows what can be tidied up in the library's folders. The card on the Overview tab says so too ("191 books outside the library folder") and leads here, for example after
you made a library writable. The number on the tab counts the books that can be moved. Nothing here ever happens by itself.

- **Uploaded and imported books outside the library folder**: a read-only library keeps them in its write folder. Once the library is writable,
  "Move into the library" moves them to the same series folders in the library itself. They keep their read progress, details and
  lists, and are not read again. A book whose file name the library has already stays where it is (the log says so).
- **Originals of converted books**: converted books and smaller copies keep their original on the disk. "Replace originals" deletes the originals
  **for good**, and each converted file goes to the folder its original was in. The books keep their read progress, details and lists.
  The server checks every converted file before it deletes the original; one that is damaged, or whose original changed since the
  last scan, is left alone (the log says why). Smaller copies are included, so look at them first. Press the button again for later
  conversions.

Both need a writable library: a read-only one shows what there is, and "Library settings" opens the settings with "Root is writable". The
folder must be writable for the server, in Docker too (no `:ro` on the volume). Keep the write folder in the settings.

![Files on disk: a writable library with books to move and originals to replace, and a read-only one](images/files-on-disk.png)
*What can be tidied up in a library.*

**Ignored files** (**Libraries**, *your library*, **Clean up**; the number on the tab counts what waits for a decision). It lists files kept out
of the catalogue (text books, files an admin ignored) and files that need a decision (PDFs the server could not classify,
unreadable, encrypted or unsupported files, and books with damaged pages: which pages and what is wrong with them), with
library, path, size, format, reason and dates. Per file: "Treat as comic" (include it), "Keep", "Ignore", "Undo", and a download
link. A PDF that needs a look (or is a text book) says why: how many of the sampled pages looked like comic pages, text or
neither, how many a comic needs, and per page (with a link into the reader) how much of it pictures cover and how much text is
on it (lettering in short lines, or lines of running text). Shop-bought digital comics, whose balloons are real text over the
art, count as comics by themselves. Every file the server sorted by itself (needs a look, text book, unreadable, damaged pages,
encrypted, unsupported) also gets "Check again", which reads just that file again with today's rules (`POST
admin/ignored/{id}/check-again`): for a file that was repaired or replaced (a normal scan already re-reads a file whose size or
modification time changed, but not one whose repair kept both), or after an update that recognizes more files, such as PDF scans
fitted to a page with margins or PDFs with an invisible OCR text layer that once counted as text books. "Check all again" above
the list does that for every such file the filters show, as one background task that counts down the files left (on this page
and on the Overview tab). A PDF whose CBZ the library stored gets that CBZ made again afterwards, with today's page rendering
(margins cut to the picture). Your own decisions (ignored, treated as comic) stay. The row shows that the check is queued (or
waits for a paused background work) or running until it ran, then "Checked again …: still failing" with the time when the file
is still broken; a fixed file leaves the list with a note. Pressing it again meanwhile queues nothing more. Decisions are stored
by library and path, so they survive rescans. A file with pages shows a small cover, its name opens its book page, and
**"Look"** opens it in the reader to decide what it is (also text books kept out of the catalogue). On a tablet or a narrow
window the rows turn into cards. Admins can also take any book out of the catalogue with "Ignore this file" on its book page.

![The Ignored files page: filters by library and reason, and rows for an unreadable PDF and two text books](images/ignored-files.png)
*Ignored files: text books can be included with "Treat as comic".*

## Users, rights and the StripWolf app

**First start**: the first person to open the server in a browser creates the admin account ("claim", as in Komga). Alternatively
set `StripWolf__AdminEmail` and `StripWolf__AdminPassword` to create it at startup. Claim the server right after starting it.

### Setup wizard

On a new server the browser then opens a wizard that goes through the most important settings in small steps, each with an
explanation and a value that suits most servers. First come the settings of the whole server:

| Step | Asks | Starts with |
|---|---|---|
| Welcome | The language of the pages | The browser's language |
| How hard may the server work? | Speed of the searches, another speed at night, a processor limit, the temperature guard | Quiet, no limit, temperature guard on |
| How do other devices reach it? | The server's name and public address | The address the browser uses |
| Backups and updates | Scheduled backups and the check for new versions | Both on |

Then comes the first library:

| Step | Asks | Starts with |
|---|---|---|
| Where are your comics? | The folder of the library, its name and the languages of its file names | Every format; the first scan starts at once |
| May StripWolf store files? | Whether uploads and converted copies may be stored: not at all, in a separate write folder, or in the comic folder itself | Only reading; with a place to write, PDFs and EPUBs are converted to CBZ |
| Titles, authors and summaries | Barcode search, online lookup, text recognition; keys for Metron and Google Books | Barcode search and online lookup on, text recognition off |

The last page shows the scan and offers to add another library, more users (with a link to choose their own password) and the StripWolf app.

**Every further library** uses the same steps: "New library" on the **Libraries** page opens them. "Show all options at once instead"
leads to the editor with every option, which "Edit" also opens later.

![A step of the setup wizard: whether StripWolf may store files, with three answers and what each means](images/setup-wizard.png)
*Each answer says what it means; the first one is the safest.*

On a new server every step can be skipped, and so can the whole wizard. "Save and continue" saves a step at once, so you can also leave
in between: the home page then offers to go on. The online lookup sends ISBNs and UPCs to the catalogues only after its step was saved.
To go through the server's steps again later, choose "Set up step by step" on the **Settings** page; it then shows your current values and
changes only what you change.

**Users and rights** (admin page "Users"). Each user sees all libraries (including future ones) or a chosen set. Rights:

| Right (role) | Allows |
|---|---|
| Administrator (`ADMIN`) | Manage libraries, users, metadata, collections, read lists, conversions and ignored files; upload, replace and delete files |
| Download files (`FILE_DOWNLOAD`) | Download book files (also as CBZ) |
| Page streaming (`PAGE_STREAMING`) | Read pages (browser reader, StripWolf, Komga clients) |
| Upload comics (`UPLOAD`) | Upload books into writable libraries; delete one's own uploads |
| Replace books (`BOOK_REPLACE`) | With "Upload comics": replace a book with another file (the original is hidden, not changed) |
| Sync to other servers (`SERVER_SYNC`) | Another StripWolf Server may copy books from the libraries shared for syncing with this user's API key |
| Edit panels (`PANEL_EDIT`) | Draw and correct the panels of pages in the panel editor |

The first admin gets every right. A new user gets none of them by default. As in Komga, "Administrator" does not include
"Download files" or "Page streaming": an admin who should read or download needs those too. Komga's `KOBO_SYNC` and `KOREADER_SYNC` roles can be
stored through the API but have no effect (there is no Kobo or KOReader sync). Details: [api-auth.md](api-auth.md#roles).
The browser shows only what the server allows the user: "Read" and "Continue" need "Page streaming" (without it the book page
says so), "Download" and the CBZ download need "Download files", creating and editing collections and read lists (and "Add to
collection/read list") need "Administrator", upload and replace follow "Upload comics" and "Replace books".

![The user editor with the roles Administrator, Download files, Page streaming, Upload comics and Replace books, and the library access list](images/user-editor.png)
*The user editor: rights and library access.*

**New users choose their own password.** In "New user", leave the password empty: the page then shows a one-time **setup link**
to copy, send by email (from your own mail program) or scan as a QR code. Whoever opens it sees the account's email address,
chooses a password and is signed in. The link works once, for 7 days (`SetupLinkDays`), and the Users page says who has no password yet
and whose link has expired. For a user who forgot their password, the key button on the Users page makes such a link too (or sets
a password, as before). Details: [api-auth.md](api-auth.md#setup-links).

**Passwords** are stored as salted PBKDF2 hashes; failed sign-ins are slowed down per address and per account. Browser sessions
last 12 hours, or 30 days with "remember me".

**File locations** (Account page, "File locations"): the series page shows the series' folder and the book page the book's file
on the server. On by default for admins, off for everyone else; each user can switch it in their browser (saved per user, in
`localStorage`). It only changes what the browser shows: the Komga API returns `url` to every user, as Komga does.

**Sign in on another device** (Account page): a QR code or short code signs in a tablet or another computer in its browser
without typing the password; without a camera, the other device takes the code at "Sign in with a code from another device". It
works once and for the same few minutes as an app's code. **Sign out everywhere** ends all browser sessions of the account; API
keys, and so connected apps, stay.

**A lost password.** "Lost your password?" on the sign-in page tells a user to ask an admin for a setup link. An admin nobody
else can help sets `StripWolf__ResetAdminPassword=true`, restarts the server and enters the one-time code from its log on that
page: [install.md](install.md#a-lost-admin-password).

**API keys** (Account page): for the StripWolf app and scripts. A key is shown once; the server stores only a keyed hash. The
list shows when each key was last used, and a key can be revoked at any time.

**Connecting the StripWolf app** (Account page, "Connect the StripWolf app"): the page shows a QR code and a short code (like
`RM2T-2694`). Scan the QR code with the app, or type the short code; the app then gets its own API key for your account. A code
works once and for 5 minutes (`PairingMinutes`). The page warns when the address in the code would not work from a phone
(localhost, plain http, private addresses). Set `PublicUrl` to the address your devices use (for example
`https://comics.example.org`) so the code carries that address by default.

![The Connect the StripWolf app panel with the server address, a device name, a QR code and the short code](images/pairing.png)
*Pairing the app. The warnings appear because this example uses http://127.0.0.1.*

## Syncing from other servers

**Libraries**, **Sync from other servers**: copy the comics you do not have yet from a friend's Komga or
StripWolf Server into your libraries (their write folders). Add the remote with its kind, address and an API key of an account
there (Komga: with "Download files"; StripWolf Server: with "Sync to other servers" and the libraries shared), map each of its
libraries to one of yours (suggested by name or language: his Dutch into your Dutch, his English into your English) or "Don't
sync", and pick a schedule (daily by default). Everything in a mapped library is synced: exclude single series on the remote's
page, or skip series by their labels on the remote; the choices are remembered. A series you already have in the mapped library
gets the new books; a series you have only in another library, or several of that name, waits on "Needs a decision" (approve the
suggestion, pick another place, or ignore it), unless "Keep everything in the mapped library" is on (for a separate "From Tom"
library). New series can get a label of yours for shelves. A book counts as present when the file hash, the ISBN or the file
name and size match a book here, or when it was copied before (deleting a copy does not bring it back). "Check only" lists what
would be copied, "Sync now" copies, and every run leaves a report (duration, books and bytes copied, failures). Speed limits for
downloads and for what this server sends to other servers keep a sync in the background. A StripWolf Server is only synced
through its own sync API, never through its Komga API, so its sharing rules always apply. Details:
[remote-sync.md](remote-sync.md).

## Import folders

**Libraries**, *your library*, **Import**, **Import folder**: give a library an import folder (for example where a Humble Bundle
download lands) and drop new books there. The server reads each file once it has stopped changing, gathers what it says about
itself (ComicInfo.xml, EPUB metadata, file and folder name, the back-cover barcode and the online catalogues when the library
has those turned on) and, when it is sure (two sources agree on a series, or the series exists already, and the album number is
free and the book is not there yet), copies it into the library's write folder: into the existing series' folder or a new one,
renamed to "Series 05 - Title". Everything else waits on the Import page with the reason and the clues: accept the proposal,
choose a series (or name a new one), number and title, check again, or set the file aside. Duplicates (same file or same ISBN)
are never placed by themselves. "Ask first" mode makes every file wait. Every file operation is journaled, so a placement can be
undone; originals are kept for 10 days (or deleted at once with "Delete kept files now"). Files that are no comics (`.nfo`,
`.nzb`, loose images such as `cover.jpg`; the list is an option of the folder) are cleaned up the same way: moved aside, then
deleted after 10 days. Your existing books and folders are never touched. Details: [imports.md](imports.md).

## Import from a remote server

**Libraries**, *your library*, **Import**, **Import from a remote server**: pick single comics from a friend's Komga or StripWolf
Server instead of syncing whole libraries. Search its series, tick the books: they are downloaded into the import
folder of the library whose page you are on, one at a time and imported like any other file. Books you already have are marked
and not ticked. The list **Downloads** shows what is running, waiting and failed ("Try again").

The servers are kept once under **Remote servers**, for this and for the sync; "Sync this server's comics" decides per server
whether it is synced at all. Details: [imports.md](imports.md).

## Moving books to another series

A book belongs to the series of the folder its file lies in. **Move to another series** (admins) shows it in another series of its
library instead: on the book page, in the book editor below the series title (that field renames the series for all its books), and in
the bar of selected books for many at once. It happens at once and changes no file, so it works in read-only libraries too. The book
keeps its read progress, details and lists; every scan keeps it there, also when the file or the series' folder is renamed. A series
whose last book moves away disappears. "Back to the series of its folder" in the same dialog undoes it, as does "Take out" in the
list "Books shown in another series" on the page Loose books. Details: [loose-books.md](loose-books.md).

## Loose books

**Libraries**, *your library*, **Series**, **Loose books**: books that lie directly in a library's folder or in its one-shots folder are
one-shots. The page lists them with the series each probably belongs to, found the same way as for import folders (ComicInfo.xml
and the file name, an existing series of that name). "Sure" means: one existing series, its album number is not in that series
yet, and no book of a series is the same book (same file or same ISBN). Join one with a click, pick another series, or "Join all
sure ones". A join changes no file: the server shows the book in that series everywhere (browser, app, Komga API), keeping its
read progress, and every scan keeps it there. "Take out" makes it a one-shot again. Nothing is joined by itself. Details:
[loose-books.md](loose-books.md).

## Missing books

**Libraries**, *your library*, **Series**, **Missing books**: the series with gaps in their numbers. The server looks for the missing books on
your remote servers in the background and shows series with books found there on top. Tick the books you want and press
"Retrieve missing": they are downloaded into the library's import folder and imported like any other file. Newer books than your
last one are offered too, but not ticked. "Check now" looks a series up at once; mark a series as complete or ignore a number
that never existed to take it off the list. The series page shows an admin the same for its series: the gaps, which remote
server has them (with a link to retrieve them) and the issues a catalogue lists that you lack: Metron or the Grand Comics
Database, which also knows European albums. You pick the series there with "Find in catalogue", or, with a free
[comics.org](https://www.comics.org) account in the Settings, the server finds the lists of your series by itself, little by
little. Details: [missing-books.md](missing-books.md).

## For API clients

The **Komga API** (`/api/v1/...`, `/api/v2/...`) is strictly Komga: Komga's field names, paging and sorting, search conditions
and status codes, and nothing more, so Komga clients can browse and read with it. It has no administration and no editing: libraries,
users, details, covers, collections and read lists are changed in the browser or through the StripWolf API. Authentication is an `X-API-Key` header, HTTP Basic, or the
browser's session cookie. The remaining deliberate differences are listed in [komga-compatibility.md](komga-compatibility.md);
sign-in in [api-auth.md](api-auth.md).

The **StripWolf API** under `/api/stripwolf/v1/` is complete on its own and is what the browser uses (and the StripWolf app
should use): every Komga endpoint again, with the StripWolf additions (ComicInfo details, page types, solid and content-kind
flags, writable libraries, the extra roles and book search conditions), plus endpoints for fewer round trips: a capabilities
document, an incremental `sync` (all changes since a cursor), a whole library's series in one response, many covers in one
request, batched read progress, resumable uploads with a duplicate check beforehand, CBZ downloads and conversions, pairing, and the admin views for conversions and
ignored files, the remote sync and the import folders. Wire formats and examples: [stripwolf-api.md](stripwolf-api.md).

**Server-sent events** (`GET /api/stripwolf/v1/events`, and Komga's `GET /sse/v1/events` without the StripWolf events) tell
clients what changed, with Komga's event names and payloads, filtered by what each user may see:
[komga-compatibility.md](komga-compatibility.md#server-sent-events).

## Running it

The full installation guide (the folders and what each is for, Synology, Tailscale, backups, standalone downloads for Windows,
macOS and Linux): [install.md](install.md).

The image is `ghcr.io/dapplo/stripwolf-server`, for x64 and arm64. Tags: `latest` and `main` are the newest build of `main`, each
of those builds also has its pre-release version (`0.2.0-ci.137`, as the GitHub pre-release); a release has its version (`1.2.0`,
`1.2`) and the newest stable one is `stable`. It contains a single
native binary, runs as a non-root user (uid 1654) and listens on port **25600**.

| Path | Use |
|---|---|
| `/data` | Database, thumbnails, caches, upload temp files and `secret.key`. The server backs up the database and the secret itself (below) |
| `/backups` | Optional: the backup folder on another disk or share (`StripWolf__Backup__Path=/backups`), writable by uid 1654 |
| `/library` | Optional write folders of your libraries (uploads, replacements, stored conversions), for example `/library/comics`; must be writable by uid 1654 |
| `/comics` (any path you choose) | Your collection, mounted read-only |

```bash
docker run -d --name stripwolf --stop-timeout 30 -p 25600:25600 \
  -v stripwolf-data:/data \
  -v /volume1/comics:/comics:ro \
  -v stripwolf-library:/library \
  ghcr.io/dapplo/stripwolf-server:latest
```

```yaml
services:
  stripwolf:
    image: ghcr.io/dapplo/stripwolf-server:latest
    restart: unless-stopped
    stop_grace_period: 30s   # time to save unfinished work when stopping (Docker's default is 10 s)
    ports:
      - "25600:25600"
    volumes:
      - stripwolf-data:/data
      - /volume1/comics:/comics:ro
      - stripwolf-library:/library
    environment:
      StripWolf__PublicUrl: "https://comics.example.org"   # optional: the address your devices use
volumes:
  stripwolf-data:
  stripwolf-library:
```

**Backups** (docs/backup.md): the server backs up its database with the server secret every 6 hours when something changed, before
every upgrade, before a library is deleted and before a restore; each copy is checked, and old ones are thinned out to about 20 (the
last day, a week of days, five weeks, six months), never letting an emptied database push out the last normal backup. The Backups page
(Administration) lists them with what they hold, downloads, uploads and restores them in one click (the server restarts on the backup,
apps load everything again, the libraries are rescanned for newer files) and warns while the backup folder is on the same disk as the
database. When the database is missing or damaged at start, the server opens a recovery page with the newest backup already
recommended instead of starting empty; without a browser, drop a backup into the data folder as `restore.zip` or set
`StripWolf__Backup__RestoreFrom=latest`.

**Identification file** (on the Backups page): the barcode and OCR results of all books as one small download. A server set up
afresh takes it, and does not have to search the same files again, which can save days. Details:
[identification-file.md](identification-file.md).

**Stopping** (`docker stop`, or Ctrl+C in the window of the standalone server) is safe at any time: scans, analysis,
hashing, conversions, barcode reading and ISBN lookups that were interrupted continue after the next start, and an app resumes an
interrupted upload (architecture.md, "Stopping and starting again").

Then open `http://<nas>:25600`, claim the server, and add `/comics` as a library with the write folder `/library/comics` (if you
want uploads and stored CBZ conversions). For HTTPS put a reverse proxy in front and set `StripWolf__ForwardedHeaders__Enabled=true`.
`docker run --rm ghcr.io/dapplo/stripwolf-server:latest --self-check` checks that PDF rendering works in the image.

**Settings** are environment variables `StripWolf__<Name>`. The most useful ones (all of them: [architecture.md](architecture.md#configuration)):

| Setting | Default | Meaning |
|---|---|---|
| `AdminEmail`, `AdminPassword` | unset | Create the first admin at startup instead of the browser claim |
| `PublicUrl` | unset | Address apps use to reach the server (pairing codes) |
| `ScanOnStartup` | `true` | Scan every library when the server starts |
| `ScanWorkers` | 0 (processors, at most 4) | Books analyzed at the same time during a scan |
| `ScanDiskReads` | 0 (no limit) | Books read from disk at the same time during a scan; for spinning disks try 1 per disk of a mirror. Each library can set its own in the library editor ("Books read from disk at once") |
| `IdentificationSpeed` | `QUIET` | Books the barcode search and the OCR search at the same time: `QUIET` (one), `BALANCED` (half the processors) or `FAST` (all processors but one) |
| `IdentificationSlot` | (none) | A time slot of every day in which `IdentificationSlotSpeed` counts instead of `IdentificationSpeed`, written `HH:mm-HH:mm` (`23:00-07:00`: over midnight), in the server's time zone (the container's `TZ`; the image carries the time zone database); a running search changes over at its next book (`IdentificationWorkers.Speed`) |
| `IdentificationSlotSpeed` | `FAST` | The speed inside `IdentificationSlot`: `QUIET`, `BALANCED` or `FAST` |
| `HelpersReplaceServer` | `false` | While a helper has books to search ([helpers.md](helpers.md)), the server's own barcode and OCR search rests |
| `CpuLimitPercent` | `100` (no limit) | The most of all processors the server uses while background work runs (10 to 99): the work rests in between; reading is not slowed down |
| `HeatGuard` | `true` | Slow down background work when the processor runs warm, pause it when it runs hot, go on by itself when it cooled down |
| `HeatSlowCelsius`, `HeatPauseCelsius` | `0` | The thresholds in °C; 0: 20 and 10 °C below the limit (75 and 85 °C on a Synology, which shuts down at 95 °C) |
| `HeatCoolDownCelsius` | `5` | How far below a threshold the temperature must stay for 30 s before the work speeds up again |
| `HeatSensor` | (none) | The sensor to go by (the Server page lists them); empty: the hottest processor sensor |
| `HeatLimitsFile` | `/synology/scemd.xml` | Mount a Synology's `/usr/syno/etc.defaults/scemd.xml` here (read-only) to use the model's own shutdown temperature |
| `IdentificationReadAhead` | false | While the barcode search or the OCR searches a book, the next one is read into the file cache (Linux; can help on hard disks) |
| `ImageWorkers` | 2 | Concurrent image decode/encode operations |
| `MaxImagePixels` | 100 000 000 | Larger images are not decoded whole; covers and smaller copies of JPEG and PNG pages work up to 4 times as many |
| `LibraryRoots` | empty | When set (`StripWolf__LibraryRoots__0=/comics`), library folders must be inside these |
| `ConvertOnScan` | `true` | Convert comic PDFs/EPUBs and solid archives to CBZ after each scan |
| `ConvertedCacheMaxBytes` | 5 GiB | Disk space for CBZs in the conversion cache |
| `PageCacheMaxBytes` | 2 GiB | Disk space for rendered PDF pages |
| `UploadMaxBytes` | 2 GiB | Largest uploaded file |
| `SessionHours`, `RememberMeDays` | 12, 30 | Browser session lifetime |
| `ForwardedHeaders__Enabled` | `false` | Trust `X-Forwarded-*` from a reverse proxy |

**Resources.** The server is a native binary without a .NET runtime and keeps its work bounded: files are streamed rather than
loaded whole, caches have size limits, image work runs on `ImageWorkers` threads and conversions one at a time. The first scan of
a large collection is the most expensive part (every book is opened once); later scans only open new or changed files. A minute
after the last request or task (`IdleTrimSeconds`; with clients asking all the time, every ten minutes once no background work
runs) the server gives the memory it used for the work back to the system, so an idle
server stays at about 55 MiB (28 MiB of it its own, the rest code pages the system can reclaim) however much it did before. Books
that background work (scans, barcode and OCR searches, conversions) has finished with are dropped from the system's file cache, so
Docker and Synology's Container Manager, which count that cache as the container's memory, do not show the whole library in RAM
after a scan. Measured numbers: [benchmarks.md](benchmarks.md).

### Background work

Scans, imports, hashing, barcode and text searches, catalogue lookups and conversions run in the background, and readers always go
first. An admin can see and steer them:

- **See it**: "Background work" on **Libraries** lists what runs now, what waits and in which order, what the
  helpers do, and the conversions; a library's page lists only its own work.
- **Pause it**: **Pause background work** there stops everything after the current book until you resume it, also across restarts.
  Reading goes on, and so does what someone starts directly for one book or series.
- **Order it**: **Background priority** in a library's settings (High, Normal, Low) decides whose hashing, conversions, searches
  and panels come first. Low waits until all other libraries are done. Scans are not affected.
- **Limit it**: a processor limit (`CpuLimitPercent`), and a speed for the barcode and text searches with an own time slot, for
  example fast at night.
- **Keep it cool**: the temperature guard slows the work down when the processor runs warm and pauses it when it runs hot; a
  notice says so on the Libraries page. The Server page shows the temperature. It works on Linux, where the system reports a
  sensor.

The processor limit, the search speed and the temperature guard are also on the Settings page. How it works:
[architecture.md](architecture.md).

### Helpers

Searching covers for barcodes and imprint pages for ISBNs takes a NAS long. The admin page **Helpers** lets a faster computer on
the same network do it: it runs the same program, connects with a one-time code, and sends back what it found. When it stops,
the server goes on alone. Details: [helpers.md](helpers.md).

### Watching the server

The admin page **Server** shows what the server uses right now: the RAM it occupies, the highest so far, what it needs after giving
memory back when idle, the .NET heap, SQLite's cache, the threads and the memory available to it; the processor use since the start
and since the last refresh; how long it has been running, its version and runtime; and the data folder: where it is, the database
with its write-ahead log, the covers, the PDF page and converted CBZ caches against their limits, and the free disk space.
"Free memory now" gives memory back at once instead of waiting for the idle minute. The page loads only when opened or refreshed,
and looking at it does not count as activity, so it neither slows a scan down nor keeps the server from giving memory back.

**Updates.** The Server page also says whether a newer version was released, with the release notes of every newer one: the
server asks GitHub a few minutes after it starts and then every 12 hours ("Check now" asks at once; Settings, **Updates** turns the
check off or offers pre-releases, every merge to main, on a stable server). The standalone downloads update themselves with
**Install ... and restart**: the download is checked against the release's SHA-256, must pass its `--self-check`, and replaces the
program files while `data/` and `appsettings.json` stay; the old version is kept in `.update/previous/`. The Docker image is updated
from outside (Container Manager, `docker compose pull`, Watchtower), see [install.md](install.md#updating-the-docker-image).

**Starting.** While the server prepares its start (a database check, a restore, the copy before an update, migrations) the
browser shows a small **starting page** with the current step and opens StripWolf by itself once the server is ready; apps get
503 with `Retry-After` meanwhile. The database is checked at start only when the last stop did not close it cleanly (a crash, a
kill, a power cut), and the log says what each step took. Details: [backup.md](backup.md).

**When the server seems stuck.** A watchdog on its own thread logs when the server is held up: requests waiting long for an
answer, the work holding the database's write lock, busy database readers and a slow thread pool, and slow writes and answers
when they end. Those log lines tell what to look at (often a slow disk, see [install.md](install.md)). "Empty trash" does not wait for
other background work (only for a scan of its own library). `KeepDatabaseCached` (on by default, also on the Settings page) keeps the database in the file
cache when memory is given back, so admin pages and searches stay fast on a slow disk.

![The Server page: version, uptime, runtime and processor use; memory in use (80.5 MB), after giving memory back, .NET heap and database cache; and the data folder with the database, covers, caches and free disk space](images/server-status.png)

### Access attempts

The admin page **Access attempts** shows who used the server without being signed in: one line per address with where it is (home
network, Docker, Tailscale, internet), how often and in what rhythm it came, its User-Agent, failed sign-ins with the account name tried,
whether sign-ins from it are blocked right now, and the paths it asked for (`/wp-login.php`, `/.env`, ...). Addresses that also signed in
are marked and can be hidden. One row per address and day keeps the database small; rows go after 30 days. It can be turned off on the
Settings page (docs/access-log.md).

### Settings in the browser

The admin page **Settings** changes server-wide settings without touching the container: how many books a scan analyzes and reads
at once, converting PDFs and EPUBs after a scan, free space to keep, cache sizes, upload limits, how long a sign-in lasts, the public
address and name apps see, when memory is given back, the ISBN catalogues (with the Google Books API key, the Metron API token and the comics.org account) and OCR. Every setting shows
where its value comes from (built-in default, the container, or saved here), the container's value next to a saved one, and a button
to go back to the container's value. Most changes work at once; those that size something made at start-up (worker pools, caches)
say "after a restart" and the page reminds you while one waits. The API key is never shown again once saved. Security and start-up
settings stay in the container's configuration.

## Not there yet

- **OPDS** is not implemented.
- **OIDC / single sign-on** is not implemented; accounts have email and password (plus API keys).
- **Text EPUBs** cannot be read in the browser or through Komga's EPUB reader endpoints (`manifest`, `resource`, positions); they
  are download only.
- **Kobo and KOReader sync** are not implemented (the roles exist only for Komga compatibility).
- Komga's library options **Mylar series.json**, **KOReader hashes** and **repair extensions** are
  accepted and stored by the API but have no effect; the library editor does not show them.
- **Age restrictions** per user are enforced by the server but can only be set through the API, not in the browser's user
  editor (shelves are the browser's way to limit what a user sees).
- Komga's v2 referential lists other than authors (`/api/v2/genres`, …) are not implemented.
- The browser UI speaks English, German and Dutch; texts the server sends (error details, catalogue problems) stay English.
