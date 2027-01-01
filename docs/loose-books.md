# Loose books and moved books

A book file that lies directly in a library's folder (or in its one-shots folder) is a one-shot: Komga's rule, kept by the
scanner. Collections often have such files that belong to a series, like `Tamara - 07 - De Eerste Keer!.cbr` next to the folder
`Tamara`. **Loose books** on the Series tab of a library's admin page (`/admin/libraries/{id}?tab=loose-books`, API in `stripwolf-api.md`, "Loose books") finds the series they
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

Which series a book file belongs to follows from its folder, unless an admin put it in another one:

- a loose book joined to a series on the page **Loose books** (nothing is joined by itself; an imported file also starts or picks the
  series of a one-shot's title, `docs/imports.md`, "Placing"),
- any book moved with **Move to another series** on its page, in its editor or for a selection of books (`BookMoveService`,
  `stripwolf-api.md` "Moving books to another series"). Books only move within their library.

Both are the same: a row of `loose_book_join` (library, book path, series url). No file is moved, copied, renamed or written, so
read-only libraries work. After the row is written the series the book goes to and the one it leaves are compared again
(`SeriesScanner.PlaceBooksAsync`), in the request, not in the task queue. `ScanSeriesAsync` finds the book by its path and moves it
into the series (same id: read progress, metadata, thumbnails, list memberships stay); a series without any book left is
soft-deleted. A book that replaced another one (an upload or import) takes the hidden original along. Moving a book to the series of
its own folder removes the row.

`BookPlaces` answers for every scan (full, changed folders, the single file of an upload) which series a file belongs to:

- The join counts while the series' folder is there, under the root or in the write folder, or cannot be read right now. When it is
  gone, the file is back in the series of its folder, or a one-shot.
- A folder whose books are all in other series is no series. A series that only has books from elsewhere stays while its folder is
  there.
- **Renames**: a join names paths, so when its file or its series' folder is gone, the scan looks for them among the files the library
  does not know yet, by size and modification time (`JoinRenames`), and gives the join the new paths. A file is followed when exactly one
  fits (the same name first), a series' folder when at least half of its books are in one folder now.
- A book moved while a scan runs: after comparing, the scan looks at the joins again and compares what changed meanwhile.
- When the file is gone, the book is deleted as usual.

A replacement uploaded for a moved book goes to the folder of the series the book is in.

"Back to the series of its folder" in the move dialog and "Take out" on the page Loose books (`DELETE admin/loose-books/joins`) remove
the row and compare both series again (same book id).
