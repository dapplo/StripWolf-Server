# Panels

Panel-by-panel reading in the browser reader, built on the panels of a comic's own ACBF document. The panel editor in the
browser lets people draw and correct panels. Saving panels into the file, the panel detection and the training export come later.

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
`x,y,w,h` per panel and for a frame that is not an axis-aligned rectangle its outline after a `|` (`PanelCodec`). Frames are
clamped to the page, frames under 1% of the page width or height are dropped, at most 200 per page. A page whose size is not known
(a page the analysis could not measure) gets no panels.

**Files are never changed.** The database is the working copy because libraries can be read-only, a repack changes the file hash,
and ACBF cannot mark panels as unreviewed. Writing the panels into a writable CBZ comes next.

A new analysis replaces the ACBF panels with the ones the file has now. Panels that are not from the file (`EDITED`, `DETECTED`)
are taken before the pages are replaced and put back on the page with the same CRC-32 and size, else the same file name; a page
that is gone loses them.

Books analyzed before panels were kept (`media.panels_read = 0`) get them from `ReadPanelsTask`, queued for every library at
startup: the lowest priority (with the barcode searches, after the ISBN lookups), gives way to any other task and pauses while
someone reads. It opens only the archive's entry list and its `.acbf` entry (no page is decompressed), once per book
(`PanelService`).

## The panel editor

"Edit panels" on the book page (for admins and users with the right "Edit panels", `PANEL_EDIT`, who can also read pages) opens
`/book/{id}/panels`: the page with its panels as numbered boxes, a strip of all pages (green: checked, orange: panels not checked),
and the commands of StripWolf's PanelBench label editor:

| Key | Does |
|---|---|
| drag on empty space | draws a panel; drag a panel to move it, a corner to resize it (an outline becomes its box) |
| Enter | the page is checked, saved, and the next page opens |
| Delete, Backspace | deletes the selected panel |
| `[`, `]` | the selected panel one place earlier or later in the reading order |
| S | the whole page is one panel (a cover, a splash page) |
| O | sorts the panels into rows, top to bottom, left to right (right to left for a right-to-left series) |
| D | copies the panels of the previous page |
| N, P, arrows | next, previous page; U the next page that is not checked |
| Ctrl+Z | undoes the last change of the page |

Every change is saved shortly after it is made and when another page opens (`PUT books/{id}/panels/{number}`), as source `EDITED`.
An edit replaces the page's ACBF frames in the database (never in the file) and survives a new analysis. Only checked pages are
read panel by panel and count for the search values `REVIEWED` and `COMPLETE`; a checked page without panels (a text page) counts
as checked. Outlines that came from ACBF are drawn and kept; moving keeps them, resizing turns them into boxes.

## API

`GET /api/stripwolf/v1/books/{id}/panels`, `PUT /api/stripwolf/v1/books/{id}/panels/{number}` (`docs/stripwolf-api.md`, "Panels") and the book search condition `panels`
(`docs/book-search.md`): `ACBF`, `REVIEWED`, `COMPLETE` (every page has reviewed panels), `DETECTED` (only unreviewed panels),
`NONE`. The book search has a quick search "With panels" (`panels=REVIEWED`).

## Reading panel by panel

The reader shows a panels button in the top bar (and a setting "Panel by panel") when the book has reviewed panels; key P toggles
it. It needs single-page mode and switches to it. Each step zooms the page so the next panel fills the screen (with a small
margin) and darkens the rest; after the last panel of a page comes the next page's first panel, and pages without panels are shown
whole. Going back lands on the last panel of the previous page. Keys, click zones, swipes and the wheel turn panels; the page label
shows the panel (`· 2/5`). A panel with a slanted outline is shown by its bounding box. Continuous scroll and double-page mode turn
it off. The setting is remembered like the other reader settings.
