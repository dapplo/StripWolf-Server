# Import folders

A library can have an **import folder**: an inbox for comics that are new to the collection (a Humble Bundle download, an album
bought today). The server checks each file put there, finds out which series it belongs to, and places it into the library (its root when that is writable, else its
**write folder**), into the series' folder or a new one, under the series' naming. When it is not sure, the file waits in
**Import folders** on the admin page Libraries (`/admin/libraries?tab=import`) until an admin decides. The import folder never touches the existing collection: files go only
into the root of a writable library, else into the write folder, never into a read-only root. Books can be moved from the
write folder into the root of a writable library later ("Move into the library", `docs/features.md`); Undo still finds them.

Code: `Application/Imports/` (one class per part, see the table in [developer-guide.md](developer-guide.md)), `Domain/Imports/ImportPlanner.cs` (the decision, pure),
`Persistence/Repositories/ImportRepository.cs` (tables `import_folder`, `import_item`, `import_operation`), endpoints in
`StripWolfApi/ImportEndpoints.cs` (`docs/stripwolf-api.md`, "Import folders").

## Setting one up

One import folder per library, set on the Import page or with `PUT /api/stripwolf/v1/admin/imports/folders/{libraryId}`. The folder is
checked like a write folder: an absolute path, created when its parent exists, inside `LibraryRoots` when that is set, outside the
data folder, and the server must be able to create and delete a file there (it moves the originals aside). It may not overlap any
library's root or write folder, its own included, nor another library's import folder. Docker: mount it read-write, for example
`/import/Deutsch`, next to `/comics:ro` and `/library` (`docs/install.md`).

A library whose import folder is set but which has no write folder (and is not writable) still identifies its files; they wait with
the reason `NO_WRITE_FOLDER`.

**Mode** (`mode`): `WHEN_SURE` (default) places what the server is sure about right away; `ASK` lets every file wait, the sure ones
with a ready plan (`READY`) that one click accepts.

## What happens to a file

The server walks every import folder every 15 seconds (and at once after "Look now" or a change of the folder). It skips dot files
and folders (so its own `.imported` and `.rejected`), Synology's `@eaDir`, `#recycle` and `#snapshot`, links, files that are not
book files by extension (`.cbz`, `.cbr`, `.cb7`, `.cbt`, `.zip`, `.rar`, `.7z`, `.tar`, `.pdf`, `.epub`, `.acbf`) and files still
being downloaded (`.part`, `.crdownload`, `.tmp` ...). At most 2,000 files per walk; the rest are found by the next walks.

| Step | What happens | Waits for an admin when |
|---|---|---|
| Arrive (`WAITING`) | A new file is recorded with its size and modification time. It is looked at once it has not changed for `ImportSettleSeconds` (60) seconds, so a copy over SMB or a download is complete. A file that changes later starts again. | never |
| Check | Format by content, then the checks of an upload: readable, not encrypted, has pages, no decompression bomb. The same file (by any checksum the library's book is known by, `docs/data-layer.md`) in the library stops here (`DUPLICATE`, `SAME_FILE`), before anything is converted. | the file is no book or broken (`FAILED`, `NOT_A_BOOK` or `UNREADABLE`) |
| Convert | When the library converts to CBZ (`convertToCbz`) and has a write folder: a comic PDF (a text PDF with `convertTextBooks`), a comic EPUB, a solid RAR or 7z (with `convertSolidArchives`), another RAR, 7z or TAR (with `convertArchives`) and a standalone ACBF are converted to CBZ first, like the library's own conversions, into `DataPath/imports/{id}.cbz` (`converted` on the item). The barcode and OCR below read that CBZ, and that CBZ is what is placed. A file that cannot be converted (or with too little free space: three times its size) is placed as it is, and the library converts it later like any book. | |
| Identify | Clues, each with its source: `COMICINFO` (series, number, title, GTIN as ISBN), `EPUB` (package metadata, Calibre series), `FILE_NAME` (`BookNameParser` with the library's naming languages, `docs/file-names.md`), `FOLDER` (the folder the file lies in inside the import folder, made readable by `SeriesNameChooser`), `BARCODE` (the EAN-13 on the last page, when the library has `importBarcodeIsbn` and the file has no ISBN yet), `OCR` (the imprint pages and the back cover read as text, `docs/ocr.md`, when the library has `importOcrIsbn`, the OCR is available and still no ISBN is known; the models are loaded for the file) — both on the converted CBZ, and not for a PDF or solid archive that is not converted — and `CATALOGUE` (the online catalogues for the ISBN, only when the library has `lookupIsbnMetadata`: the same catalogues and order as the ISBN lookup, `docs/isbn-lookup.md`). | |
| Compare | A book of the library with the same file hash (`SAME_FILE`) or the same ISBN (`SAME_ISBN`). A `SAME_ISBN` file is compared with the library's copy, and a clearly better one replaces it ("Better copies" below). | a duplicate that is not better (`DUPLICATE`): placed only when an admin says so |
| Plan | `ImportPlanner` (below). Then every series of the library a name points at is checked for a book with the planned number (`SAME_NUMBER`, the target series first), also when the names are ambiguous; such a file is compared with the library's copy too. | a series has that number and the file is not a better copy of it (`DUPLICATE`, `SAME_NUMBER`, `detail` names the series); the server is not sure (`NEEDS_DECISION` with the reason; with `SEVERAL_SERIES` `detail` names the series), or the mode is `ASK` (`READY`) |
| Place (`PLACED`) | Below. | the name is taken (`NAME_TAKEN`), the disk is full or the write folder fails (`PLACE_FAILED`) |

Files are handled one at a time. The work waits while someone reads (at most 10 seconds per file, like the barcode search) and
stops while background work is paused (`docs/architecture.md`, "Readers before background work").

## Files that are no comics

A download brings more than the comic: `.nfo`, `.nzb`, a `cover.jpg`. None of them ever reaches the library (only the book file is
placed), and the import folder cleans them up. `cleanUp` of the folder is the list of file name endings, set on the Import page;
an empty list cleans up nothing. The default, also for a folder that was set before the list existed:

`.nfo .nzb .sfv .par2 .srr .diz .url .txt .jpg .jpeg .png .gif .webp`

- **Only what is on the list**: a file with another ending stays where it is. An ending of a book file (`.cbz`, `.pdf` ...) is refused.
- **Only inside the import folder**, with the rules of the walk above: no dot files, no NAS system folders, never through a link.
- **Only once a download has settled**: a folder at the top of the import folder is one download (the files lying loose at the top
  together are another). Nothing of it is touched while anything in it, a folder's own time included, changed within
  `ImportSettleSeconds`, or while a file in it is still being downloaded (`.part`, `.tmp` ...).
- **Not deleted at once**: the file moves to `.imported`, at the same relative path (`REMOVED`, listed under "Cleaned up"), and is
  deleted after `ImportKeepOriginalsDays` (10) days, or with "Delete kept files now", like an original. Folders left empty are removed.
- **A folder that holds only images** is cleaned up too: a comic that was unpacked into images is not imported. Until it is deleted it
  is complete in `.imported`; zip it to a `.cbz` and put that into the import folder.

**Empty folders** go too: once an hour every folder of the import folder (also in `.imported` and `.rejected`) and of the libraries' write
folders without anything in it is removed, when nothing changed in it for an hour (`docs/architecture.md`, "Read-only libraries, write
folders and writable roots").

A file that cannot be moved is logged and tried again within the hour. Nothing is cleaned up while background work is paused.

## When the server is sure

Series names are compared folded (`NamingRules.Fold`: case, accents, `ä` = `ae`, punctuation), without collection status tags
(`Thorgal (ic) 1-12` is `Thorgal`, `SeriesNameChooser.WithoutStatusTags`), against the title and the folder name of every series
of the library (one-shots left out). An article after a comma at the end counts as one in front (`SeriesNameChooser.ArticleFirst`):
`Legendariers, De` is `De Legendariërs`, `Boys, The` is `The Boys`, `Schlümpfe, Die` is `Die Schlümpfe` (Dutch de, het, een; English
the, a, an; German der, die, das, ein, eine; French le, la, les, l', un, une; in every library). A name without its article stays
another name. Values win in this order: ComicInfo, EPUB, catalogue, folder, file name.

- **An existing series**: one series of the library matches a name that a source gives, no other series matches any name, and no
  other name has at least as many sources (and at least two). The number is known and no book of that series has it (the number
  from ComicInfo or an edit, else from the file name).
- **A new series**: no series matches, at least two sources agree on the name (for example the folder `Saga` and the file
  `saga_vol_01.cbz`, or the catalogue and the file name), and no other name has as many sources. The number is known.

Everything else waits, with a proposal where there is one: `NO_SERIES`, `SEVERAL_SERIES`, `ONE_SOURCE`, `NO_NUMBER`,
`NO_FOLDER` (the series' folder has a name a twin cannot be written of). A file whose placement was undone
(`HELD`) is never placed by itself again.

## Better copies

A file whose book the library has already, but in another file (`SAME_ISBN`, `SAME_NUMBER`), is compared with the library's copy
(`ImportQuality` in the domain, with the rules of `CopyQuality` from the Formats package, which the app uses too; `quality` on the item). The file is measured as it would be placed (the CBZ when it is
converted); its page sizes are read from the image headers for this only, nothing is decoded. The library's copy is measured from
its analysis (`media_page`); when that copy was replaced already, its live replacement is the copy.

- **Resolution first**: the median page by pixel count (a large cover or a tiny credit page does not count). At least 1.2 times
  the pixels (about 10 % wider and taller) is `BETTER` (`HIGHER_RESOLUTION`), at most 1/1.2 is `WORSE` (`LOWER_RESOLUTION`).
- **Then compression**: at about the same resolution and the same image type (most pages JPEG, PNG, WebP ...), at least 1.5 times
  the bytes per page is `BETTER` (`LESS_COMPRESSED`), at most 1/1.5 `WORSE` (`MORE_COMPRESSED`); otherwise `SAME`. A PNG against a
  JPEG of the same size is `SAME`: bigger, not better.
- **Pages**: a file with more than 2 pages fewer than the library's copy is never better (`FEWER_PAGES`); one or two fewer are
  allowed (scanner credit pages).
- **Not compared** (`UNKNOWN`): a PDF on either side (its pages have no pixel size of their own; `PDF`), or page sizes unknown for
  more than half the pages of either (`NO_SIZES`, for example a library book not analyzed yet).

A `BETTER` file replaces the library's copy when the server is sure it is the same book: the same ISBN, or the same number in the
series the server would place it into (two sources agree on it). Otherwise, or after an Undo (`HELD`), it waits as a duplicate with
the comparison, and **Replace the library's copy** on the Import page (`place` with `replace`) does it; that button works for any
duplicate in another file, better or not. In mode `ASK` a better copy waits as `READY` (`BETTER_QUALITY`), and Accept replaces.

**Replacing never deletes or changes the library's file**, which may lie in a read-only root. The new file is placed into the
write folder like any import, in the folder of the replaced book's series (a one-shot: the folder its file lies in, else a folder
named after it), named after that series and the book's number; a taken name (the old file in the write folder) gets a free one,
`Name (2)`. The new book then supersedes the old one (`book.supersedes_book_id`, `IUploadRepository.SupersedeAsync`), exactly like a
replacing upload (`docs/architecture.md`, "Uploads and the scanner"): the old book is hidden while the new one lives, and the new one takes
its number, its edited (locked) metadata, every user's read progress and its read list places. **Undo** deletes the new book, and
the old one is shown again. To get rid of the old file, delete it by hand (or from the book page, where the library may delete it).

"Delete all: Already in the library" keeps the duplicates that are better than the library's copy. Duplicates found before this
comparison existed (with no `quality`) are identified once more by themselves.

## Placing

- **Where**: an existing series' folder at its relative path in the write folder (so it joins the series, also when the series lies
  in a sub-folder of the root, see `docs/architecture.md`, "Read-only libraries, write folders and writable roots"); a new series
  gets a folder named after it at the top of the write folder, or in its writer's folder when the library's structure is author / series
  (`docs/folder-structure.md`, "Arranging the files") and the file names the writer.
- **A one-shot as the series**: the series search of the decision form also finds one-shots (loose books in the library's root or
  one-shots folder, marked "one-shot"), for example a first album that lies in the root and that an admin gave the series' title.
  A one-shot has no folder to join, so the file goes where a new series of the one-shot's title goes (or into the series of that
  name, when the library has one), and the one-shot's book then joins that series as a loose book (`docs/loose-books.md`: its file is
  not moved, its book keeps its id). The library then has one series instead of the one-shot beside a new series of the same name.
  A series exists once: whenever a file starts a new series (an admin's new name, an accepted proposal or a sure placement), the
  one-shots whose title is that series' name (compared as series names are) join it the same way.
- **Name**: the series' naming, `Series 05 - Title.cbz` (`Series 05` without a title; numbers below 10 with a leading zero; the
  series' title as the library shows it), the extension from the detected format. Without number and title the name stays.
- **ComicInfo.xml**: a CBZ (also a converted one) is placed with the series, number, title and ISBN of the plan and its page count
  in its ComicInfo.xml, but only where that has nothing yet (`PlacedComicInfo`): an element with a value is never changed, every
  other element (pages, panel data, unknown ones) is kept, a new element goes to its place in the schema order, and a
  ComicInfo.xml that cannot be read (or one over 1 MB, or with a DTD) is left as it is. The CBZ is written anew for that: entries
  in their order and with their times, images stored, the rest deflated. The placed file's hash then differs from the original's
  (`placedHash` in the database; the `COPY` operation records it), so a later import of the same original is a duplicate only by
  its ISBN.
- **How**: the file (or its CBZ) is copied to `DataPath/uploads/import-*.part`, stored through the same path as an upload
  (`UploadService.StoreImportedAsync`: checked again against the hash it was identified with, moved into place through
  `LibraryFiles`, which never overwrites a file, then registered by a scan of that one folder; analysis and hashing are queued). A
  taken name is not numbered: the file waits (`NAME_TAKEN`). Then the original moves to the import folder's `.imported` folder, at
  the same relative path. Free disk space for the file plus `UploadReserveBytes` is needed on the data and the write folder volume.
- The converted CBZ in `DataPath/imports` is deleted once the file is placed, set aside, changed or gone (and hourly, for any an
  item no longer waits for); one that is missing when an admin places the file is made again.
- **Journal**: every file operation is recorded in `import_operation` (`COPY` original to book file, `MOVE` original to
  `.imported`, `DELETE`, `JOIN` a picked one-shot's book file to the series folder), with the file hash;
  `GET admin/imports/{id}/operations` lists them.

## Undo, set aside, delete, delete originals

- **Undo** (`PLACED` only): refused when the placed file was changed since (its hash differs). The original goes back from
  `.imported` to where it was in the import folder (when it was deleted already, the placed file is copied back instead: a
  converted CBZ under the original's name with `.cbz`), the book
  and its file are deleted (with a stored CBZ and an emptied series folder), and the file waits as `HELD`. A one-shot the
  placement joined is taken out of the series again when the series has no folder left (it was the placed file's alone).
- **Set aside** (`discard`): the file moves to the import folder's `.rejected` folder (`DISCARDED`) and is never looked at again.
  The server never deletes it.
- **Delete** (`delete`, asks first): an admin deletes a waiting, failed, duplicate or set-aside file for good, typically a
  duplicate the library has already; the entry is forgotten. Only files inside the import folder, never through a link.
  **Delete all: Already in the library** (decide tab) and **Delete all set aside** (set aside tab) do that for every such file at once
  (`POST admin/imports/delete?state=`). Placed files are never deleted this way: their books stay in the library.
- **Originals**: kept in `.imported` for `ImportKeepOriginalsDays` (10) days after placing, then deleted (checked hourly).
  "Delete kept files now" on the Import page (`POST admin/imports/originals/delete`) deletes them at once, together with the
  cleaned-up files ("Files that are no comics"). Only files inside
  `.imported` are deleted, never through a link. Placed entries whose original is gone are listed 90 days.
- **Covers**: a file still in the import folder shows its first page (`GET admin/imports/{id}/cover`, comic archives and
  converted CBZs, not a PDF or ACBF file); a placed file shows the cover of its book (`GET books/{id}/thumbnail`), as the library
  does, also for a converted PDF or solid archive. A set-aside file shows none.
- **Again after a start**: files that wait with `SEVERAL_SERIES` are planned once more from the clues they have when the server starts (an
  update may compare names better); one that is sure now is identified again, and placed as the mode says.
- **Check again**: a waiting or failed file is identified again (after ComicInfo was added, a catalogue answered, a series was
  created).
- A file removed from the import folder by hand is forgotten; one put back is a new file.

## Import from a remote server

Comics can also come from another Komga or StripWolf Server (a friend's, an old Komga): the Libraries page's view **Import
from a remote server** (`/admin/libraries?tab=remote-import`, beside the import folders) searches a server's series (by a part of the title, in one of its libraries or all), shows a series' books with
their covers, and marks each as **Missing**, **Already here** (this server has the same file, the same ISBN, or a file of the same
name and size, in any library, like the sync), **Here in another file** (below, with a link to the book here) or how far an earlier
pick got. The admin ticks books ("Tick the missing ones" is the
default when a series opens), picks a library with an import folder, and presses **Import**; these buttons stay in sight above the
list. The series load in parts while scrolling, and "All series" leads back to the series that was open. When files in the import
folders need a decision, the view says so on top, with a link to them.

**The same comic in another file** (`Application/RemoteSync/LocalBookNames.cs`): a CBR here is the remote's CBZ when their series,
number and title agree. The names come from the file names (`docs/file-names.md`), the series title and folder, and the titles both
servers show; a number a server lists is not used, it can be just the position in the series.

- **Series**: one of the names (title, folder, or what the file name says) is the same, ignoring case, accents, punctuation and
  collection status tags.
- **Number**: never a different one.
- **Title**: the same words but for small typing errors ("De Laguna Van Fortuna", "De Lagune Van Fortuna"), or with the same number
  one is the other with something added ("(Andere scan)") or with other spaces ("Spider-Man", "Spiderman"). "En", "and", "und" and
  "et" are the same as "&", in series names too. "Deel 1", "Episode 1", "1e Episode" and the series' own name count as no title. A title known on one
  side only is no match: "Azimut 1" is another book in Dutch than in German.
- **No title in either file name** ("Secret Six v3 006"): the same number and series in the file names, years at most one apart, and
  not in a library whose name says another language than the remote's.

Such books are not ticked by default, but can be ticked, for example for a better scan: the import then compares the two copies.

Each picked book is downloaded, one at a time and at most at the sync's download speed limit (both share it), into that import
folder, into a folder named after its series (the remote's folder name when it tells it, else the series title; one-shots at the
top), under its remote file name (sanitized; " (2)" when taken). While it downloads it is `<name>.part`, which the import folder
walk skips; a broken connection resumes, a stopped server resumes the download on its next start, and the background pause holds
new downloads. Once renamed it is an import like any other file put there: checked, converted when the library converts, identified
(the folder name is the series clue), compared with the library, placed when the server is sure (or offered), and undone the same
way. So a library needs an import folder to take picks (and a write folder to place them).

The servers come from **Remote servers** on the admin page Libraries (`/admin/libraries?tab=remote-servers`), one list for the sync and for imports: a server's
address and API key are kept once, sealed (`docs/remote-sync.md`, "Security"), and the browser sees the remote's lists and covers
only through this server. "Sync this server's comics" is a choice per server (off by default there): off, it is only used to pick
books to import, never synced. The key's user needs Komga's `FILE_DOWNLOAD` role, or `SERVER_SYNC` on a StripWolf Server with the
libraries shared there (as for the sync); a StripWolf Server added as Komga is refused.

The list of picks (**Downloads**, above the search) shows failed ones first ("Try again"; their number is on the view's tab), then
the running one (with progress) and those that wait, a few at a time with "Load more". The downloaded ones (with the path in the
import folder) are folded away behind their number. "Remove from the list" forgets a pick and stops its download (a downloaded file stays in the import folder).
Picks that ended are kept 30 days. Code: `Application/Imports/RemoteImportService.cs`, `Application/RemoteSync/RemoteServerService.cs`
(the servers and browsing), `RemoteDownloader.cs` (shared with the sync), table `remote_import`; API: `docs/stripwolf-api.md`,
"Remote servers" and "Import from a remote server".

## Configuration

| Setting | Default | |
|---|---|---|
| `StripWolf:ImportKeepOriginalsDays` | 10 | days originals and cleaned-up files stay in `.imported`; 0 deletes originals right after placing, cleaned-up files within the hour |
| `StripWolf:ImportSettleSeconds` | 60 | seconds a file must stay unchanged before it is imported |

## Not yet

These are planned (the proposal "Import folder for new comics", phases 2 to 5): catalogue details (publisher, authors) in the
placed ComicInfo.xml; "Find ISBN" by series and title for waiting files; improved copies of existing books
(ComicInfo, CBZ) in the write folder that supersede the originals.
File names like `saga_v01` (a `v` glued to the number) are not read as a number yet.

## Browser uploads

The upload page's default, "Detect automatically" (`placement` `AUTO`, `docs/stripwolf-api.md` "Uploads"), takes an uploaded file
through the same steps (`BookPreparer`, `BookIdentifier`, `ImportPlanner`): converted to CBZ first when the library converts it
(only the CBZ is stored; the uploader still has the original), identified by ComicInfo.xml, EPUB metadata, the file name, the
barcode, the OCR and the catalogues as far as the library allows them, ComicInfo.xml gaps filled, then stored. An existing series
it clearly belongs to takes it (also when its number is taken: the user chose to upload it), a new series needs two agreeing
clues, and the file is named like an import. An upload never waits on the Import page: what the server cannot place becomes a
one-shot (the library's one-shots folder, or a folder of its own). The browser completes these uploads in the background
(`complete?background=true`) and shows "Identifying and filing…" until the book is stored, then its series.
