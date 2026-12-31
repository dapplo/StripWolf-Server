# End-to-end tests

A Playwright script that drives the real browser client against a running, published server: claim, the setup wizards (the server's steps and then a library's, their errors and defaults, going back, skipping, going on from the home page, another library, "New library"), sign-in, a library
scan (with the library card: its totals from `GET /api/stripwolf/v1/admin/libraries/stats` and its labelled settings), home, the series link on its book cards, customizing the home page (hiding and moving rows, clearing and restoring the recent lists, marking them as seen), narrowing it to one library, the library grid with filters and sorting, selecting many series (the actions open below the "Select" button and stay below the app bar while scrolling, a ticked cover does not move), moving books to another series (from the editor with a part of the name typed, several from the series page, and back), series and book pages (the book page's back arrow returning to the page the book was opened from, past the reader, or to the series for a book opened directly), the reader (keys, the "Keyboard shortcuts" help fitting its panel in every language and screen size, click zones, pan and zoom with the mouse, the keys and a phone's pinch, one-finger panning, double tap, a swipe at the page's edge and a finger moving over the previews without turning the page, hidden white borders in every fit and with two pages, double, right-to-left, continuous, progress resume, next book), reading offline (through a proxy that refuses, hangs or answers 502: the kept pages and previews, the progress sent afterwards, a book that is not kept, the limit on the account page, sign-out removing everything), search, the "Find books" page (the everyday form, books added today and in the last 7 days, the remembered "Expert filters", a quick search, filters from the form and the address, sorting by a column, a shared link, the page on a phone), comparing two books (two ticked in a series, both sides turning, zooming and moving together, one side shifted, a reload, swapped sides, "Compare with…" on the book page, nothing on a phone, no progress saved), collections and read lists, shelves (a series put on a new shelf from its page, the Shelves page, a shelf made in the editor from genres with a left-out genre, a user limited to that shelf seeing only that series and only its library), the metadata editors,
the account page (password change, API key), the UI language (a German browser gets the German UI, Account › Language switches it to Dutch and back), connecting the app by pairing (the QR code decoded from the page's SVG by `qrdecode.js`, the `pair.html` page it leads to offering the `stripwolf://pair` app link, the short code, redeeming it over HTTP, "Connected", the key's revocation), signing in a browser on another device with a code (the QR code's `/code#<code>` link opened by a tablet over plain http on a host name, the code gone from the address bar and never in a request URL, a persistent HttpOnly cookie, "Signed in on E2E tablet", a used link refused, a phone typing the short code from the sign-in page's link, "Sign out everywhere" ending both), a restricted user (no download link without `FILE_DOWNLOAD`) and sign-out, local artwork (a `cover.jpg` next to the kids series becomes its selected `SIDECAR` poster), ComicInfo page data (types, a declared double
page, bookmarks, a FrontCover that is not the first image, the book details block and the character search), the reader's own bookmarks (set in the panel and by key, a note, the marks on the slider, a jump, the book page, the "My bookmarks" page, removed again), "Want to read", a series set aside and the reading history (the star on a book and a series, the home row and the page, "Keep reading" without the series and "Undo", the entry of a reading, cleared), the full-size cover while its pages are held back (the enlarged thumbnail, turning over to a plain back, no jump when the pages come), a last page marked as an advertisement in the panel editor (skipped by the reader, the page before it on the back of the 3D book, both back with "Skip advertisements" off), uploads (a
writable library created by the server, the Upload role in the users admin and the Replace books role off by default, a ~30 MB comic sent in chunks with pause and
resume, a file refused by name and one refused by content, replacing a book of the writable library (the original file kept
unchanged and hidden, the new file in its place) and bringing it back, replacing a book of the read-only
library and bringing it back, deleting files, the upload page on a phone), "Keep offline" on a book and a series (the Downloads page,
and the home page and the reader without the server), PDFs and EPUBs (a library of a comic PDF, a
text PDF, a comic EPUB and a text EPUB: the text books kept out of the catalogue and listed under "Ignored files"
(filters, the text PDF's cover and "Look" opening it in the reader, download link, "Treat as comic" and undo, the page on a phone and on a tablet with the side menu, where the rows turn into cards so file names stay readable), the format labels, the PDF and the EPUB in the reader, the text EPUB's download-only
note, "Download as CBZ" with the ComicInfo.xml and bookmarks checked, the original still sent by the Komga download, and
the conversions ahead of time into the cache and the "Conversions" admin page, the library editor's write folder (created by
the server, the "Write folder" chip and the conversion line on the library card), the library option `convertToCbz` storing
CBZs in that write folder for the same books (no copies, nothing in another library), once), solid archives (a library of a solid CB7 and a solid CBR: `media.solid`, the "Convert solid CBR and CB7 archives" switch on
by default, both converted ahead of time, "Solid archive (converted)" on the book page, first and last page in the reader), live
updates (a book copied into a library and scanned appears on the open series page of the admin and of the restricted user
without a reload, and goes again after "Empty trash"), watching for changes (the kids library's "Watch for changes" switch and a settle time of 2 s in the library editor, a series
folder copied in under a temporary name and renamed, imported by itself after the settle time and shown as "Scan of changed
folders", a rename keeping the book, the deleted folder marked deleted), scan progress (the panel on the Libraries page and the badge in the
navigation while a 900-book scan runs and a child reads: phase, "x of 900 books", speed, time left, "Slowed down while someone
reads", the same numbers from `GET /api/stripwolf/v1/admin/tasks/progress`, and the result once it ended; with two comics, two solid
archives and two text books among the books: "2 ignored", "4 of 4 converted to CBZ" as the conversions finish, the library's
"4 of 4 books converted" and "2 kept out of the catalogue", and its link to the ignored files list filtered to that library), barcode ISBNs and duplicates (a library whose
book has an ISBN barcode on its last page, an identical copy of it, a different file with that ISBN as ComicInfo GTIN and a book
without: "ISBN from the barcode on the back cover" on by default, the ISBN with its source on the book page and found by a search
with hyphens, the library card's "1 from ComicInfo, 2 from barcode, 1 without", "3 books read", "2 ISBNs found" and
"2 groups of duplicates", the "Duplicates" page with its identical-files and same-ISBN groups, reason chips and links; the card
and the page are also shot at device scale 2), cover and page caching (after
library, home and library again, and after leaving a reader page and coming back, no cover or page that was shown before reaches the
server again, counted with the DevTools protocol), "Check again" on the ignored files list (a damaged CBZ in the library
`/tmp/e2e-lib/repair`, repaired in place with the same size and modification time: a scan leaves it unreadable; "Check again" runs at once, also while the background work is paused, and shows "Checked again …: still failing"; after the repair "Check again"
reads it, the row goes and a note says it can be read now), "Check all again" (a PDF that needs a look and two text PDFs in the
library `/tmp/e2e-lib/recheck`: "Check again" on each row, the button's count with one reason chosen, the confirmation, "3 files
queued", every row "Queued" while paused and "Checked again …: no change" afterwards), lettered PDFs and why a file needs a look (the library `/tmp/e2e-lib/lettered`: a digital comic lettered as text over its art is a comic, its extras with running text over pictures are listed with their `samples`, "Looked at 6 pages: 4 comic, 2 text, 0 unclear", "Pages looked at" with lettering and running text and a page link opening the reader there, the list on a phone), panel by panel (a CBZ with an ACBF document in the library
`/tmp/e2e-lib/panels`: its panels from `GET books/{id}/panels` and the `panels` search, key P zooming to each panel with the
rest dimmed, a page without panels shown whole, back to the last panel of the previous page, a click zone, the button turning it off), the panel editor (opened from the book page, two panels drawn with the mouse on a page without
panels, O sorting them, the page saved as EDITED and Enter checking it, S and Ctrl+Z on the slanted ACBF panel, the drawn panels read
panel by panel, and from the reader to the editor and back: the pencil, a change made just before leaving, a page marked as an advertisement passed over after the browser's Back), the Settings page (a setting that can be off is a checkbox with its number
behind it, wrong numbers say what is allowed and why and keep "Save changes" from sending anything, a value saved and reset), with
screenshots at 1280x800 and 390x844.

Every step fails on a console error, a CSP violation, a failed request or an HTTP error that the step did not provoke on
purpose (`allow(status, pathPattern)` in `steps.js` lists the expected ones, each with the reason).

It is not part of `dotnet test`: it needs a published server, a generated library and a Chromium for Playwright.

## Run

```sh
# 1. a library: 4 generated series (19 CBZ with ComicInfo, a manga, spreads, one book with a ComicInfo <Pages> list), the CBR/CB7 fixtures, a PDF without pages, and a kids library (with a cover.jpg);
#    plus /tmp/e2e-lib/upload-src (files for the upload step), /tmp/e2e-lib/docs (PDFs and EPUBs, written with tests/Shared/TestDocuments.cs)
#    /tmp/e2e-lib/solid (the solid CB7 and CBR fixtures), /tmp/e2e-lib/barcodes (back covers with an ISBN barcode) and
#    /tmp/e2e-lib/panels (a CBZ with ACBF panel frames) and
#    /tmp/e2e-lib/recheck (a PDF that needs a look and two text PDFs) and /tmp/e2e-lib/lettered (a lettered PDF comic and a PDF with running text over pictures).
#    The run creates the writable library /tmp/e2e-lib/uploads and the write folder /tmp/e2e-lib/docs-write itself.
dotnet run --project tests/e2e/libgen -c Release -- /tmp/e2e-lib/comics /tmp/e2e-lib/kids tests/StripWolf.Server.Tests/Core/Fixtures

# 2. a fresh server (an unclaimed data directory) that may read /tmp/e2e-lib
dotnet publish src/StripWolf.Server -c Release -r linux-x64 -o /tmp/pub
StripWolf__DataPath=/tmp/e2e-data StripWolf__LibraryRoots__0=/tmp/e2e-lib ASPNETCORE_URLS=http://127.0.0.1:5280 /tmp/pub/StripWolf.Server &

# 3. the run (needs the `playwright` npm package with its Chromium); screenshots go to the last argument
node tests/e2e/e2e.js http://127.0.0.1:5280 /tmp/e2e-lib/comics /tmp/e2e-lib/kids /tmp/e2e-shots
```

`E2E_STEPS=claim,create-library-and-scan,reader-single node tests/e2e/e2e.js ...` runs a subset (later steps rely on
state from earlier ones, so keep the prefix they need). A failing step leaves `/tmp/e2e-fail-<step>.png` and the run goes on
with the next one, so one run shows everything that is broken (a step that needs the failed one's state then fails too);
`E2E_FAIL_FAST=1` stops at the first failure. The last line counts the steps and names the failed ones. The exit code is 0
only when every step passed and no problem was recorded.

The run claims the server and creates `/tmp/e2e-lib/uploads`, `/tmp/e2e-lib/docs-write` and `/tmp/e2e-lib/repair`, so start each run with an empty data directory and without those folders.
