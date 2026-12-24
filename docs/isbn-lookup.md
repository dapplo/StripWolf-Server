# ISBN lookup: book details from online catalogues

Library option `lookupIsbnMetadata` (browser: "Fill in book details by ISBN or UPC (online)", **off** by default). Books with an ISBN
(from ComicInfo.xml `GTIN`, EPUB metadata, the back-cover barcode or an edit) get their **empty** details filled from online
catalogues; comics without an ISBN whose barcode is the UPC of a single issue get them from Metron (see "UPC lookup"). Code: `StripWolf.Formats/Catalogues/` (book records, merge rules,
the port `IBookCatalogues`) and `StripWolf.Catalogues` (HTTP client and parsers), both shared with the StripWolf app
([packages.md](packages.md)); `StripWolf.Server.Catalogues` (the client with the server's settings), `Domain/Lookup/` (several ISBNs, lining up issues), `Application/IsbnLookup/` (`IsbnLookupService`, the background task), `Persistence/Repositories/IsbnLookupRepository.cs`.

It is off by default because it sends the library's ISBNs to third parties. Nothing else leaves the server: no file names, titles,
user names or addresses; the User-Agent names the server (`StripWolf-Server/<version> (+https://github.com/dapplo/StripWolf-Server)`)
and, only when configured, a contact address. Requests go only to the catalogue hosts below: a redirect is followed (at most 3)
only within the same host, never to another host and never from HTTPS down to HTTP, so a tampered answer (the Library of Congress
is plain HTTP) cannot send the server to an address of the local network; such an answer counts as a failure
(`lastProblem`: `redirected to another host`).

## Catalogues by ISBN group

A national library knows its own country's books best, so which catalogues are asked, and in which order, depends on the ISBN's
registration group (the digits after 978/979 that name a country or language area). They are asked one after the other until
every value a book can get is known. Built in (`IsbnSourceGroups`):

| ISBN prefix | Area | Catalogues |
|---|---|---|
| 978-3 | German (Germany, Austria, Switzerland) | `DNB`, `OPENLIBRARY`, `GOOGLEBOOKS` |
| 978-2, 979-10 | French (France, Belgium, Switzerland, Canada) | `BNF`, `OPENLIBRARY`, `GOOGLEBOOKS` |
| 978-90, 978-94 | Dutch (the Netherlands, Flanders) | `KB`, `OPENLIBRARY`, `GOOGLEBOOKS` |
| 978-0, 978-1, 979-8 | English (US, UK, Canada, Australia, ...) | `LOC`, `OPENLIBRARY`, `GOOGLEBOOKS` |
| any other (978-88 Italian, 978-84 Spanish, ...) | | `OPENLIBRARY`, `GOOGLEBOOKS` (the `Sources` setting) |

The longest matching prefix wins, so `97890` can get a list of its own beside `9789`. Each list is configurable (see Configuration).

| Name | Request | Good for |
|---|---|---|
| `DNB` (Deutsche Nationalbibliothek) | `https://services.dnb.de/sru/dnb?version=1.1&operation=searchRetrieve&query=num%3D<isbn>&recordSchema=MARC21-xml&maximumRecords=5`, free, no key | German editions (every German publisher delivers its books, Splitter, Carlsen, Egmont included): series and volume number, title, publisher, year, authors with roles, language |
| `BNF` (Bibliothèque nationale de France) | `https://catalogue.bnf.fr/api/SRU?version=1.2&operation=searchRetrieve&query=bib.isbn%20all%20%22<isbn>%22&recordSchema=unimarcxchange&maximumRecords=5`, free, no key | French and Belgian editions (legal deposit: Dupuis, Dargaud, Delcourt, Soleil, Glénat included): series and volume, title, publisher, year, authors with roles, language, often a summary |
| `KB` (KB, national library of the Netherlands) | SPARQL `https://data.bibliotheken.nl/sparql?query=…` (schema.org data of the Nederlandse Bibliografie), free, no key; asked by ISBN-13 and ISBN-10 (older records hold only that) | Dutch editions (legal deposit in the Netherlands; Flemish albums when Dutch libraries hold them): title, authors and contributors (roles from the statement of responsibility), publisher and year, language, sometimes series and summary |
| `LOC` (Library of Congress) | `http://lx2.loc.gov:210/LCDB?version=1.1&operation=searchRetrieve&query=bath.isbn%3D<isbn>&recordSchema=marcxml&maximumRecords=5`, free, no key; **plain HTTP**, the only way the LoC offers SRU (only the ISBN is sent; the answer is read like any other untrusted answer) | US editions (Marvel, DC, Image, IDW, translated manga): series and volume, title, publisher, year, authors with roles, summary |
| `OPENLIBRARY` | `https://openlibrary.org/api/books?bibkeys=ISBN:<isbn>&jscmd=data&format=json`, free, 1 request per second (3 with a contact address in the User-Agent) | English and international editions: title, authors, publisher, date, sometimes a summary |
| `GOOGLEBOOKS` | `https://www.googleapis.com/books/v1/volumes?q=isbn:<isbn>` (+ `&key=` when configured) | summaries, exact release dates, language; without a key Google's anonymous daily quota applies (shared per address) |

What is read from each (the parsers are documented in their classes):

- **DNB and LOC, MARC 21** (`Marc21Parser`): 245 title (`$a`; with a part, `$n` number and `$p` name: `$p` is the title and `$a` the series), 490/830/800/773
  series and volume (`$v`, `$q`; "Band 3", "Bd. 12" → `3`, `12`), 264 (else 260) publisher `$b` and year `$c` (else 008), 041 (else
  008) language, 520 summary, 100/700 authors ("Istin, Jean-Luc" → "Jean-Luc Istin") with the role from the relator code `$4`
  (`aut`, `sce` → writer, `art`, `ill` → penciller, `clr` → colorist, `trl` → translator, ...) or the term `$e` (the DNB's German
  Verfasser, Zeichner, Kolorist, Übersetzer, ...; the LoC's English author, artist, colorist, letterer, translator, ...); the DNB's
  001 gives the link `https://d-nb.info/<id>`, the LoC's 010 (LCCN) `https://lccn.loc.gov/<lccn>`. A volume without a title of its own is named
  "Series 3". Of several records, the one that lists the ISBN in 020 wins.
- **BNF, UNIMARC** (`UnimarcParser`): 200 title (`$a`; with a part, `$h` number and `$i` name: `$i` is the title and `$a` the
  series), 461 `$t`/`$v` and 225 `$a`/`$v` series and volume, 214 (else 210) publisher `$c` and year `$d` (else 100), 101 language,
  330 summary, 700/701/702 authors (`$a` surname, `$b` forename) with the role from the UNIMARC relator code `$4` (070 author, 690
  scenarist → writer, 440 illustrator → penciller, 730 → translator, 340 → editor; others, the BnF's colorists among them, are left
  out: UNIMARC has no code for them); the record's ARK gives the link `https://catalogue.bnf.fr/ark:/12148/<id>`. Of several
  records, the one that lists the ISBN in 010 wins.
- **KB, SPARQL JSON** (`KbSparqlParser`): `schema:name` title, `schema:author` and `schema:contributor`/`rdfs:label` people
  ("Nolane, R.D. (1955-)" → "R.D. Nolane"). The data has no roles, so they are read from the statement of responsibility in the
  book's `rdfs:label` ("Bij de poorten van de hel / scenario Richard D. Nolane ; tekeningen Maza ; inkleuring Digikore Studios ;
  vertaling [uit het Frans]: Kris De Saeger"): the lower-case role words (Dutch, French, English, German: scenario/tekst → writer,
  tekeningen/dessin → penciller, inkleuring/kleuren/couleurs → colorist, inkt/encrage → inker, belettering → letterer,
  vertaling/traduction → translator, omslag → cover) before the person's surname in the same `;` part. An author the statement
  gives no role is a writer; such a contributor is left out. (Real KB data, e.g. Wunderwaffen 2: the scenario writer and the
  translator are contributors, the artist and the colourist authors.) `schema:publication`/`rdfs:label` imprint ("Antwerpen : Standaard. 2019" →
  publisher and year), `dct:issued` year, `schema:inLanguage`, `schema:description` summary, `schema:isPartOf`/`schema:name` +
  `schema:position` series and number, the record URI as the link. One row per author; rows of the ISBN-13 match win.
- **Open Library**: `title`, `authors[].name` (writers: no roles), `publishers[0]`, `publish_date`, `notes`/`excerpts` as summary, `url`.
- **Google Books**: the item whose `industryIdentifiers` hold the ISBN (the search returns near matches too): `title`, `authors`
  (writers), `publisher`, `publishedDate`, `description` (HTML removed), `language`, `canonicalVolumeLink`.

Records are merged per value: the first catalogue that has a value gives it (series and number always come from the same record,
authors from the first record that has any).

## UPC lookup (Metron)

US comics (and many others sold in North America) carry no ISBN but a UPC: 12 digits for the publisher and the series, and a
5-digit add-on beside it for the issue (three digits for the issue number, one for the cover, one for the printing). The barcode
search reads both (`docs/architecture.md`, "Barcodes"; a ComicInfo.xml `GTIN` with the add-on counts too) and keeps them in
`book_gtin` as `0759606095582+00111` (`IssueCodes`). Only North American codes (an EAN-13 starting with 0 or 1, as a
UPC-A is written as an EAN-13) count as a UPC: a European periodical's ISSN (977) or a national product code (87 the Netherlands,
54 Belgium, ...) with a 5-digit add-on still groups duplicates, but no comic database knows it, so it is not looked up and not
counted on the library card (`booksUpcCount`). The book page shows admins the code the barcode search read, what its first digits
say and the page it is on (`GET admin/books/{id}/barcode`); Find books has "Has a UPC" (condition `upc`). The book catalogues
above know only ISBNs, so such a code is looked up in [Metron](https://metron.cloud), a comic database with an API:

- **Account**: Metron answers only signed-in requests. An account is free (metron.cloud, "Sign up"); its account page creates API
  tokens "for scripts and apps". The token goes into `MetronApiToken` (browser: Settings, "Metron API token"; a secret setting, never
  shown again) and is sent as `Authorization: Bearer <token>`, as Metron's own client library (mokkari 5) does. The older HTTP Basic
  sign-in with `MetronUsername` and `MetronPassword` still works while no token is set, but mokkari dropped it, so a token is
  preferred and wins when both are set. Credentials are sent only to `metron.cloud`, over HTTPS (a redirect to another host is never
  followed). Without a token or both of user name and password, Metron is never asked, the books with a UPC are not counted as
  pending, and they are looked up once an account is entered (nothing has to be scanned again).
- **Which books**: books without an ISBN that have an issue UPC (a 5-digit add-on; a UPC alone names only the series, and a 2-digit
  add-on is a magazine's month). A book with an ISBN is always looked up by its ISBN.
- **Requests**: the issue list by the code (`https://metron.cloud/api/issue/?upc=75960609558200111`, the 12 digits of the UPC-A
  and the add-on); when Metron does not know it (often another cover or a later printing), by the code without the add-on's last two
  digits (`?upc_starts_with=759606095582001`: the same issue in any cover or printing); then the issue
  (`/api/issue/<id>/`). Two or three requests per comic.
- **Limits**: Metron allows 20 requests a minute and 5,000 a day per account, so the client keeps at least 3.1 s between two
  requests (or `RequestIntervalMilliseconds`, when larger); about 1,700 comics a day at most. A 429 blocks Metron until its
  `Retry-After` (a minute to 6 hours) and the books are tried again later (`PARTIAL`, `FAILED`). A refused account (401, 403) blocks it
  for 6 hours or until another account is entered; the Server page's "Online catalogues" shows "sign-in refused: check the Metron
  API token".
- **What is read** (`MetronParser`): `title` (a trade's collection title), else the story titles (`name`, joined by "; ") as the
  title; `series.name` and `number` (the number is used under the rules below, when the series matches the folder); the
  publisher; `cover_date` (else `store_date`) as the release date, as ComicInfo's Year and Month are; `desc` as the summary;
  `series.language`; `credits` with their roles (Writer, Script, Story, Plot → writer; Artist, Penciller, Breakdowns, Layouts →
  penciller; Inker, Finishes → inker; Colorist, Colors, Color Separations → colorist; Letterer; Cover; Translator; the editors →
  editor; others such as Designer or Production are left out); `resource_url` as the link "Metron".
- **Recorded** like an ISBN: the answer per code in `isbn_lookup`, the book's lookup in `book_isbn_lookup` with the code
  (`0759606095582+00111`) in its `isbn` column, so the book page's "From catalogues" names Metron per field, and a book with the same
  code (a duplicate) never asks twice. The book page offers "Fill in by UPC" once a comic was looked up by its UPC.
- **Progress**: the library card counts the comics with a UPC among the identified books (`booksUpcCount`; the Statistics page lists them per source) and, with an
  account, includes them in "still to look up online".
- A configured ISBN list may name `METRON` too (`?isbn=<isbn>`, for trade paperbacks); it is in no built-in list.

The Grand Comics Database records barcodes too, but its API has no search by barcode (only by series name and issue number), so it
is not asked.

## What is filled

Only **empty** values, never a locked one, never one from ComicInfo.xml, EPUB metadata or an edit. A title, summary or authors
that a PDF's document information filled (docs/architecture.md, "PDF metadata") count as empty: the catalogue's values replace them.

| Value | Filled when |
|---|---|
| Book title | it is still the plain file name the scanner set ("Drachenritter 01"); a title read from the file name ("Drachenritter 01 - Jaina", docs/file-names.md) stays |
| Summary | empty |
| Release date | unset (a year alone becomes January 1st, as ComicInfo's `Year` without `Month`) |
| Number (and sort number) | it is the book's position in its series (not from ComicInfo, not edited, no number in the file name) **and** the catalogue's series is the book's series: their titles are equal, or the catalogue's ends with the folder's ("Die Legende der Drachenritter" for the folder "Drachenritter"); a publisher's collection ("Die große Asterix-Comic-Kollektion") or a spin-off numbers its volumes on its own and is not used |
| Authors | the book has none |
| Links | the catalogue pages ("Deutsche Nationalbibliothek", "Bibliothèque nationale de France", "KB, nationale bibliotheek", "Library of Congress", "Open Library", "Google Books") are added when not there |
| Publisher (the book's own) | empty |
| Series publisher, language | empty |

Filled values are not locked: a ComicInfo.xml added to the file later still replaces them, and an edit locks them as usual. The
series title is never changed (it comes from the folder).

## Several ISBNs

A book can print more than one ISBN: a digital album names its own (PDF) edition and the print edition ("ISBN (PDF): …",
"ISBN der Printausgabe: …", Splitter's PDFs), an album its hardcover and softcover. The book keeps **one primary ISBN**
(`metadata.isbn`, the field Komga and the app know) and its **other ISBNs** beside it (`metadata.otherIsbns`, StripWolf API only;
table `book_isbn`, per source in order of preference):

- **Where they come from**: the OCR (docs/ocr.md, "Find the ISBN") keeps every different ISBN of the page it took the ISBN from, in
  its order of choice (print before digital, labelled before bare, reading order); the first is the primary one. A barcode reads
  one number, ComicInfo.xml holds one, so they give no others. A changed file is read again and its ISBNs replaced.
- **Lookup**: a book whose primary ISBN came from the OCR (not locked, not edited) and that has others is looked up by each of them
  (every answer cached per ISBN, as always). The merged record that **fits the book** and has the **most values** (title, series,
  number, publisher, date, summary, language, authors) wins, ties going to the earlier ISBN (`IsbnChoices`, Domain). A record fits
  unless both it and the book have a volume number and they differ: a page that lists another volume ("also available: Band 2,
  ISBN …") must not give the book that volume's details. The winning ISBN becomes the primary one (source still `OCR`), the former
  primary one an other ISBN; the details are filled from the winner as below. When a catalogue could not be asked about one of
  them, the result is `PARTIAL` and the choice is made again later. An ISBN from ComicInfo.xml, a barcode or a person is never
  replaced.
- **Duplicates** match every ISBN of a book (docs/architecture.md, "Duplicates"): a paper scan with the print ISBN and the PDF that
  prints it beside its own are one group. The Duplicates page marks a copy that has the group's ISBN only as an other ISBN, with its
  own ISBN, since it may be another edition (or, rarely, another album).
- **Shown** on the book page ("Other ISBNs", each a search link) and found by the search box.

## When it runs

A `LookupIsbnTask` per library: after a scan that analyzed books, after a barcode or OCR search that found ISBNs or UPCs (in
batches, at least once a minute while the search runs), when the option is switched on, when an admin edits a book's ISBN, at
startup and once a day. Network only, no image or file work, so it runs on the background worker's own network lane, beside the
scans, conversions and the barcode and OCR searches: they never stop for a lookup, and a lookup that waits for a catalogue (Metron
allows one request every 3.1 s) never holds them up. The lookups of several libraries take turns on that lane, the library with
the higher background priority first. An admin's pause stops it between books; it goes on after the resume.

Within a run the books are grouped by their list of catalogues (an issue UPC asks Metron, a 978-90 ISBN the KB, a 978-3 one the
DNB, ...), and the groups run side by side, each one book at a time. Every catalogue still gets one request at a time at its own
pace (a gate per catalogue in the client, `RequestIntervalMilliseconds`, Metron's 3.1 s), so no catalogue is asked faster than
before; only a book for one catalogue no longer waits for another's. Lists that share a catalogue (Open Library, Google Books as
fallbacks) take turns at its gate.

When every catalogue of a group is blocked (a rate limit, a daily quota, a refused Metron account), that group stops (its books
are not marked failed) and the lookup plans itself for the moment the first block ends (`PlannedTasks`, a timer, no polling), so it goes on right then instead of waiting for the
hourly retry check. A lookup queued meanwhile by a search returns at once without asking anything.

An admin can also look up one book at once: the book page's "Fill in by ISBN" button (`POST /api/stripwolf/v1/books/{id}/isbn-lookup`,
docs/stripwolf-api.md), which works in any library.

## Cache, retries and limits

- **Per ISBN and catalogue** (`isbn_lookup`): the normalized record as JSON, or that the catalogue does not know the ISBN, or that it
  failed. Books with the same ISBN (duplicates, a copy in another library) never ask twice. A known record is kept; "not known" is
  asked again after `NotFoundRetryDays` (30), a failure after `FailedRetryHours` (6).
- **Per book** (`book_isbn_lookup`): the ISBN looked up, the result and when, and the filled fields each with the catalogue it came
  from (`fields`: `title:DNB,summary:GOOGLEBOOKS,links:DNB+GOOGLEBOOKS`). A later lookup of the same ISBN (a retry, "Fill in by
  ISBN") adds to `fields` and keeps the earlier entries, so a run that finds everything filled already does not forget them. Results: `APPLIED`, `NONE`, `FAILED` (no catalogue
  answered), `PARTIAL` (what the catalogues that answered knew is filled, but another could not be asked: a rate limit, the network).
  A book is looked up again when its ISBN changes, after `NotFoundRetryDays` for `NONE`, and after `FailedRetryHours` for `FAILED`
  and `PARTIAL`; that retry fills only what is still empty, so a later answer of a catalogue that was down is not lost.
  (Before, one rate-limited catalogue, Google Books without a key, held back what the DNB had found.)
- **Rate limits**: one request at a time per catalogue, at least `RequestIntervalMilliseconds` (1100) apart. A 429 or 503 (and
  Google's 403 quota answer) blocks that catalogue until its `Retry-After` (1 minute to 6 hours); the run stops when every catalogue
  is blocked (a book whose own catalogues are all blocked is tried again later). Google Books answers its daily quota with a 429
  that names "Queries per day" and no `Retry-After`: that blocks it for 6 hours too (without an API key the shared anonymous quota
  is often used up or 0, so Dutch, French and German books end up `PARTIAL` until a `GoogleBooksApiKey` is set). A `GoogleBooksApiKey` that Google refuses (400 "API key not valid", reason `API_KEY_INVALID`; or a 403 for a key restricted to
  other APIs, addresses or referrers, or a project without the Books API) blocks Google Books for 6 hours or until another key is
  entered, like a refused Metron account: one request instead of one failure per book, and the Server page's "Online catalogues"
  and the book pages say "API key refused: check the Google Books API key". Each request may take `TimeoutSeconds` (15); answers over 2 MiB are refused; XML is read without DTDs.
- **Progress**: `booksIsbnLookupPendingCount` in `GET /api/stripwolf/v1/admin/libraries/stats` (admins); the library card shows
  "(12 ISBNs still to look up)".

## Where the details came from

The book page (admins) shows a line "From catalogues" with the catalogue of each filled value and the date, e.g. "Deutsche
Nationalbibliothek: Title, authors, release date · Google Books: Summary (2026-12-12)" (`GET books/{id}/isbn-lookup`,
docs/stripwolf-api.md). Each catalogue's page is also added to the book's links. For `PARTIAL` and `FAILED` it names the
catalogue that could not be asked and why, e.g. "Google Books used up its daily quota (an API key raises it, see
docs/isbn-lookup.md); asked again after 2026-12-15 00:10" or "Open Library could not be reached (no answer in time); tried again
later" (`unavailable`: the catalogues of the ISBN's list that are blocked by a rate limit now, or whose last answer about it failed).

## Catalogue health

Catalogues change their interfaces now and then (an index renamed, a JSON field moved, an endpoint retired). So the client counts,
per catalogue since the server started: asked, found, unknown, failed, unreadable, rate-limited, problems in a row, the last time it
found something and the last problem. The Server page (admins) shows them as "Online catalogues" (`GET admin/isbn-lookup/catalogues`),
with a status: OK, not asked yet, rate-limited (until when), failing (3+ failures in a row), unreadable answers (the interface
probably changed) or "never found anything" (20+ answers without a hit: a silently changed query looks like that).

An answer counts as **unreadable**, not as "unknown ISBN", when it cannot be parsed (an HTML error page, a changed JSON shape) or
when an SRU server answers with a diagnostic (unsupported index or schema). After 3 unreadable answers in a row the log warns
`... its interface may have changed`. Each run of the background lookup logs a summary per catalogue at its end.

## Fetch details (search by title)

Many books have no ISBN at all: no ComicInfo.xml, no readable barcode, nothing for the OCR. For those, the book editor (admins) has
**Fetch details**: it searches the album by its title in the national library of the book's language, lists the editions found,
and fills the values of the one the person picks into the editor, where they can be checked before saving. Nothing is ever applied
without that pick (`GET books/{id}/catalogue-search`, `GET isbn-lookup/{isbn}` and `GET catalogue-records/{catalogue}/{id}`,
docs/stripwolf-api.md "ISBN lookup").

- **What is searched**: the book's title, not its file name or series: catalogues write series names in many ways or not at all,
  but always the album's title. A title that is only the file name ("Drachenritter 01", "Deel 02") or the series name counts as
  none: then the series is searched and only editions with the book's number are listed. Series and number only rank the
  results. The person can change all three and search again.
- **Which catalogue**: by the series' language, else the library's file name languages, else all of them: German → DNB (SRU,
  `tit=` per word, books only), French → BnF (SRU, `bib.title all`, printed texts), Dutch → KB, both its linked data
  (`data.bibliotheken.nl`, a SPARQL filter on the three longest title words, a few seconds; it has the newer albums but no album
  numbers) and its SRU interface (`jsru.kb.nl`, collection GGC; it has the numbers, "Suske en Wiske ; 145", but misses many newer
  albums), English → Metron and the Library of Congress together (below). Other languages have no catalogue that can be searched
  by title (yet). Words keep their diacritics: the DNB finds "schlüssel" but not "schlussel".
- **English**: most English comics are US single issues, which no library catalogues, so two catalogues are searched side by side:
  - **Metron** (only while a Metron account is configured, see "UPC lookup"): Metron has no title search, so it is asked for the
    issues whose series name holds every word of the book's series (`series_name`, the series as written without bracketed parts
    such as "(2016)") with exactly the book's number (`number`, leading zeros removed): one request, paced and rate limited with
    the UPC lookups (20 a minute). Without a series or a number Metron is not asked. Its list holds only series, number and cover
    date, no title, so these issues are ranked by their series instead of a title (the share of the series' words in the issue's
    series name, 6 points, and their overlap, 4 points, +3 for the number, which must be the book's) and shown as "Moon Knight
    (2021) #1" with the series' first year, as several series share a name. Picking one loads the issue (`/api/issue/{id}/`, one
    more request): story titles, summary, credits, cover date, the Metron page as a link, and the ISBN when the issue is a
    collected edition that has one (a single issue's UPC is not offered: the ISBN field holds ISBNs only).
  - **Library of Congress** (SRU, `dc.title=` per word): collected editions and graphic novels with an ISBN, scored like the other
    libraries' records. It is reached over plain HTTP only (port 210), so only the title words are sent.
  Books without a known language search these two as well (Metron only with a series and a number).
- **Ranking** (`CandidateScorer`): the share of the title's words in the record's title (words of the series do not count against a
  record that repeats it), +2 when the record names the series, +3 for the same album number and -2 for another, -5 for an omnibus
  (Sammelband, intégrale, bundeling, "3 in 1", several numbers in the title), -6 for audio books, e-books, films and dialect
  editions, -5 for another language, and +1.5 (+1 more) when the ISBN starts like the ISBNs of other books of the series (the same
  publisher). Records without any title word in common are left out. Tried on 210 Dutch albums of a real collection whose ISBN was
  known from the barcode: for 86% of those with a title in their file name the right album came first, for 60% even the very
  printing; the right printing is often second or third, so the list shows up to 8.
- **Picking**: shows what the catalogues of the picked ISBN's group know about it (the same merged record as an ISBN lookup, from
  the same cache), next to the book's values, ticked where the book has none yet; links are added to the book's. "Fill in" puts the
  ticked values into the editor; Save stores them as an edit. The ISBN gets the source `MATCHED` ("picked from a catalogue
  search"): an edition of the right album, not necessarily the printing in hand (only the barcode tells printings apart), so it is
  not locked, and the barcode and OCR searches still replace it when they read the book's own ISBN.
- **Series**: the book editor shows the title of the book's series (the series' own, shared by all its books; Save stores a change
  on the series). The picked record's series is offered too, but ticked only when the series has no title: it renames the series
  for all its books, and catalogues sometimes name a publisher's collection ("Carlsen Comics", "Collection Pilote") instead.
- Searches are paced and rate limited with the lookups of the same catalogue, may take up to 45 s (the BnF searches titles
  slowly), and are not counted in the catalogue health.

## Matching by title (background)

The library option **Find the ISBN by title** (`matchIsbnByTitle`, admin API, default off: it sends the titles out) makes the search
of "Fetch details" by itself for the books that nothing else identified, and takes only what is sure (`TitleMatchService`):

- **Which books**: in the catalogue, without an ISBN (a `MATCHED` one counts as one), none locked, no GTIN in ComicInfo.xml and no
  barcode code (UPC, press code), and only once the barcode search and the OCR search are done with the book where the library has
  them on: the exact evidence always comes first, and a later barcode or OCR find still replaces what the title search set.
- **What is searched**: the book's own values, as "Fetch details" without changes: its title (a book without a title of its own,
  "Deel 02", is skipped: without a title a match scores 5 at most), in the catalogue of its series' or library's language. Only
  German (DNB), French (BnF) and Dutch (KB) are searched: a book without a known language is skipped (every catalogue would be
  asked, for a guess), and so are English books (Metron's issue search was right for only 83% of the unique top hits in a trial
  on 2026-12-21, and the Library of Congress' title search was not measured).
- **What is taken**: the first candidate, when it has an ISBN and a score of at least 14: the full title (10 points) and the series
  (2) with the number (3), or the publisher's ISBN prefix (up to 2.5). Measured on 195 Dutch albums whose ISBN the barcode or OCR
  had read (2026-12-21): 122 (63%) reached 14, 103 of them the exact edition and 19 another edition of the same album, not one a
  wrong album; every wrong first candidate scored 13 or less, mostly 10 (the title alone). German showed the same on 26 books. A
  candidate whose ISBN another book of the series already has is not taken (one of the two is wrong, or they are duplicates).
- **The result**: the ISBN with the source `MATCHED`, as if a person had picked it in "Fetch details": not locked, replaced by a
  barcode or OCR find, and the ISBN lookup fills the book's empty details from it when the library has that option on. Each search
  is kept in `book_title_match` (`MATCHED`, `NONE`, `SKIPPED`, `FAILED`, with the best candidate's ISBN and score): a book that got
  its ISBN this way is never searched again, so an ISBN a person removed stays removed; `NONE` and `SKIPPED` are looked at again
  after `TitleMatchRetryDays` (90), `FAILED` after `FailedRetryHours`.
- **Pace**: the catalogues limit title searches strictly. In the trial the DNB answered 429/503 after 17 quick searches, after 6
  at 6 s apart and after 2 at 20 s, and each refusal also blocks the server's own ISBN lookups at the DNB. So the background search
  makes **one search per run** (`MatchIsbnByTitleTask`, on the network lane beside the ISBN lookups, stopped by an admin's pause),
  at least `TitleMatchIntervalSeconds` (60) apart per catalogue across all libraries; every refusal or failure doubles that
  spacing (up to 64 times, about an hour) and the next search waits for the end of the catalogue's block plus the spacing, so the
  ISBN lookups and a person's "Fetch details" get the catalogue back first; every answer halves it again. Between runs the next
  one is planned (`PlannedTasks`); at one a minute, 4,400 Dutch books take about three days. The hourly retry check and every scan
  queue the task again for books whose barcode and OCR searches finished meanwhile.

## Find in catalogue (a series)

An admin's **Find in catalogue** on a series page (`SeriesMatchService`, admin API "Find in catalogue" in `docs/stripwolf-api.md`)
matches a whole series at once, after an overview of what would change. It works in two ways: by volume, for every series, and by
album title, for German, French and Dutch ones (the series' own language, else its library's naming languages).

**By volume, in Metron or the Grand Comics Database.** Metron (needs the account of "UPC lookup") has US comics and rich details;
the [Grand Comics Database](https://www.comics.org) (GCD, below) has series of every country, European albums included. The dialog
begins in the catalogue the series is matched in, else in Metron for English series and those of no known language when an account is configured,
else in the GCD; the other one is a button away. The steps are the same, here as Metron does them:

1. **Volumes**: Metron's series list by the series name (`/api/series/?name=`, at most 3 pages): every volume with its start year,
   issue count, publisher and type. Several volumes share a name ("Batman (2011)", "Batman (2016)"); the year in the series title
   or folder name ("Batman (2016)": the year the volume began, as Metron and Mylar name them) suggests the volume that began then;
   without one, a volume is suggested only when it is the only one of that name, or the only single-issue volume with enough issues
   for the series' highest number (`IssueLineUp.Rank`). The admin picks; another name can be searched (folders named after a
   storyline).
2. **Overview**: the volume's issue list (`/api/issue/?series_id=`, 100 per request, all or nothing) lined up with the series'
   books by number (`IssueLineUp.Place`: "007" = "7", "½" = "0.5"). Each book shows its cover beside the issue's (fetched through the
   server, `GET admin/catalogue-covers`, only from Metron's image host, made small), the issue's number and cover date, and which
   of its fields a match fills: those still empty or the file name's (title, release date, summary, credits; locked ones never).
   Metron's list has no titles, credits or summaries, so their values come once the details are fetched. Books without an issue
   (`NO_NUMBER`, `NO_ISSUE`) are listed; two books with one number are both shown with the issue but not ticked (`SAME_NUMBER`).
   The volume's issues the series lacks are listed too. Nothing changes.
3. **Apply** matches the ticked books (`book_catalogue_match`, `PENDING`) and remembers the volume (`series_catalogue_match`); an
   unticked book is `SKIPPED` and never matched by itself. Then `FillMatchedIssuesTask` (at once, on the quick lane: a person asked)
   fetches each issue's details (`/api/issue/{id}/`, one request each at Metron's 3.1 s pace) and fills the book's empty fields by
   the rules of "What is filled", adds the Metron page as a link, and for a collected edition with an ISBN, the ISBN as `MATCHED`
   while the book has none. A barcode, the OCR, ComicInfo.xml and edits still win. A rate limit plans the rest for the end of the
   block; a failure is tried again after `FailedRetryHours`.
4. **New books**: after each scan or analysis and with the hourly retry check, the library's `FillMatchedIssuesTask` (network lane)
   lines up the numbered books of matched series that have no match yet with the volume's issue list (one or two requests per
   series) and fills in those with an issue; a book whose number the volume lacks (`NONE`) is looked at again after 30 days, or when
   its number changes. The same task keeps the volume's issue list (fetched again after 7 days), from which the series page names the
   issues the series lacks (`missing-books.md`, "On the series page"). **Forget match** drops the volume and the matches; what was filled stays.

### The Grand Comics Database

Its API, version 2 (`https://www.comics.org/api/v2/`, `GcdParser`), is read as follows:

- **Series** (`series/?name=&language=&year_began=`, 200 per page, at most 3 pages per language): the name is found as a part of a
  series' name, accents and case ignored, so articles are left out of it. Only series in the series' languages; the year only when
  the title has one, and without it again when nothing began then. Editions of one series (softcover, hardcover) are series of their
  own, so the dialog shows the binding and links to the series' page.
- **Issues** (`issues/?series=&variant_of=false`, 200 per page, at most 25 pages): number and date. Variants (reprints, other
  covers) are left out, as are issues without a number (`[nn]`); a number in brackets is one that is not printed on the issue, and brackets behind a number
  name a special edition of that issue (`9 [Jubiläumsausgabe]`), which counts as the same number (`IssueLineUp.NumberKey`). The
  covers are not used: their addresses expire.
- **Details** (`issues/{id}/`, one request per matched book): title, date, publisher, credits of the comic stories and the cover, the
  synopsis when there is a single story, the ISBN, and the issue's page as a link.
- **Account**: none is needed for a try: 30 requests an hour. With a free comics.org account it is 2,000 a day
  ([sign up](https://www.comics.org/accounts/register/), then `GcdUsername` and `GcdPassword`; browser: Settings, ISBN lookup). They go
  only to `www.comics.org`, over HTTPS, as HTTP Basic; the API's tokens can only be made by sending the same password, so they
  would save nothing. A refused account is asked again after 6 hours or once other details are entered; a 429 waits as long as `Retry-After` says.
- **Licence**: the data is [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/). The dialog and the series page name the Grand Comics Database
  and the licence where they show it.
- It is never asked about ISBNs or UPCs and cannot be named in `Sources`.

With an account the server also finds issue lists by itself (`missing-books.md`, "Issue lists found by themselves").

### German, French and Dutch series by album title

The background title
search ("Matching by title") searches each album and takes only sure finds (score 14 or more). The overview lists the series'
books with the best album the search found for each, also the unsure ones it left (with their score), whether it was searched,
and the ISBN a book has. The admin can show an album's details (`GET isbn-lookup/{isbn}`) and ticks the right ones; Apply makes
their ISBNs the books' ISBNs as `MATCHED` (only while a book has none and no code from its file or barcode), and the ISBN lookup
fills their details when the library has that option on. Books are searched only by the background search (or "Fetch details"
per book): a series-wide search now would ask the catalogues faster than they allow.

## Configuration

Section `StripWolf:IsbnLookup` (environment `StripWolf__IsbnLookup__Name`):

| Key | Default | Meaning |
|---|---|---|
| `Sources` | `OPENLIBRARY`, `GOOGLEBOOKS` | The catalogues, in order, for ISBNs of a group without a list (`StripWolf__IsbnLookup__Sources__0=OPENLIBRARY`); unknown names are logged and skipped |
| `SourcesByGroup` | the table above | Lists per ISBN prefix, each replacing the built-in list of that prefix: `StripWolf__IsbnLookup__SourcesByGroup__9783__0=DNB`, `...__9783__1=GOOGLEBOOKS` (digits only in environment variables; `978-3` works in JSON). `NONE` as the only entry asks nobody for that group |
| `GoogleBooksApiKey` | unset | Google Books API key (else the anonymous quota): turn on the [Books API](https://console.cloud.google.com/apis/library/books.googleapis.com) in a Google Cloud project, then create an API key under [Credentials](https://console.cloud.google.com/apis/credentials); the Settings page links both |
| `MetronApiToken` | unset | An [API token](https://metron.cloud/accounts/tokens/) of a metron.cloud account (Bearer): with it, comics without an ISBN are looked up by their UPC (see "UPC lookup") |
| `MetronUsername`, `MetronPassword` | unset | The older Basic sign-in to Metron, used only while `MetronApiToken` is unset |
| `GcdUsername`, `GcdPassword` | unset | A free [comics.org account](https://www.comics.org/accounts/register/) (Grand Comics Database): 2,000 requests a day instead of 30 an hour, and issue lists found in the background |
| `FindIssueLists` | `true` | With that account: find the issue lists of numbered series by their names (`missing-books.md`) |
| `ContactEmail` | unset | Added to the User-Agent; Open Library then allows 3 requests per second |
| `RequestIntervalMilliseconds` | 1100 | Least time between two requests to one catalogue |
| `TimeoutSeconds` | 15 | Longest request |
| `NotFoundRetryDays` | 30 | An ISBN nobody knew is asked again after this |
| `FailedRetryHours` | 6 | A failed lookup (or background title search) is tried again after this |
| `TitleMatchIntervalSeconds` | 60 | Least time between two background title searches in one catalogue (doubles after each refusal) |
| `TitleMatchRetryDays` | 90 | A book whose title search found no sure match, or had nothing to search, is looked at again after this |

## Not done (yet)

- Covers from the catalogues (the book's own first page is the better cover for a scan).
- Series titles, genres and tags (catalogue subject headings rarely fit comics).
- Flemish albums the Dutch libraries do not hold: KBR, the Belgian national library, has no open interface for its bibliography.
- Filling gaps of a translation from its original (a German Splitter album from the French album): catalogues rarely record the
  original's ISBN (MARC 765 / UNIMARC 454 hold a title at best), and matching by title is not reliable enough to write into a book
  without a person's pick ("Fetch details" does it with one).
- Further catalogues (ComicVine needs a key and matches by series, not ISBN; the Bedetheque has no API).
- Comparing a book's cover with Metron's (its `cover_hash_near` search finds issues by the cover's perceptual hash) to suggest a
  volume or settle `SAME_NUMBER`; "Find in catalogue" shows both covers for a person to compare.
