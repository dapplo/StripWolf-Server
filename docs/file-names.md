# Names from file names

Many comics have no `ComicInfo.xml`, and their file names were written by different people in different styles. The scanner reads
series, number, title, publisher and year from the names (`src/StripWolf.Formats/Naming`), so such a folder still shows as one
cleanly named series in reading order. ComicInfo values always win; so do fields typed in and locked.

The parser is part of the NuGet package `Dapplo.StripWolf.Formats` ([packages.md](packages.md)), so the StripWolf app names the
comics it imports from local files the same way. A change in what it reads from a name is at least a minor package version.

## Book names: `BookNameParser`

| Step | Example |
|---|---|
| Unicode is composed (NFC), so names from macOS match | `u` + `¨` → `ü` |
| Bracket groups `(...)`, `[...]`, `{...}` are taken out. The first one with a year gives year, month and the publisher (the words before the year); all others are release or scanner tags and dropped | `(Splitter 2015-02)` → Splitter, 2015, February; `(2560-600)`, `(T_Cecc)`, `(das)` dropped; `(splitter.2013-12.das.panini)` → Splitter, 2013, December |
| Dots and underscores become spaces, except a dot between digits; dashes are unified; whitespace collapses | `die.schiffbruechigen.von.ythaq.01--terra.incognita` → `die schiffbruechigen von ythaq 01--terra incognita` |
| The number: every standalone number is a candidate. Best is one followed by `-`, `--` or `:`, then one at the end, then one followed by a word; a number word or `#` before it adds weight; on a tie the first wins. Once a number is followed by a separator, the rest is its title: a number there counts only when written with `#` (a reading-order prefix before the issue number), not after a number word. A year (1900 to 2099) is only a number after a number word; a number after an apostrophe (`'93`) is a year too | `Ythaq 12 - Die Schlüssel des Nichts` → 12; `100 Bullets 05 - ...` → 5; `Batman 1989 - 01 - ...` → 1; `Saga Vol. 2` → 2; `LTB 177 - Die Jagd auf Karte Nr. 1` → 177; `11 - House of M #01` → 1; `Showcase '93 002` → 2 |
| Series is the text before the number (without the number word), title the text after the separator | `Asterix Band 5 - Die Tour de France` → Asterix, 5, Die Tour de France |
| Number: leading zeros removed, `,` read as `.`, a letter suffix kept (`12a` sorts as 12.01) | `007` → 7, `12.5`, `3a` |
| Case: a part written all in lower case gets a capital first letter; anything else is kept as written. Spellings like `ue` are not turned into umlauts in titles (it cannot be told from `Feuer` or `Queen`) | `terra incognita` → `Terra incognita` |

The book's default title is the title, else the whole readable name (`the.long.halloween.(dc.2011)` → `The long halloween`).
A one-shot's series title is its readable name.

## Series names: `SeriesNameChooser`

The folder name is made readable the same way. When the series names read from its books spell that name, or the end or middle of
it as whole words covering at least half of it (`Comic  die.schiffbruechigen.von.ythaq` contains `die schiffbruechigen von
ythaq`), the nicest of those spellings (and the folder's, when it is the same name) is the title: most accented letters, then most
capitals, then the most frequent. Spellings are compared folded: lower case, accents removed, `ß` → `ss`, and with German rules `ä`,
`ö`, `ü` → `ae`, `oe`, `ue`. So `Die Schiffbrüchigen von Ythaq` from book 12 names the folder above.

When imports, loose books and the list of series that share a name compare two names, an article after a comma at the end counts as one
in front (`SeriesNameChooser.ArticleFirst`): `Legendariers, De` and `De Legendariërs` are the same series. Titles keep the way they are written.

A folder name that says nothing on its own (`Annuals`, `001-050`) gets the names of the folders above it in front; the server does this
(`FolderTitles`), see [folder-structure.md](folder-structure.md).

Collection status tags are dropped from the folder name first (`SeriesNameChooser.WithoutStatusTags`): `(ic)` (incomplete), `(c)`
(complete), `(i.c.)` and the spelled-out forms (`complete`, `incomplete`, `complet`, `incomplet`, `compleet`, `incompleet`,
`komplett`, `vollständig`, `unvollständig`), in round or square brackets, together with the issue range inside or next to them,
and a bracketed issue range alone: `Thorgal (ic) 1-12`, `Thorgal (ic 1-12, 15)`, `Thorgal 1-38 [c]` and `Thorgal (1-12)` are all
`Thorgal`. A range has numbers of at most three digits, so a year range such as `Batman (2016-2020)` stays, as do other bracket
groups (`(2016)`, `(Carlsen)`), which can tell two series apart. The series stays the folder: its id, its `name` (the folder name
as is, as in Komga) and its books do not change; only the title does, at the next scan, while it is unlocked and still the
scanner's own (see "When names change"). Two folders that differ only by their tag stay two series with the same title.

## Languages: `NamingRules`

A library lists the languages of its file names (`namingLanguages`, ISO 639-1). None is "fits most": all rules together.

| Language | Number words | Spelling |
|---|---|---|
| German (`de`) | Band, Bd., Heft, Nr., Teil, Folge, Album | `ae`/`oe`/`ue` match `ä`/`ö`/`ü` |
| English (`en`) | Vol., Volume, Issue, No., Book, Part, Chapter, Ch. | |
| French (`fr`) | Tome, T., Album, Vol., N°, No., Numéro, Épisode | |
| Dutch (`nl`) | Deel, Album, Nr., Vol. | |

Naming a language avoids mix-ups from the others: with English only, `Blacksad Tome 3` keeps "Blacksad Tome" as its series name.

## Order and numbers

`ScanRepository.SortBooks` (Komga's `sortBooks`) orders a series' books by number (ComicInfo's when it was imported or locked,
else the file name's) when every book has one, else by name in natural order as Komga does, so one numbered book does not jump
ahead of unnumbered ones. `number` is the position in that order; `metadata.number` and `numberSort` are the file name's number,
else the position (kept above the numbers before it), unless locked or from ComicInfo.

## When names change

The scanner stores what it read (`book.file_title`, `file_number`, `file_number_sort`, `series.file_title`). When a later scan
reads something else (the file was renamed, or the library's languages changed), the stored values are updated and the metadata
title follows while it is unlocked and still the scanner's own (the old file name or the old title read from it).
