# Import folders

A library can have an **import folder**: an inbox for comics that are new to the collection (a Humble Bundle download, an album
bought today). The server checks each file put there, finds out which series it belongs to, and places it into the library's
**write folder**, into the series' folder or a new one, under the series' naming. When it is not sure, the file waits on the admin
page **Import** (`/admin/import`) until an admin decides. The import folder never touches the existing collection: files go only
into the write folder (or the root of a writable library without one), never into a read-only root.

Code: `Application/Imports/ImportService.cs` (the work), `Domain/Imports/ImportPlanner.cs` (the decision, pure),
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
| Check | Format by content, then the checks of an upload: readable, not encrypted, has pages, no decompression bomb. | the file is no book or broken (`FAILED`, `NOT_A_BOOK` or `UNREADABLE`) |
| Identify | Clues, each with its source: `COMICINFO` (series, number, title, GTIN as ISBN), `EPUB` (package metadata, Calibre series), `FILE_NAME` (`BookNameParser` with the library's naming languages, `docs/file-names.md`), `FOLDER` (the folder the file lies in inside the import folder, made readable by `SeriesNameChooser`), `BARCODE` (the EAN-13 on the last page, when the library has `importBarcodeIsbn` and the file has no ISBN yet; not for PDFs and solid archives) and `CATALOGUE` (the online catalogues for the ISBN, only when the library has `lookupIsbnMetadata`: the same catalogues and order as the ISBN lookup, `docs/isbn-lookup.md`). | |
| Compare | A book of the library with the same file hash (`SAME_FILE`) or the same ISBN (`SAME_ISBN`). | always (`DUPLICATE`): a duplicate is placed only when an admin says so |
| Plan | `ImportPlanner` (below). | the server is not sure (`NEEDS_DECISION` with the reason), or the mode is `ASK` (`READY`) |
| Place (`PLACED`) | Below. | the name is taken (`NAME_TAKEN`), the disk is full or the write folder fails (`PLACE_FAILED`) |

Files are handled one at a time. The work waits while someone reads (at most 10 seconds per file, like the barcode search) and
stops while background work is paused (`docs/architecture.md`, "Readers before background work").

## When the server is sure

Series names are compared folded (`NamingRules.Fold`: case, accents, `ä` = `ae`, punctuation), without collection status tags
(`Thorgal (ic) 1-12` is `Thorgal`, `SeriesNameChooser.WithoutStatusTags`), against the title and the folder name of every series
of the library (one-shots left out). Values win in this order: ComicInfo, EPUB, catalogue, folder, file name.

- **An existing series**: one series of the library matches a name that a source gives, no other series matches any name, and no
  other name has at least as many sources (and at least two). The number is known and no book of that series has it (the number
  from ComicInfo or an edit, else from the file name).
- **A new series**: no series matches, at least two sources agree on the name (for example the folder `Saga` and the file
  `saga_vol_01.cbz`, or the catalogue and the file name), and no other name has as many sources. The number is known.

Everything else waits, with a proposal where there is one: `NO_SERIES`, `SEVERAL_SERIES`, `ONE_SOURCE`, `NO_NUMBER`,
`NUMBER_TAKEN`, `NO_FOLDER` (the series' folder has a name a twin cannot be written of). A file whose placement was undone
(`HELD`) is never placed by itself again.

## Placing

- **Where**: an existing series' folder at its relative path in the write folder (so it joins the series, also when the series lies
  in a sub-folder of the root, see `docs/architecture.md`, "Read-only libraries, write folders and writable roots"); a new series
  gets a folder named after it at the top of the write folder.
- **Name**: the series' naming, `Series 05 - Title.cbz` (`Series 05` without a title; numbers below 10 with a leading zero; the
  series' title as the library shows it), the extension from the detected format. Without number and title the name stays.
- **How**: the file is copied to `DataPath/uploads/import-*.part`, stored through the same path as an upload
  (`UploadService.StoreImportedAsync`: checked again against the hash it was identified with, moved into place through
  `LibraryFiles`, which never overwrites a file, then registered by a scan of that one folder; analysis and hashing are queued). A
  taken name is not numbered: the file waits (`NAME_TAKEN`). Then the original moves to the import folder's `.imported` folder, at
  the same relative path. Free disk space for the file plus `UploadReserveBytes` is needed on the data and the write folder volume.
- **Journal**: every file operation is recorded in `import_operation` (`COPY` original to book file, `MOVE` original to
  `.imported`, `DELETE`), with the file hash; `GET admin/imports/{id}/operations` lists them.

## Undo, set aside, delete originals

- **Undo** (`PLACED` only): refused when the placed file was changed since (its hash differs). The original goes back from
  `.imported` to where it was in the import folder (when it was deleted already, the placed file is copied back instead), the book
  and its file are deleted (with a stored CBZ and an emptied series folder), and the file waits as `HELD`.
- **Set aside** (`discard`): the file moves to the import folder's `.rejected` folder (`DISCARDED`) and is never looked at again.
  The server never deletes it.
- **Originals**: kept in `.imported` for `ImportKeepOriginalsDays` (10) days after placing, then deleted (checked hourly).
  "Delete originals now" on the Import page (`POST admin/imports/originals/delete`) deletes them at once. Only files inside
  `.imported` are deleted, never through a link. Placed entries whose original is gone are listed 90 days.
- **Check again**: a waiting or failed file is identified again (after ComicInfo was added, a catalogue answered, a series was
  created).
- A file removed from the import folder by hand is forgotten; one put back is a new file.

## Configuration

| Setting | Default | |
|---|---|---|
| `StripWolf:ImportKeepOriginalsDays` | 10 | days originals stay in `.imported`; 0 deletes them right after placing |
| `StripWolf:ImportSettleSeconds` | 60 | seconds a file must stay unchanged before it is imported |

## Not yet

These are planned (the proposal "Import folder for new comics", phases 2 to 5): writing ComicInfo.xml into imported CBZs and
converting PDFs and EPUBs on import; "Find ISBN" by series and title for waiting files; improved copies of existing books
(ComicInfo, CBZ) in the write folder that supersede the originals; reorganizing a writable library by approved, undoable plans.
File names like `saga_v01` (a `v` glued to the number) are not read as a number yet.

## Browser uploads

The upload page's default, "Detect automatically" (`placement` `AUTO`, `docs/stripwolf-api.md` "Uploads"), places an uploaded file
with the same planner (`BookIdentifier`, `ImportPlanner`): ComicInfo.xml, EPUB metadata and the file name are the clues, an existing
series it clearly belongs to takes it (also when its number is taken: the user chose to upload it), a new series needs two
agreeing clues, and the file is named like an import. An upload never waits on the Import page: what the server cannot place
becomes a one-shot (the library's one-shots folder, or a folder of its own). The barcode and the catalogues are not asked while
the upload request waits; the usual background work reads them after the book is stored.
