# Book search

The browser's **Find books** page (`/books/search`, in the main navigation, for every user) finds books by file, metadata, ISBN,
pages and flags, for example every book without an ISBN. It is a front end for `POST /api/stripwolf/v1/books/list`, Komga's book search
with the StripWolf book conditions below; any client (the StripWolf app, scripts) can send the same conditions there. The Komga
API (`POST /api/v1/books/list`) accepts only Komga's conditions and answers 400 for these.

## The page

![The Find books page with its filters](images/book-search.png)

- Every filter is one URL query parameter, so a search can be bookmarked or shared; back and forward work. A link with a search
  shows its results first (the form is folded), an empty search shows the form. All filters must match (`allOf`).
- The form starts with the everyday filters: words, title, author, publisher, library, read status, manga and the date added. **Expert
  filters** (a checkbox, saved per user in the browser, off at first) adds the technical ones (file, format, ISBN, barcode, page
  size, ...) and their quick searches. Turning it off removes the expert filters from the search, so nothing hidden limits the
  results; a link with an expert filter shows them whatever is saved.
- Date added: a period ("In the last 7 / 30 / 90 / 365 days") or a range of days, each day whole and in the browser's time zone. It is
  the date the server first saw the book; later changes (a conversion, a catalogue lookup) do not move it.
- Quick searches: "Added in the last 7 days" (`added=7`) and "... 30 days" (`added=30`); with the expert filters: "Not identified" (`identified=no`), "Without ISBN" (`isbn=no`), "No ISBN, barcode not found" (`isbn=no&barcode=NONE`), "Filled in from catalogues"
  (`isbnLookup=FILLED`), "With panels" (`panels=REVIEWED`), "Without ComicInfo.xml"
  (`comicInfo=no`), "Low resolution" (`heightMax=1199`), "Unreadable files" (`status=ERROR`).
- Text fields (words, title, file name, path, author) are applied with "Search" or Enter; choices apply at once.
- Results: 50 per page, a table (a card per book on phones) with cover, title and series, file name and library, pages, format
  and file status, ISBN and its source, size and date added. Sortable by series (then number), title, file name, pages, size and
  date added; the same column again flips the direction.
- Books in the trash are left out unless "In the trash" is set.
- Logic: `Logic/BookSearchQuery.cs` (URL parameters, validation, the search body), tested in `tests/StripWolf.Server.Tests/Client/`.

| Parameter | Condition | Values |
|---|---|---|
| `q` | `fullTextSearch` | words |
| `library` | `libraryId` `is` | a library id |
| `added` | `createdDate` `isInTheLast` | `7`, `30`, `90`, `365` (days) |
| `addedFrom`, `addedTo` | `createdDate` `after` the start of the day / `before` the start of the next day | `yyyy-MM-dd`, a day in the browser's time zone |
| `title`, `file`, `path`, `author` | `title`, `fileName`, `filePath`, `authorName` `contains` | text |
| `person` | `authorName` `is` | a whole name, set by the links on the book and series pages; shown as a chip that removes it, and the results name the person's roles in each book |
| `publisher` | `publisher` `is` | from `GET /api/stripwolf/v1/publishers/book`; also shown as a chip |
| `identified` | `no`: `isbn` `isNull` and `upc` `isNull`; `yes`: `anyOf` the two `isNotNull` | `yes`, `no`: the definition of the library statistics, whose "Not identified" number links here (`library=...&identified=no`) |
| `isbn` | `isbn` `isNotNull` / `isNull` | `yes`, `no` |
| `upc` | `upc` `isNotNull` / `isNull` | `yes`, `no` |
| `isbnSource`, `barcode`, `isbnLookup`, `format`, `status`, `read` | `isbnSource`, `barcode`, `isbnLookup`, `fileFormat`, `mediaStatus`, `readStatus` `is` | see below |
| `comicInfo`, `manga`, `bw`, `solid`, `converted`, `replaced`, `uploaded`, `double`, `deleted` | the boolean condition (`bw`: `blackAndWhite`, `replaced`: `originalReplaced`, `double`: `doublePage`) | `yes`, `no` |
| `pagesMin`/`pagesMax`, `heightMin`/`heightMax`, `widthMin`/`widthMax` | `pageCount`, `pageHeight`, `pageWidth` `greaterThan` / `lessThan` | whole numbers |
| `sizeMin`/`sizeMax` | `fileSize` `greaterThan` / `lessThan` | MiB (decimals allowed), sent in bytes |
| `sort`, `dir`, `page` | the sort and page of the request | `series`, `title`, `file`, `pages`, `size`, `added`, `release`; `desc`; from 1 |

## StripWolf book conditions

Books only (400 for series, as Komga answers 400 for any of them). `greaterThan`/`lessThan` include the value, as Komga's.

| Condition | Operators | Matches |
|---|---|---|
| `fileName` | all string operators | the file name with extension (the last path segment), ignoring case and accents |
| `filePath` | all string operators | the whole path (`url`), ignoring case and accents |
| `authorName` | all string operators | any author of any role; the negated operators match books where no author matches (also books without authors) |
| `isbn` | all string operators, `isNull`, `isNotNull` | the ISBN-13 (hyphens and spaces in the value are ignored); `isNull`: no ISBN |
| `upc` | all string operators, `isNull`, `isNotNull` | the North American issue UPC with its 5-digit add-on (`docs/isbn-lookup.md`, "UPC lookup"), from the barcode or the ComicInfo `GTIN`, compared as digits only (`0759606095582 00111` and `075960609558200111` are the same); `isNull`: no such UPC; the negated operators match books without one too |
| `isbnSource` | `is`, `isNot` | `COMICINFO`, `BARCODE`, `OCR`, `USER`, `MATCHED` (picked from a catalogue search; `isNot` also matches books without an ISBN) |
| `barcode` | `is`, `isNot` | the back-cover barcode search: `FOUND`, `NONE` (nothing found), `FAILED` (the page could not be read), `NOT_SCANNED` (not run) |
| `isbnLookup` | `is`, `isNot` | the book's last catalogue lookup by ISBN (`docs/isbn-lookup.md`): `FILLED` (it filled at least one field; added catalogue links alone do not count), `NOTHING_FILLED` (a catalogue knew the ISBN, the details were already there), `NONE` (no catalogue knew it), `FAILED` (no catalogue could be asked), `NOT_LOOKED_UP`. Every book has exactly one; the book page's "From catalogues" line says which field came from which catalogue |
| `panels` | `is`, `isNot` | the panels of its pages (`docs/panels.md`): `ACBF` (some page has panels from the comic's ACBF frames), `REVIEWED` (some page has reviewed panels), `COMPLETE` (every page has reviewed panels), `DETECTED` (only panels nobody reviewed), `NONE` (no panels) |
| `comicInfo` | `isTrue`, `isFalse` | the file has a ComicInfo.xml |
| `manga` | `isTrue`, `isFalse` | ComicInfo `Manga` is `Yes` or `YesAndRightToLeft` |
| `blackAndWhite` | `isTrue`, `isFalse` | ComicInfo `BlackAndWhite` is `Yes` |
| `pageCount` | `is`, `isNot`, `greaterThan`, `lessThan` | the number of pages |
| `pageWidth`, `pageHeight` | `is`, `isNot`, `greaterThan`, `lessThan` | the width / height in pixels of the book's **largest** page (pages of unknown size do not count; a book without any never matches) |
| `createdDate` | `after`, `before` (`"dateTime"`: ISO 8601), `isInTheLast`, `isNotInTheLast` (`"duration"`: `P7D`, `PT12H`) | when the book was added (`created`), to the moment; `after` includes the moment itself, `before` does not, so consecutive ranges have no gap |
| `fileSize` | `is`, `isNot`, `greaterThan`, `lessThan` | the file size in bytes |
| `fileFormat` | `is`, `isNot` | `CBZ`, `CBR`, `CB7`, `CBT`, `PDF`, `EPUB`, `ACBF`, by the detected media type |
| `solid` | `isTrue`, `isFalse` | a solid RAR or 7z archive |
| `converted` | `isTrue`, `isFalse` | the server made a CBZ of the book: it lies beside the original or took its place |
| `originalReplaced` | `isTrue`, `isFalse` | that CBZ took the original's place ("Replace originals"); with `converted` true and this false: the books still to replace |
| `uploaded` | `isTrue`, `isFalse` | stored through an upload |
| `doublePage` | `isTrue`, `isFalse` | at least one page is a declared double page |

Also for books (series only in Komga): `publisher` (`is`, `isNot`, ignoring case and accents) matches the publisher that applies to the
book, its own or its series' (`docs/comicinfo.md`, "Publisher"); `language` (`is`, `isNot`, case-insensitive) matches the book's series.

```json
POST /api/stripwolf/v1/books/list?sort=series,asc&sort=metadata.numberSort,asc
{"condition":{"allOf":[
  {"deleted":{"operator":"isFalse"}},
  {"isbn":{"operator":"isNull"}},
  {"fileFormat":{"operator":"isNot","value":"PDF"}},
  {"pageHeight":{"operator":"lessThan","value":1199}}
]}}
```

## Speed

The conditions are SQL over the book's own rows (`book`, `book_metadata`, `media`) or `EXISTS`/correlated subqueries on primary
keys (`book_comicinfo`, `book_barcode`, `media_page` by book): at worst one pass over the books with one index lookup per book,
and no schema change was needed. File and author names are compared through the SQL function `sw_fold` (the same folding as the stored `*_key` columns,
`TextKey.Fold`), registered on every connection. Paging and the count are those of every book list.

Measured by `PerformanceTests` (50 000 books with 500 000 pages, in memory): no ISBN + file name contains + largest page + no
ComicInfo, sorted by size, page 4: about 240 ms; author contains: about 130 ms; every book added in a range, newest first, page 4:
about 80 ms. Simple conditions on a library stay in single
milliseconds.
