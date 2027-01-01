# Missing books

**Missing books** on the Series tab of a library's admin page (`/admin/libraries/{id}?tab=missing-books`, API in `stripwolf-api.md`, "Missing books") shows which numbers a series
lacks, looks for them on the known remote servers (`remote-sync.md`, `imports.md` "From a remote server") and downloads the ones an
admin picks.

## Which numbers are missing

The gaps are worked out from the stored book numbers whenever they are asked for (`GapFinder`), so they are right after every scan,
import or edit.

- **A number must be real.** It counts when it stands in the file name or ComicInfo.xml or when somebody set it. The number a
  server gives a book that has none is only its position in the series (a special `S06` listed as 27) and does not count: it would
  make false gaps.
- `7`, `007`, `7.0` and `7a` are number 7. 0, numbers between two (`7.5`) and numbers above 9999 (dates, codes) are left out.
- **Where a series begins**: at 1 when at least half of 1 to its highest number is here; otherwise at its first number when at least
  half from there on is here (a run that starts later). A folder that fits neither, such as a reading order with numbers of many
  series, is not listed, nor is a series with fewer than two numbers.
- One-shots and deleted, ignored or superseded books do not take part.

What comes after the highest number here cannot be known from the numbers. When a remote has books that go on after it (at most 5
from one to the next), they are offered as "Newer than your last one".

An admin can mark a series as **complete**, which takes all its numbers off the list, or ignore single numbers (never published, not
wanted). Both can be undone. Folder name tags such as `(c)` play no part.

## Looking for them on the remote servers

`FindMissingBooksTask` runs on the network lane, per library, after a scan, at the start, when a remote server is added and when the
hourly check finds a series that is due: never looked up, looked up more than 7 days ago (12 hours when the look-up failed), or
with a number that is missing since. It rests a second between two series and lets other work go ahead after a minute, since a
remote belongs to someone else. "Check now" looks up one series at once, ahead of the background work.

Per series the remote is searched for the title and the folder name, without articles and status tags. A remote series counts when
its name is the same apart from case, accents, punctuation and a leading or trailing article ("Rode Ridder, De"), and when its
library is not one of another language. Of its books, those count whose *file name* gives a missing or following number and
that are not here already (the same file, or the same book in another file). The page names your library the series is in, and for each
book the server and the library there it comes from. A remote that does not answer is named on the page; its
series stay due.

"Look on remote servers" on a series page does the same for a series without a gap, whose newer books the background never looks for: a
remote is only asked by itself about series that lack a number.

## On the series page

An admin sees the line "Missing books" among the details of every series whose numbers run on or that is matched to a catalogue volume
(`Components/SeriesMissing.razor`, `GET admin/missing-books/{seriesId}`): "8 missing" with the numbers (gaps, catalogue and newer
books on remote servers together), "Nothing missing" once a catalogue's list was compared, "Not checked yet", or "Complete".
"Details" opens the rest:

- the **gaps** in its numbers, or that there are none;
- per **remote server** the missing and the newer numbers it has, or that it does not answer, when they were looked at, and "Choose and retrieve", which opens the Missing books view for this
  series alone (`/admin/libraries/{id}?tab=missing-books&series=`); what was retrieved already is named apart;
- for a series matched with "Find in catalogue" (`isbn-lookup.md`): the **issues of the catalogue volume** no book is, apart from those the
  gaps name already, when the list was fetched, and issues whose cover date is still to come as "Announced". What the Grand Comics Database lists is credited
  to it (CC BY-SA 4.0) and links to its page. A series without a list has a button to find one.

It loads after the page and shows only what is stored: no remote and no catalogue is asked for it. The issues of a matched volume are
kept in `series_catalogue_list` and `series_catalogue_issue`, fetched by `FillMatchedIssuesTask` when a series is matched and again
after 7 days (30 for a list the server found by itself). European albums are in the Grand Comics Database, not in Metron. "Mark as complete" there is the
same decision as on the Missing books view and hides all of it.

## Issue lists found by themselves

With a comics.org account (`isbn-lookup.md`, "The Grand Comics Database") and the setting `FindIssueLists` (on by default),
`FindIssueListsTask` (`VolumeSearchService`, network lane) searches the Grand Comics Database for every series whose numbers run on
and that has no volume yet, by its name, language and year. At most 25 series an hour are searched, all libraries together, so most
of the 2,000 requests a day are left to people.

A volume is taken only when it is sure (`IssueLineUp.Sure`, `Covers`):

- it is named like the series (case, accents, punctuation and articles aside) and began in the year of the title, if it has one;
- it has room for the highest number here, and at least nine in ten of the numbers here are among its issues;
- several such volumes are taken for one series only when publisher and language are the same (its softcover and hardcover editions);
  then it is the one with the most issues.

Such a volume is used **for the issue list only** (`series_catalogue_match.list_only`): no detail of a book is fetched or changed. That
still takes "Find in catalogue". The series page says that the server found it; "Forget match" there drops it for
good. A series without a sure volume is searched again after 90 days or when its title changes (`series_volume_search`), after a
failure after `FailedRetryHours`. Without an account nothing is searched in the background; saving
one in the Settings starts the search at once.

## Retrieving

Nothing is downloaded by itself. "Retrieve missing" downloads the ticked books as imports from a remote (`imports.md`): into the
library's import folder, in a folder named after the series here, and then the import places them like any other file, by the
folder's own rules. The library therefore needs an import folder. The best copy of each missing number is ticked at first (CBZ before other
formats, then the larger file); newer books and further copies are not. "Select all missing" and "Select none" at the top do the same for
every series.

Each series also has its own buttons: "Select all" ticks one copy of every book listed for it, the newer ones too, "Select none" unticks
them, and "Retrieve this series" downloads the ticked books of that series only; what is ticked in other series stays ticked.

## Code

`GapFinder` (Domain), `MissingBooksService` (Application), `MissingBooksRepository` (Persistence; tables `missing_choice`,
`missing_remote_check`, `missing_remote_book`), `MissingBooksEndpoints` (StripWolfApi), `Components/LibraryViews/MissingBooksView.razor`,
`Components/SeriesMissing.razor`, `Logic/MissingPicks.cs`, `Logic/SeriesMissingView.cs` and `Logic/NumberRanges.cs` (Client).
