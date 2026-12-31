# Folder structure of a library

Every folder with books directly in it is a series, at any depth, as in Komga. This page is about the folders around those: a
library sorted by author, by publisher or by franchise, and series split over several folders. An admin says what such a folder
stands for ("Folder structure" in the "More" menu of a library's card, `/admin/libraries/{id}/folders`). Nothing on disk changes.

## What a folder can be

| Kind | API | Meaning |
|---|---|---|
| Group of series | `GROUP` | Any way to sort. Each folder inside it with books is its own series. What every folder is unless said otherwise |
| Author | `AUTHOR` | A group named after a person. That person is the writer of the books below it that have none |
| One series | `SERIES` | The books in it and in every folder below it are one series (`Green Lantern/v2` with `001-050` and `051-100`) |

One choice holds for the folders directly in the library folder; a mark on a folder, at any depth, wins over it. An unmarked folder
deeper down is a group. Of several `SERIES` folders inside each other the outermost counts, of several `AUTHOR` folders the nearest.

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

## Browsing by folder

A library with folders inside folders has a "Folders" button on its page. It shows the folders to open and the series directly in
the current one. The folder is part of the address (`?folder=`). Filters and the order hold inside a folder.

## API

`GET libraries/{id}/series-folders`, the search condition `folder` and `admin/libraries/{id}/folder-rules`: see "Folder structure" in
[stripwolf-api.md](stripwolf-api.md). The Komga API has none of it: it shows the resulting series, titles and writers.
