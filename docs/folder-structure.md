# Folder structure of a library

Every folder with books directly in it is a series, at any depth, as in Komga. This page is about the folders around those: a
library sorted by author, by publisher or by franchise, and series split over several folders. An admin says what such a folder
stands for ("Folder structure" in the "More" menu of a library's card, `/admin/libraries/{id}/folders`). Describing the folders
changes nothing on disk. For a writable library the server can also move the files into a structure: "Arranging the files" below.

## What a folder can be

| Kind | API | Meaning |
|---|---|---|
| Group of series | `GROUP` | Any way to sort. Each folder inside it with books is its own series. What every folder is unless said otherwise |
| Author | `AUTHOR` | A group named after a person. That person is the writer of the books below it that have none |
| One series | `SERIES` | The books in it and in every folder below it are one series (`Green Lantern/v2` with `001-050` and `051-100`) |

**Per depth** the admin picks what the levels stand for. The depth is that of the folder with the books, counted from the library folder:

| Depth | A folder | Can be picked as |
|---|---|---|
| 1 level | `Saga` | Series; nothing to pick |
| 2 levels | `Garth Ennis/303` | Group / Series (the default), Author / Series, or Series / part of the series |
| 3 levels | `Vertigo/Garth Ennis/Preacher` | Group / Group / Series (the default), Group / Author / Series, Author / Series / part, and so on |

The same goes on up to 8 levels (`FolderRules.MaxDepth`); deeper folders are groups around a series. The page offers the depths the library has, with an
example of each. A folder can hold books at several depths: each book is read by its own (`Green Lantern/Annuals` with 2 levels,
`Green Lantern/v2/001-050` with 3).

**A mark on one folder**, at any depth, wins over its level: in a library picked as Author / Series, `X-Men` can be marked as a group. The levels say nothing
about the folders inside a marked one: those are groups unless they are marked too. Of several
`SERIES` folders inside each other the outermost counts, of several `AUTHOR` folders the nearest.

The code is `FolderRules` in the domain. `LibraryFolders.SeriesUrl` is the only place that turns a book's folder into the folder of
its series, so full scans, change scans, uploads, moved books and the preview agree.

## One series from several folders

- Books keep their ids, read progress and details. The series of the folder with the most books takes the new place and keeps its
  id, details, covers and lists. The other series end; their labels and what users marked them as go along, but details typed for
  them and their places in collections do not come back when the folder is split again.
- Books are ordered as in every series (`docs/file-names.md`), so folders that each start at number 1 mix. Such folders are
  better left as separate series.
- A sub-folder in the library's write folder belongs to the series too. An excluded folder stays excluded.

## Authors

`Arleston, Christophe` is read as Christophe Arleston. The name is not stored with the book: `series.folder_author` holds it and
`BookCreditSql` adds it where the people of a book are read or searched. So a ComicInfo file, a catalogue or an admin still fills in
the writer and then wins, and the name is gone at the next scan when the folder is described differently. A book whose authors are
locked is left alone.

## Unclear titles

A folder name with only numbers and words that any series could have (`Annuals`, `Special`, `001-050`, `v2 (1960-1989)`) gets the
folders above it in front, up to the first name that says something: `Green Lantern v2 (1960-1989): Annuals`. This holds for every
library, without marking anything. The name of an author folder is not put in front. As with every title from a file name, only a
title that is unlocked and still the scanner's own follows (`FolderTitles`).

## Preview and saving

The page shows before saving how many series there will be, which folders become one series, which titles change and which authors
come from folders. The preview works from the books the catalogue knows and reads no file. Titles that ComicInfo gives or an admin
typed are not told apart, so the list of titles can name one that will stay. Saving queues a scan of the library.

A folder is marked by its path. When it is renamed on disk its mark no longer fits; the page lists such marks to remove.

## Arranging the files

"Arrange files" in the "More" menu of a library's card (`/admin/libraries/{id}/arrange`) lays the folders of a writable library out in
one way. The library keeps the choice (`library.folder_target`), and new series follow it.

| Structure | API | Folder of a series |
|---|---|---|
| As it is | `NONE` | Existing ones stay; a new one lies directly in the library. The default |
| Series | `SERIES` | Directly in the library |
| Author / Series | `AUTHOR_SERIES` | In the folder of its writer. A series without a known writer lies directly in the library |

**Existing files only move when an admin approved the list.** The page shows every series that would move with its old and new
folder, and the series that have to stay with the reason. Each can be left out. The approval names exactly the list that was shown (a token of the
moves): when the library changed meanwhile nothing moves and the page shows the new list.

What the plan does (`FolderPlanner`, from what the catalogue knows; no file is read):

- File names stay. A folder keeps its name, unless that says nothing alone: `Green Lantern/Annuals` becomes `Green Lantern - Annuals`.
- A series that meets one of the same name joins it (`De Smurfen` and `Smurfen, De` are the same name), unless both have a book of the
  same number: then it is another series or a second copy, and it stays. Series that would meet in a file name stay too.
- Books that were put into a series without moving their file (`docs/loose-books.md`) move into its folder.
- The writer of a series is the one of most of its books. An existing folder of that person is used, also as `Arleston, Christophe`. A series that
  lies in the folder of any of its writers, or in a folder marked as an author's, stays there. The structure is refused while 2 levels
  are picked as Series / part.
- A series with books in the write folder stays; move those into the library first ("Files on disk").

What moving does (`FolderArrangement`, `ArrangeFilesTask`, ahead of all background work):

- The files are renamed on their volume, never copied. Books and series keep their ids, and with them read progress, details, covers and
  lists. The mark "one series" of a folder goes with it; a series that was one only by its depth gets that mark in its new place. A cover or a note beside the books goes along, unless the series joins another. Hidden
  files, links and Synology's `@eaDir` stay, and so does a folder that still holds something.
- The writer an author folder gave is stored with the book when the book leaves that folder.
- The books of a series go together or not at all: when one cannot be moved the others go back, and the page shows why.
- Every series is noted (`folder_arrangement_series`) before its first file moves. A killed server finishes that series before the next scan
  compares files. The series after it stay; the page says so and offers them again.

**Undo** moves everything a run moved back, as far as the files are still there. Only the newest run that moved something can be undone; the
page keeps the last 10. A series that joined another gets its folder back as a new series: its books are the same, details typed for the old series
are lost.

**New series** (uploads, imports, copies from other servers) get their folder where the structure wants it. For `AUTHOR_SERIES` the file has to
name its writer (ComicInfo); without one it lies directly in the library, and "Arrange files" offers the move once a catalogue found the
writer. A new book of a known series goes to that series, wherever it lies.

## Browsing by folder

A library with folders inside folders has a "Folders" button on its page. It shows the folders to open and the series directly in
the current one. The folder is part of the address (`?folder=`). Filters and the order hold inside a folder.

## API

`GET libraries/{id}/series-folders`, the search condition `folder`, `admin/libraries/{id}/folder-rules` and `admin/libraries/{id}/arrangement`: see "Folder structure" in
[stripwolf-api.md](stripwolf-api.md). The Komga API has none of it: it shows the resulting series, titles and writers.
