# Helpers: another computer searches for barcodes and ISBNs

A NAS is slow at two things: finding the barcode on a cover and reading an imprint page as text ([ocr.md](ocr.md)). A **helper** is
another computer in the same network, a desktop PC for example, that takes books off the server's hands: it searches them and sends
back what it found. It runs the same program as the server, whenever its owner likes. When it stops, the server goes on alone.

## Setting one up

1. Download StripWolf Server for that computer from the [releases](https://github.com/dapplo/StripWolf-Server/releases), in the
   version the server runs, unpack it and start it (on Windows double-click `StripWolf.Server.exe`).
2. Open <http://localhost:25600> in the browser **of that computer** and choose **Help another server** instead of **Set up a new
   server**.
3. Enter
   - the **address** of the server (`http://nas:25600`),
   - a **code**: an admin makes one on the server's page **Helpers** (good for 15 minutes and one computer),
   - per library, **the same folder on this computer**, such as `\\nas\comics` for the server's `/comics`. An empty field means that
     it is not there: the pages are then read through the server. The server names a few files of each folder, so a folder that has
     none of them (or has them with another size or time, which the searches would not read either) is refused at once.

That is all: no administrator account and no libraries on this computer. The program remembers the choice, so from then on it starts as
a helper by itself. Closing its window (or Ctrl+C) stops it: books it has not finished go back to the server.

The page on the helper's computer shows what it does: books searched, codes found, books a minute, and the last books with the code
found in each. It is live:

- **Still to do**: the books left in each library, in the order they are searched, and roughly how long they take at the present speed.
  The server counts them; the ones a helper has at hand are included.
- **Right now**: every search with its book, its library, and what it does: wait for pages, look for a barcode or read text.
- **Pages read a minute**: the MB of the last half hour, a column a minute. Unlike the books a minute it hardly depends on how large the comics are.

**Pages read** says whether the pages came from the folders or through the server; with the right folders
that is only a book of which the server keeps a converted copy this computer cannot reach. **Where the time goes** says what the searches waited for in the last five minutes: mostly pages means that the
network or the disks set the pace (unpacking counts as reading), mostly looking for codes means that this computer does. There the
folders and the speed (one book at a time, half the processors, or all but one) are changed too. **Pause** hands the books back until **Resume** or the
next start. **Stop helping this server** ends it for good: the server forgets the computer, and the program asks again what it should
be.

The choice is offered only by a standalone program (not in Docker) that has no user yet, to a browser on the same computer. An
installation that has a server already can still help another one: start a second copy unpacked in a folder of its own, with
`--urls http://localhost:25601`.

The page **Helpers** shows every helper: whether it is searching, how many books a minute it does, what it found, and **Remove**,
which locks it out at once.

### Without a browser

For a computer without a screen, `./StripWolf.Server helper` does the same in a terminal: it asks its questions there, or takes the
answers as options, and shows a line a minute. It uses the settings of the page when there are any.

| Option | |
|---|---|
| `--server <address>`, `--code <code>` | Pair without being asked, for a computer without a screen |
| `--name <name>` | How the server lists it (default: the computer's name) |
| `--map <server>=<here>` | A folder of the server and where it is here, `/comics=\\nas\comics`; once per folder. One above several libraries' covers them all. Nothing after the `=`: not on this computer |
| `--speed QUIET\|BALANCED\|FAST` | One book at a time, half the processors (default), or all but one; fewer with little memory |
| `--data <folder>` | Where it keeps its settings (default: `data/helper` next to the program) |
| `--setup` | Ask for everything again, for example after a folder moved |
| `--verbose` | Write more |

### Starting it by itself

On Windows put a shortcut to `StripWolf.Server.exe` in the folder that `shell:startup` opens (Win+R). While it has books to search,
Windows does not go to sleep; with nothing to do it may. On Linux a systemd user service with
`ExecStart=/opt/stripwolf/StripWolf.Server helper` does it.

## Who does what

- The helper and the server take from **one list** of waiting books, so no book is searched twice. The helper gets a few at a time
  and always has some waiting.
- **One book, one go**: the helper searches a book for its barcode and, when that finds nothing, reads its text right away. Every
  page is read once for both, so the file travels over the network once and only the pages that are looked at.
- The server stays the only one that knows the catalogue. It checks and stores a helper's result exactly like its own: what was
  edited or locked wins, the lookup in the catalogues follows.
- A helper that says nothing for three minutes is gone; its books go to whoever is next. A server that restarts simply hands the
  unfinished ones out again. A helper that loses its server finishes what it has and keeps trying.
- "Read again" on a book's page is done by the server, at once.

By default server and helper search **side by side**. With the setting **"Leave the barcode and OCR search to helpers"**
(`StripWolf:HelpersReplaceServer`, Settings > Scanning) the server's own search rests while a helper has books, so a NAS stays cool.
It goes on by itself when the last helper stops.

Helpers get no books while an admin paused the background work, while a scan, an analysis or a conversion runs, and one book at a
time while someone reads, because the disks are shared. The helper's page says when the background work is paused, and when the server converts books first. A server that paused itself because it is **too hot** still hands out books:
its processor has next to nothing to do with it.

Pages that go through the server cost it more than files read from a share: it looks for them in the comic itself. A comic a helper reads
this way stays open on the server until its result is there (32 at most), so the pages are looked for once.

### Several helpers

Any number may be paired. One fast computer usually is enough: every helper reads from the same disks through the same network, so a
second one soon waits for data instead of computing.

### Files

On a network share every small read is a trip to the server and back. Archives are therefore read in pieces that grow from 16 KB to
1 MB while the reading goes on in one place, and start small again after a jump (`ReadAheadFile` in `StripWolf.Archives`).

When the searches still wait for pages most of the time although the disks of the server have little to do, it may answer the reads of
one computer one after the other. On a Synology NAS try **Enable asynchronous read** (Control Panel > File Services > SMB > Advanced
Settings).

A helper reads a file from its own folder only when size and modification time are those the server knows (two seconds apart at
most, as some shares store coarser times); anything else it reads through the server, page by page. It only reads: a share without
write access is enough. Solid RAR and 7z archives can only be read from the start; when the server has made a CBZ of one, the helper
takes that, else it reads the file from the folder. Without the folder such a book is left to the server, since every page would cost
the server as much as the whole search.

## Versions

The server stores a helper's results as its own, so both must find codes in the same way. They compare five numbers: the version of
the barcode reader, three of the text rules (which pages and codes count, how lines are read, what a page of text is) and the one of
their conversation. All five must be the same. The versions of the programs do not matter: most updates change none of the five.

When one differs, the helper gets no books and asks again every ten minutes. Both sides say so and **which of the two is the older
one and needs the update** (`HelperVersions.Fits`; when each is older in something, the helper). A helper
does not update itself: when it says that the versions differ, unpack the server's version over it (its settings are in `data`).

## Security

- The code works once, for 15 minutes, and wrong ones are limited like failed sign-ins. Only an admin who is signed in can make one,
  not someone with an API key.
- The helper gets a **key of its own**, which the server stores only as a hash. It opens the helper endpoints and nothing else: no
  catalogue, no covers, no files. A helper reads only the pages of the books it has at the moment.
- The key is in `helper.json` in the helper's data folder, readable by its user only. **Remove** on the page Helpers makes it
  worthless.
- The server names the files, so the helper accepts only names inside the folders it was given.
- Like everything between a browser and the server, this is plain HTTP unless the server has HTTPS
  ([install.md](install.md#https)): keep it in the home network or a VPN.
- The helper's page needs no sign-in, so it answers **only the computer it runs on**: by default it listens on `localhost` alone, and
  whatever address is configured, a request from another computer, through a proxy or to another name gets a 403. Otherwise someone in
  the network could send the helper to a server of theirs. Started with `helper` in a terminal it listens on no port.
- A new server can be made a helper only the same way: on its own computer, and only until it has its first user.

## How it works

The choice is an empty file, `start-as-helper` in `data/helper` (`HelperChoice`). `Program` looks for it at every start, and starts the
helper with its page (`HelperPageHost`) instead of the server; choosing and taking back restart it inside the process. A helper opens
no database (`src/StripWolf.Server/HelperMode`). The helper itself, and the searches both sides use (`BarcodeSearch`, `TextSearch`,
over `ISearchPages`), are in `src/StripWolf.Helpers`, the package `Dapplo.StripWolf.Helpers` that the StripWolf desktop app can use
too ([packages.md](packages.md)), so they cannot drift apart. A program brings along what the package does not have
(`IHelperProgram`; here `ServerHelperProgram`): decoding images, opening comics, the barcode reader and the text recognition.

| Server | Helper |
|---|---|
| `SharedSearches`: the waiting books per library and search, taken by the server's own search and by helpers | `HelperWorker`: the conversation, the books at hand, as many searches side by side as `--speed` gives |
| `HelperDesk`: lends books, takes results and books back | `HelperSearch`, `HelperPages`: one book, each page read once |
| `HelperPresence`: whether the server's own search rests | `HelperFolderMap`: the server's path to a file here |
| `HelperPairing`: the code | `HelperRunner`: the state behind the page (`HelperPageService`); `HelperSetup`: the questions in a terminal; `HelperSettings`: what it remembers (`HelperSettingsFile`) |

The endpoints are those of [stripwolf-api.md](stripwolf-api.md#helpers). A helper repeats one request, `POST helper/work`: "here are
results, these books I still have, I want so many more". A book that the helper no longer names is free again, so a lost answer costs
nothing.
