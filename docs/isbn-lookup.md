# ISBN lookup: book details from online catalogues

Library option `lookupIsbnMetadata` (browser: "Fill in book details by ISBN (online)", **off** by default). Books with an ISBN
(from ComicInfo.xml `GTIN`, EPUB metadata, the back-cover barcode or an edit) get their **empty** details filled from online
catalogues. Code: `Core/Lookup/` (parsers, no network), `Server/IsbnLookup/` (HTTP, background task), `Data/Repositories/IsbnLookupRepository.cs`.

It is off by default because it sends the library's ISBNs to third parties. Nothing else leaves the server: no file names, titles,
user names or addresses; the User-Agent names the server (`StripWolf-Server/<version> (+https://github.com/dapplo/StripWolf-Server)`)
and, only when configured, a contact address.

## Catalogues

Asked in this order (configurable), one after the other until every value a book can get is known:

| Name | Request | Good for |
|---|---|---|
| `DNB` (Deutsche Nationalbibliothek) | `https://services.dnb.de/sru/dnb?version=1.1&operation=searchRetrieve&query=num%3D<isbn>&recordSchema=MARC21-xml&maximumRecords=5`, free, no key | German editions (every German publisher delivers its books, Splitter, Carlsen, Egmont included): series and volume number, title, publisher, year, authors with roles, language |
| `OPENLIBRARY` | `https://openlibrary.org/api/books?bibkeys=ISBN:<isbn>&jscmd=data&format=json`, free, 1 request per second (3 with a contact address in the User-Agent) | English and international editions: title, authors, publisher, date, sometimes a summary |
| `GOOGLEBOOKS` | `https://www.googleapis.com/books/v1/volumes?q=isbn:<isbn>` (+ `&key=` when configured) | summaries, exact release dates, language; without a key Google's anonymous daily quota applies (shared per address) |

What is read from each (the parsers are documented in their classes):

- **DNB, MARC 21**: 245 title (`$a`; with a part, `$n` number and `$p` name: `$p` is the title and `$a` the series), 490/830/800/773
  series and volume (`$v`, `$q`; "Band 3", "Bd. 12" → `3`, `12`), 264 (else 260) publisher `$b` and year `$c` (else 008), 041 (else
  008) language, 520 summary, 100/700 authors ("Istin, Jean-Luc" → "Jean-Luc Istin") with the role from the relator code `$4`
  (`aut`, `sce` → writer, `art`, `ill` → penciller, `clr` → colorist, `trl` → translator, ...) or the German term `$e` (Verfasser,
  Zeichner, Kolorist, Übersetzer, ...); 001 gives the link `https://d-nb.info/<id>`. A volume without a title of its own is named
  "Series 3". Of several records, the one that lists the ISBN in 020 wins.
- **Open Library**: `title`, `authors[].name` (writers: no roles), `publishers[0]`, `publish_date`, `notes`/`excerpts` as summary, `url`.
- **Google Books**: the item whose `industryIdentifiers` hold the ISBN (the search returns near matches too): `title`, `authors`
  (writers), `publisher`, `publishedDate`, `description` (HTML removed), `language`, `canonicalVolumeLink`.

Records are merged per value: the first catalogue that has a value gives it (series and number always come from the same record,
authors from the first record that has any).

## What is filled

Only **empty** values, never a locked one, never one from ComicInfo.xml, EPUB metadata or an edit:

| Value | Filled when |
|---|---|
| Book title | it is still the plain file name the scanner set ("Drachenritter 01"); a title read from the file name ("Drachenritter 01 - Jaina", docs/file-names.md) stays |
| Summary | empty |
| Release date | unset (a year alone becomes January 1st, as ComicInfo's `Year` without `Month`) |
| Number (and sort number) | it is the book's position in its series (not from ComicInfo, not edited, no number in the file name) **and** the catalogue's series is the book's series: their titles are equal, or the catalogue's ends with the folder's ("Die Legende der Drachenritter" for the folder "Drachenritter"); a publisher's collection ("Die große Asterix-Comic-Kollektion") or a spin-off numbers its volumes on its own and is not used |
| Authors | the book has none |
| Links | the catalogue pages ("Deutsche Nationalbibliothek", "Open Library", "Google Books") are added when not there |
| Series publisher, language | empty |

Filled values are not locked: a ComicInfo.xml added to the file later still replaces them, and an edit locks them as usual. The
series title is never changed (it comes from the folder).

## When it runs

A `LookupIsbnTask` per library, the queue's lowest tier (like the barcode search, after it): after a scan that analyzed books, after
a barcode search that found ISBNs, when the option is switched on, when an admin edits a book's ISBN, at startup and once a day.
Between books it gives way as soon as other work is queued. Network only: no image or file work.

An admin can also look up one book at once: the book page's "Fill in by ISBN" button (`POST /api/stripwolf/v1/books/{id}/isbn-lookup`,
docs/stripwolf-api.md), which works in any library.

## Cache, retries and limits

- **Per ISBN and catalogue** (`isbn_lookup`): the normalized record as JSON, or that the catalogue does not know the ISBN, or that it
  failed. Books with the same ISBN (duplicates, a copy in another library) never ask twice. A known record is kept; "not known" is
  asked again after `NotFoundRetryDays` (30), a failure after `FailedRetryHours` (6).
- **Per book** (`book_isbn_lookup`): the ISBN looked up, the result (`APPLIED` with the filled fields, `NONE`, `FAILED`) and when. A
  book is looked up again only when its ISBN changes, or after the retry times above. When any catalogue failed, nothing is filled
  yet (so a later answer of the better catalogue is not lost); what the others answered is cached meanwhile.
- **Rate limits**: one request at a time per catalogue, at least `RequestIntervalMilliseconds` (1100) apart. A 429 or 503 (and
  Google's 403 quota answer) blocks that catalogue until its `Retry-After` (1 minute to 6 hours); the run stops when every catalogue
  is blocked. Each request may take `TimeoutSeconds` (15); answers over 2 MiB are refused; XML is read without DTDs.
- **Progress**: `booksIsbnLookupPendingCount` in `GET /api/stripwolf/v1/libraries/stats` (admins); the library card shows
  "(12 ISBNs still to look up)".

## Configuration

Section `StripWolf:IsbnLookup` (environment `StripWolf__IsbnLookup__Name`):

| Key | Default | Meaning |
|---|---|---|
| `Sources` | `DNB`, `OPENLIBRARY`, `GOOGLEBOOKS` | The catalogues in order (`StripWolf__IsbnLookup__Sources__0=DNB`); unknown names are logged and skipped |
| `GoogleBooksApiKey` | unset | Google Books API key (else the anonymous quota) |
| `ContactEmail` | unset | Added to the User-Agent; Open Library then allows 3 requests per second |
| `RequestIntervalMilliseconds` | 1100 | Least time between two requests to one catalogue |
| `TimeoutSeconds` | 15 | Longest request |
| `NotFoundRetryDays` | 30 | An ISBN nobody knew is asked again after this |
| `FailedRetryHours` | 6 | A failed lookup is tried again after this |

## Not done (yet)

- Covers from the catalogues (the book's own first page is the better cover for a scan).
- Series titles, genres and tags (catalogue subject headings rarely fit comics).
- Further catalogues (ComicVine needs a key and matches by series, not ISBN; the Bedetheque has no API).
