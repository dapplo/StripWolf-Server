# Identification file

Finding the ISBN or UPC of a comic takes the server a long time: the barcode search reads the covers and indicia pages of every book,
the OCR reads the imprint pages of the books without a barcode (seconds per book, hours to days for a large collection on a NAS). A
database backup (docs/backup.md) keeps those results, but only for the same database. The identification file keeps them per **book
file**: a server set up afresh (a new database, another machine, a friend's server with the same files) takes the results over for
every file it has and reads only the others.

## What it holds

One small file, `stripwolf-identification-<date>.jsonl.gz`: gzip-compressed JSON lines.

- The first line is the header: `{"format":"stripwolf-identification","version":1,"hash":"xxh128","created":"…","server":"…"}`.
- One line per book file with a result, keyed by the file's XXH3-128 (`book.file_hash`, the hash the scan computes when the library
  option `hashFiles` is on, the default):
  - `barcode`: the barcode search's result (`version` of the barcode reader, `result` `FOUND` or `NONE`, `code` as stored, `page`).
  - `ocr`: the OCR's result (`version` of the search, `result` `FOUND`, `NONE` or `NO_TEXT_PAGE`, `isbn` and every ISBN of its page in
    `isbns`, `page`, `line`, `pages`, `seconds`, `code`/`codePage` for a UPC read as text, `readPages`, `failedPages`) and the pages it
    kept (`kept`: per page the `version` and the `lines` read, no `lines` for a page the text page test turned down), so a later,
    better search version re-reads the kept text instead of the file (docs/ocr.md, "What is kept").
- One line per catalogue answer the server keeps (`lookup`: `code` (ISBN or UPC), `source`, `result` `FOUND` or `NONE`, `record`,
  `date`), so the catalogue lookup of the codes taken over asks no catalogue again (and spends no quota).

Failed results (a page that could not be read, a catalogue that could not be asked) are left out: the new server tries those again.
A book file appears once, however many copies of it the libraries hold. Nothing else is in the file: no accounts, paths, names or
reading progress. About 1 KB per book with OCR text, a few dozen bytes per book with a barcode only, compressed.

## Downloading and uploading

On the **Backups** page (admins): *Download* writes the file of this server (written while it is sent, nothing is stored), *Upload*
reads one. The API: `GET admin/identification-file/download`, `POST admin/identification-file` (the body is the file),
`GET admin/identification-file` (what is stored), `DELETE admin/identification-file` (forget it), docs/stripwolf-api.md.

An upload stores every valid line (a line that is not valid is skipped and counted; a file that is not gzip, has no header, has another
format or a newer version is refused with 400). The records stay in the database (`known_identification`, one row per file hash,
compressed), so books scanned after the upload take theirs over too: upload the file right after setting up the server, before or
while the first scan runs. Deleting the stored records changes no book.

## How a book takes a result over

Right after an upload, when books got their file hash (a short database pass, `ApplyIdentificationFileTask`, queued after scans and
hashing like the other passes) and at the start of every run of a library's barcode search and OCR, the books whose file hash has a
record take its results over, in batches:

- In every library, whether its barcode search and OCR are on or not: those options decide what the server reads itself, and a
  result that is already known costs nothing. The barcode result goes to a book the barcode search would read (no ISBN from its file
  or a person, none locked, no ComicInfo GTIN), the OCR result to a book without an ISBN of its own.
- Never over a result of the server's own search of the same file state: the server's own reading wins.
- Through the same writes as the searches' own results: the ISBN with the source `BARCODE` or `OCR` (only while the book has none),
  the barcode number in the duplicates and the UPC lookup, the OCR's other ISBNs and kept pages. The book shows the result as if the
  server had found it; the catalogue lookup is queued (and finds most answers in the cache from the file).
- A result of an older reader version is kept like one this server found with that version: where the newer reader would search
  again (a `NONE` result), the search reads the book once more, the OCR from the kept lines where those are still valid.
- *Read again* on a book (the OCR) forgets the book file's record, so the old result does not come back.

The file is matched by content only: a renamed or moved file keeps its hash, a changed file (other pages, details written into it by
another program) does not match and is read.
