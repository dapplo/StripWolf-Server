# Panels

Panel-by-panel reading in the browser reader, built on the panels of a comic's own ACBF document. The panel editor in the
browser lets people draw and correct panels and save them into the comic's CBZ. The panel detection and the training export come
later.

## Where panels come from

- **ACBF frames** (`docs/acbf.md`): every `<frame points="...">` of a page (and of the cover page) of an ACBF document, inside a
  CBZ/CBR/CB7 or a standalone `.acbf` book. They are read with the rest of the book at analysis time, also when the archive has
  a ComicInfo.xml that wins for metadata and page order. Frames are matched to pages by the image `href`, as the page order.
- **The panel editor** (`EDITED`): drawn or corrected by a person, below.
- Later: found by the panel detection (`DETECTED`, not reviewed).

A page keeps the panels of the highest source: a person's panels beat ACBF, ACBF beats a detection.

## How they are stored

Table `page_panel`, one row per page with panels (`book_id`, `number`, `source`, `reviewed`, `panels`, `panel_count`, the page's
`file_name`, `crc32` and `file_size`). Panels are normalized to 0..1 of the page (x to the right, y down), in reading order, as
`x,y,w,h` per panel and for a frame that is not an axis-aligned rectangle its outline after a `|` (`PanelCodec` in the Formats package, shared with the StripWolf app). Frames are
clamped to the page, frames under 1% of the page width or height are dropped, at most 200 per page. A page whose size is not known
(a page the analysis could not measure) gets no panels.

**The database is the working copy.** Libraries can be read-only, a rewrite changes the file hash, and ACBF cannot mark panels as
unreviewed. A file changes only when a person saves the panels into it (below).

A new analysis replaces the ACBF panels with the ones the file has now. Panels that are not from the file (`EDITED`, `DETECTED`)
are taken before the pages are replaced and put back on the page with the same CRC-32 and size, else the same file name; a page
that is gone loses them.

Books analyzed before panels were kept (`media.panels_read = 0`) get them from `ReadPanelsTask`, queued for every library at
startup: the lowest priority (with the repeated pages, after the barcode searches), gives way to any other task and pauses while
someone reads. It opens only the archive's entry list and its `.acbf` entry (no page is decompressed), once per book
(`PanelService`).

## The panel editor

"Edit panels" on the book page (for admins and users with the right "Edit panels", `PANEL_EDIT`, who can also read pages) opens
`/book/{id}/panels`: the page with its panels as numbered boxes, a strip of all pages (green: checked, orange: panels not checked),
and the commands of StripWolf's PanelBench label editor, with the polygon tools of the StripWolf app's editor (its tool key P is
the previous page here, so the polygon tool is T):

| Key | Does |
|---|---|
| drag on empty space | draws a panel; drag a panel to move it, a corner of a box to resize it |
| T (or the Polygon button) | the polygon tool: each click on the page places a corner of an outline; a click on the first corner, a double click or Enter closes it into a panel, Escape drops it, Backspace takes back the last corner |
| drag a corner of an outline | moves that corner (the panel's box follows) |
| double click on the selected panel | adds a corner on its nearest edge; a box becomes an outline with its four corners plus the new one |
| Alt+click on a corner of an outline | removes that corner (at least 3 stay) |
| Box ↔ polygon (button) | the selected box becomes an outline of its four corners, to move them one by one; an outline becomes its box |
| Enter | the page is checked, saved, and the next page opens |
| Delete, Backspace | deletes the selected panel |
| `[`, `]` | the selected panel one place earlier or later in the reading order |
| S | the whole page is one panel (a cover, a splash page) |
| O | sorts the panels into rows, top to bottom, left to right (right to left for a right-to-left series) |
| D | copies the panels of the previous page |
| N, P, arrows | next, previous page; U the next page that is not checked |
| Ctrl+Z | undoes the last change of the page |

Every change is saved shortly after it is made and when another page opens (`PUT books/{id}/panels/{number}`), as source `EDITED`.
An edit replaces the page's ACBF frames in the database (the file only when the panels are saved into it) and survives a new
analysis. Only checked pages are
read panel by panel and count for the search values `REVIEWED` and `COMPLETE`; a checked page without panels (a text page) counts
as checked. Outlines (ACBF frames that are not boxes, or drawn with the polygon tool) are drawn as they are, kept when moved, and
saved as the frame's points; an outline takes up to 1,000 corners, as many as the server reads from a file's frame.

## From the reader and back

Users who may edit panels have a pencil in the reader's top bar (key E): it opens the editor on the page on screen (in double-page
mode the first of the two), for example to mark a scanner's page as an advertisement or to correct a panel. "Back to reading" in the
editor, or the browser's Back, returns to the page that was being read, also after other pages were edited, and within the same read
list. The editor stores the last change before it closes, so the reader shows it. A page that is skipped from then on (an
advertisement, a deleted page) is passed over: the reader opens on the next page, or on the last one when nothing follows.

## Page types

The editor's side bar also sets the open page's **type** (ComicInfo's page types: front cover, story, advertisement, letters, back
cover, deleted, ...) and whether it is a **double page** (`PUT books/{id}/pages/{number}/type`, saved at once). Table `page_edit`
keeps them; they are written over the types ComicInfo.xml gives (`media_page`), so the reader, the search condition `pageType`, the
cover (a new front cover makes the book's cover again) and conversions use them. A new analysis or metadata refresh reads ComicInfo
again and applies them again; like panels they find their page by checksum and size, else file name. "Save panels into the file"
writes them into the CBZ's ComicInfo.xml (`ComicInfoRewriter.SetPageTypes`: only `Type` and `DoublePage` of those pages change,
everything else stays); a CBZ without a ComicInfo.xml keeps them on the server only (a new ComicInfo.xml would change where the book's
metadata comes from).

## Saving panels into the file

"Save panels into the file" in the editor's side bar writes the panels of the **checked** pages (and the page types set in the
editor, above) into the book's CBZ, so other apps
(the StripWolf app, ACBF viewers) can read them. It is offered only for a CBZ where the server may change files: a library marked
writable, or a book in the library's write folder (`LibraryFiles.Replace`, the same rule as deleting); otherwise the side bar says why
(read-only library, not a CBZ). A confirmation comes first.

A book in another format (PDF, comic EPUB, CBR, CB7, standalone ACBF) gets the panels in the CBZ its library keeps of it in the write
folder (`.stripwolf-converted`, library option "convert to CBZ" with a write folder, `docs/architecture.md`); the original file is
never changed. Downloads serve that CBZ by default, so the app gets the panels. When there is no current CBZ yet, saving starts the
book's conversion at the front of the queue (state `CONVERTING`) and the conversion writes the panels. Every library conversion
writes the book's checked panels that are not from its file into the CBZ it stores, so a new conversion (after the original
changed) keeps them. Without "convert to CBZ" and a write folder such a book keeps its panels on the server only.

- The CBZ's ACBF document (the one the analysis reads: the shallowest `.acbf`) keeps everything (metadata, text layers, jumps,
  embedded data); only the `frame` elements of the checked pages are replaced, at the place of the old ones. Pages it does not list
  are added to the end of its `body` in book order, so its page order does not change.
- A CBZ without one gets a new `book.acbf` that lists every page in book order with placeholder metadata (`AcbfWriter`). Such a
  document of only panels (`AcbfDocument.IsPanelDocument`) gives no metadata and no page order: the book keeps its title from the
  file name or its ComicInfo.xml.
- Pages that are not checked keep what the file has. Panels are written in pixels of the page image (rounded); a box as its four
  corners, an outline as its points.
- Every other entry is copied unchanged (name, time, content; stored entries stay stored). The new file is written next to the old
  one under a hidden temp name, flushed and renamed over it, so a failure leaves the file as it was. The book stays the same book:
  its page images are the same, so the panels stay with their pages (and stay `EDITED`); it keeps its file hash and takes the new
  size and time (docs/comicinfo.md, "Writing details into the files", "The same book afterwards").

## API

`GET /api/stripwolf/v1/books/{id}/panels`, `PUT /api/stripwolf/v1/books/{id}/panels/{number}`, `GET` and `POST
/api/stripwolf/v1/books/{id}/panels/file` (`docs/stripwolf-api.md`, "Panels") and the book search condition `panels`
(`docs/book-search.md`): `ACBF`, `REVIEWED`, `COMPLETE` (every page has reviewed panels), `DETECTED` (only unreviewed panels),
`NONE`. The book search has a quick search "With panels" (`panels=REVIEWED`).

## Reading panel by panel

The reader shows a panels button in the top bar (and a setting "Panel by panel") when the book has reviewed panels; key P toggles
it. It needs single-page mode and switches to it. Each step zooms the page so the next panel fills the screen (with a small
margin) and darkens the rest; after the last panel of a page comes the next page's first panel, and pages without panels are shown
whole. Going back lands on the last panel of the previous page. Keys, click zones, swipes and the wheel turn panels; the page label
shows the panel (`· 2/5`). A panel with an outline is zoomed to by its bounding box, and the parts of that box outside the outline are darkened too, so
only the panel itself stays bright. Continuous scroll and double-page mode turn
it off. The setting is remembered like the other reader settings.
