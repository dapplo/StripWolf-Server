# Loose books

A book file that lies directly in a library's folder (or in its one-shots folder) is a one-shot: Komga's rule, kept by the
scanner. Collections often have such files that belong to a series, like `Tamara - 07 - De Eerste Keer!.cbr` next to the folder
`Tamara`. **Loose books** on the Series tab of the admin page Libraries (`/admin/libraries?tab=loose-books`, API in `stripwolf-api.md`, "Loose books") finds the series they
probably belong to and joins them on the admin's word.

## Suggestions

For every loose book (a book of a one-shot series that is not deleted, ignored or superseded) the server collects the clues it has
stored: the series, number and title of its ComicInfo.xml (number and title only when they came from the file or an edit) and what
the file name says (`BookNameParser`). `ImportPlanner`, the import folders' planner (`imports.md`), turns them into a plan among the
library's series (one-shots left out); a book can only join a series the library has.

A suggestion is **sure** when the plan is sure (one existing series named, no other name with more sources, a number that is not in
that series yet) and no book of a series is the same book: the same file hash or the same ISBN (`twin`, reason `SAME_FILE` /
`SAME_ISBN`; the Duplicates page groups them too). A loose book whose number is taken is shown with `NUMBER_TAKEN`, not offered as
sure: it is often a second copy. Its ISBN, once the barcode or OCR search found it, turns that into `SAME_ISBN`.

The list is worked out on every look, so its cost must stay close to the number of loose books: the names of the library's series
are folded once (`ImportSeriesIndex`) and looked up per book, and the same file or ISBN is found through its index.

Online catalogues are not asked here; the barcode, OCR and catalogue searches of the library run as usual and their results show up
in the next look at the page.

## Joins

Nothing is joined by itself: an admin joins a loose book here, or an imported file starts or picks the series of a one-shot's
title (`docs/imports.md`, "Placing"). A join is a row of `loose_book_join` (library, book path, series url): no file is moved, copied,
renamed or written, so read-only libraries work. After the row is written the series folder is compared again
(`LibraryScanner.ScanSeriesFolderAsync`) with the joined file added to its books; `ScanSeriesAsync` finds the book by its path and
moves it into the series (same id: read progress, metadata, thumbnails, list memberships stay), and the emptied one-shot series is
soft-deleted.

Scans keep the join: a full scan, a scan of changed folders and the single-file scan of an upload compare a joined file with its
series instead of as a one-shot, as long as that series is there (walked now, or known and not deleted with its folder present
under the root or in the write folder). A joined file that a change scan sees in the root keeps its series present, so a scan of
the root alone never deletes the series. When the series folder is gone, the file is a one-shot again; when the file is gone, the
book is deleted as usual. A join belongs to the path: a renamed or moved loose file is a new loose book.

"Take out" (`DELETE admin/loose-books/joins`) removes the row, compares the file as a one-shot again (same book id) and the series
again.
