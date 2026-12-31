# User guide: reading comics in the browser

This guide is for everyone who **reads** comics on a StripWolf Server: finding a comic, reading it, and picking up where you
left off. It needs no technical knowledge. If you run the server, start with [Installation](install.md) and
[Features](features.md); [For the person who runs the server](#for-the-person-who-runs-the-server) at the end says where to find
what.

What you see depends on your account. An admin decides which libraries you may use and whether you may download or upload, so
a button named here can be missing for you. [Why is this button missing?](#why-is-this-button-missing) lists the reasons.

**Contents**

- [Sign in](#sign-in): [with a password](#with-a-password) · [with a setup link](#with-a-setup-link) ·
  [with a code from another device](#with-a-code-from-another-device) · [like an app](#open-it-like-an-app)
- [Find something to read](#find-something-to-read): [the home page](#the-home-page) · [libraries](#libraries) ·
  [search](#search) · [Find books](#find-books) · [collections, read lists and shelves](#collections-read-lists-and-shelves)
- [A series and a book](#a-series-and-a-book): [the series page](#the-series-page) · [the book page](#the-book-page) ·
  [read and unread](#read-and-unread) · [downloads](#download-a-book) ·
  [without a connection](#read-without-a-connection)
- [Read](#read): [turn pages](#turn-pages) · [zoom](#zoom) ·
  [one page, two pages or scrolling](#one-page-two-pages-or-scrolling) · [manga](#manga-and-other-reading-directions) ·
  [panel by panel](#panel-by-panel) · [bookmarks](#bookmarks) · [the next book](#the-next-book) · [all keys](#all-keys)
- [Your account](#your-account): [settings](#settings) · [the StripWolf app](#connect-the-stripwolf-app) ·
  [passwords](#passwords-and-signing-out)
- [Add comics](#add-comics)
- [Questions and problems](#questions-and-problems)

## Sign in

Open the address you got from the person who runs the server, for example `https://comics.example.org` or `http://nas:25600`, in
any current browser: on a computer, a tablet or a phone.

### With a password

Enter your email address and password and press **Sign in**. The browser remembers you for 30 days unless the admin chose another
time.

### With a setup link

If you got a **setup link** (or its QR code), open it, choose a password of at least 8 characters and press **Save password and
sign in**. The link works once and only for a few days; ask for a new one when it has expired.

### With a code from another device

On a tablet or a TV, typing a password is a nuisance. Use a device where you are signed in already:

1. There, open **Account** and find **Sign in on another device**. Press **Show QR code**.
2. On the new device, scan the code with its camera and open the link. Without a camera, choose **Sign in with a code from another
   device** on the sign-in page and type the short code (like `RM2T-2694`).

A code works once and for a few minutes.

### Open it like an app

In the browser's menu, choose **Add to Home Screen** (iPhone and iPad: under Share) or **Install**. StripWolf then has its own
icon and opens without the browser's bars. Some browsers offer this only for `https://` addresses.
[Comics on this device](#read-without-a-connection) open there without a connection, too.

StripWolf on a phone:

<img src="images/guide-phone-home.png" alt="The home page on a phone" width="260"> <img src="images/guide-phone-reader.png" alt="The reader on a phone" width="260">

## Find something to read

The menu on the left leads everywhere. On a phone it opens with the ☰ button.

### The home page

![The home page with the rows Keep reading and Up next](images/guide-home.png)

| Row | Shows |
|---|---|
| **Keep reading** | books you have started; a click goes on reading at your page |
| **Up next** | the next unread book of each series you are reading |
| **Want to read** | the books and series you marked with the star |
| **Recently added books**, **Recently added series**, **Recently updated series** | what is new, newest first |

A row is left out while it has nothing to show. Scroll a row with its arrows, or swipe.

- **Customize** hides rows and changes their order.
- **Mark new as seen** empties the recent rows. From then on they show only what arrives later, on all your devices. **Undo**
  right after takes it back.
- The **library button** (with more than one library) limits the whole home page to the libraries you tick.

### Want to read

The star on the page of a book or a series puts it on your own **Want to read** list. **Select** in a list marks many at once.
You find the list on the home page and in the menu. A book leaves it when you have read it, a series when you have read all its
books; a new book in that series brings it back. The × on a cover in the list takes it off at once.

Read lists are something else: an admin puts them together for everyone, in the order to read them.

### Set a series aside

Do you not want to go on with a series now? The × on its cover under **Keep reading** or **Up next** sets the series aside, and
so does **⋯ > Set series aside** on the page of the series. Your place in it stays. The series comes back when you read in it
again, or with **⋯ > Take the series up again**.

### Reading history

**Reading history** in the menu shows what you read, day by day, with the time and the pages. Only you see it. The × removes an
entry, and **Clear history** removes all of them; what you have read and where you stopped stays. Books you mark as read by hand
are not in it.

### Libraries

**All libraries** shows every series, and each library in the menu shows its own. The number on a cover is the count of unread
books.

![All series as covers with the filters open and the letters A to Z above them](images/guide-library.png)

- **Sort** by title, date added, date updated, release date or number of books. The arrow button turns the order around.
- **Filters** narrow the list by read status, genre, tag, publisher, language, age rating and label.
- The **letters** show only the series that start with that letter.
- **Folders** opens a library folder by folder, for example by author. The button is there when the library has such folders.

The address of the page holds your filters, so you can bookmark a list.

### Search

Type at least two characters into the box at the top. It searches series, books, collections and read lists, and finds books by
the people who made them and by their ISBN too. The first hits appear while you type; Enter shows them all. The list beside the
box limits the search to one library or shelf.

### Find books

**Find books** in the menu answers more exact questions: every unread book by one writer, or everything added in the last 30
days. All the filters you fill in must match. The address of the page keeps the search, so you can bookmark or share it.
**Expert filters** adds technical ones such as file format, ISBN and page size. The whole list: [Book search](book-search.md).

### Collections, read lists and shelves

| | What it is |
|---|---|
| **Collection** | series that belong together, such as all series of one universe |
| **Read list** | single books in a fixed order across series, such as a crossover. **Read** on its page takes you through it book by book |
| **Shelf** | series picked by their labels, genres or tags, such as "Bedtime" |

Admins make and change them.

## A series and a book

### The series page

![A series page with cover, details and its books](images/guide-series.png)

**Read** or **Continue** opens the next book to read in this series. Below the details are all its books, as covers or as a
list. A name under Writer or Penciller leads to everything that person worked on, a publisher to all of its books.

### The book page

![A book page with the cover as a standing 3D book and one row of actions: Continue, icons for mark as read, keep offline and download, and the More menu](images/guide-book.png)

- **Read** starts the book, **Continue** goes on at your page.
- The icons beside it: mark as read, keep offline, download, and for admins edit. Rest the mouse on one to see its name.
- **⋯** (More) at the end of the row holds everything else, such as **Read from start** and **Mark as unread**. On a phone it holds
  the download too. The page of a series has the same row.
- Click the cover to see it full size. **Turn over** shows the back cover.
- **Previous book** and **Next book** move through the series.
- **Details** at the bottom holds more, when the file has it: characters, teams, places, story arc, notes.

### Compare two books

Do you have a comic twice, and wonder which scan is better? Press **Compare with…** in the **⋯** menu of the book page and pick the other one. Or
press **Select** above a list, tick two books and choose **Compare**. Both open side by side.

- The arrow keys, the slider or a swipe turn both.
- The mouse wheel, two fingers or a double click zoom both to the same place; drag to move.
- Does one scan have an extra page? Turn only that side with the small arrows below it. After that both turn together again.

Your place in either book does not change. This needs a tablet or a computer; a phone's screen is too small for it.

### Read and unread

The server remembers your page while you read. The last page marks the book as read. You can change it yourself with **Mark as
read** (the check mark) and **Mark as unread** (in the **⋯** menu, or in the row once all is read) on a book or a series. Marking as unread also forgets the page you were on.

For many at once, press **Select** above a list, or press and hold a cover on a touch screen. Tick what you want, then choose the
action. With a keyboard, Shift+click ticks everything in between.

Every user has their own progress. Nobody else's changes when you read.

### Download a book

**Download** (the arrow) on the book page saves the comic file to your device, for another reader or a trip without a connection. Some books
offer two files: the original (for example a PDF) and a **CBZ**, the format most comic readers open. The arrow saves the CBZ then,
the original is in the **⋯** menu. **Prepare CBZ download** in that menu makes a missing CBZ first, which can take a moment. Your progress in another reader is not sent back to the server.

### Read without a connection

A comic you open is stored on this device while you read it, so you can read on when the connection goes away. For a trip, press
**Keep offline** (the round icon with the arrow) on the page of a book or a series, and leave StripWolf open until everything is stored. For a series you choose
all books or only the unread ones.

![The Downloads page: the comics kept offline and those opened recently, with their size](images/guide-downloads.png)

**Downloads** in the menu lists the comics on this device, how much space they use and how far they are. There you remove them
again; they stay on the server. Comics you only opened make room by themselves when their space is used up
([Settings](#settings)), comics you chose with **Keep offline** stay.

Without a connection, open StripWolf as always, in the same browser: the home page shows the comics on this device. What you read is
sent to the server when it can be reached again. Signing out removes the comics from the device.

This needs an `https://` address. Browsers clear the storage of sites that are not used for a long time, so check the list before
a trip.

## Read

![The reader on a comic page, with the toolbar above and the page slider with small previews below](images/guide-reader.png)

Tap or click the **middle** of the page to show or hide the bars. The upper bar leads back and holds the settings; the lower one
has the slider and small previews to jump to a page. Click the page number to type one.

### Turn pages

- **Touch**: swipe, or tap the left or right third of the page.
- **Mouse**: click the left or right third, or turn the wheel.
- **Keyboard**: the arrow keys or Space.

With the direction set to Vertical, the upper and lower third turn the page instead.

### Zoom

Pinch, double tap, or hold Ctrl and turn the wheel. Drag to move around the page; a swipe that starts at its edge turns it. The
badge with the percentage brings back the whole page. This works for single and double pages; while scrolling, use the browser's
own zoom.

### One page, two pages or scrolling

![The reader's settings: reading mode, hide white borders, panel by panel, direction, fit, background, skip advertisements and page thumbnails](images/guide-reader-settings.png)

The **Settings** button in the reader's bar offers:

| Setting | Choices |
|---|---|
| **Reading mode** | **Single page**; **Double page** (two side by side, as in a printed book, good on a wide screen); **Continuous** (one long strip, made for webtoons) |
| **Direction** | **Left to right**, **Right to left** (manga), **Vertical** |
| **Fit** | the whole page on the **Screen**, or its full **Width**, **Height** or **Original** size. For small lettering on a phone, try Width |
| **Hide white borders** | leaves out the empty white edge around scanned pages, so the page is larger. The comic itself is not changed. For single and double pages |
| **Background** | **Black**, **Gray** or **White** |
| **Skip advertisements** | leaves out pages that are marked as advertisements, such as a scan group's own page |
| **Show page thumbnails** | the small previews below the slider. A green tick marks the pages that are [on this device](#read-without-a-connection) |

In double-page mode, wide pages are shown alone. **Show cover alone** decides whether the cover stands by itself, so the pages
after it pair up as printed. The mode, direction, fit and background are remembered for the series, in this browser.

![Two pages side by side](images/reader-double-page.png)

### Manga and other reading directions

Series marked as manga open from right to left by themselves: the next page is then on the left, and the arrow keys and taps
follow. If a book opens the wrong way round, change **Direction** once; the reader remembers it for the series. To always read
manga left to right, turn off **Read manga right to left** in your [account](#settings).

### Panel by panel

![Panel by panel: one panel fills the screen, the rest of the page is dark](images/guide-reader-panels.png)

On a small screen, reading one panel at a time is often easier. When a comic's panels are known, the bar has a **Panel by
panel** button (key P). Each step shows the next panel, then goes on to the next page. The button is missing for comics whose
panels nobody has marked yet. Panel by panel works with single pages.

### Bookmarks

The bookmark button (key B) opens the bookmarks. **Bookmark page** marks the page on screen, and the pencil adds a note to it. Shift+B
marks a page, or removes its mark, at once. Your bookmarks are yours alone. You find them again in the reader's list, on the page
slider, on the book's page, and for all books under **My bookmarks** in the menu.

Some comics come with bookmarks of their own, such as chapters or the stories of an album. They stand below yours, under **In this
comic**.

### The next book

After the last page the reader offers the next book of the series, or of the read list you came from. **Read next** opens it,
**Close** goes to the book's page, and a tap beside the card keeps you in the book.

### Full screen and a screen that stays on

The full-screen button (key F) hides everything but the comic, and stays on from book to book. An iPhone's browser may not offer
it; [open StripWolf like an app](#open-it-like-an-app) there instead.

While you read, the screen does not turn off until 10 minutes after the last page turn. You can change that in your
[account](#settings). It needs an `https://` address; otherwise your device's own setting counts.

### All keys

| Key | Does |
|---|---|
| ← → | previous or next page, following the reading direction |
| Space, Page Down / Shift+Space, Page Up | next / previous page |
| Home, End | first, last page |
| + − 0 | zoom in, zoom out, whole page |
| ↑ ↓ Space while zoomed | move over the page |
| F | full screen |
| M | show or hide the bars |
| D | single or double page |
| C | continuous scrolling |
| R | change the reading direction |
| W | change the fit |
| T | hide or show white borders |
| G | go to a page |
| B | bookmarks |
| Shift+B | bookmark this page, or remove the bookmark |
| P | panel by panel |
| E | edit this page (with the right "Edit panels", see [Panels](panels.md)) |
| ? or H | show these keys |
| Esc | close the reader |

## Your account

The person button at the top right opens **Account** and signs you out. The button beside it switches between the light and the
dark theme.

### Settings

| Setting | Does |
|---|---|
| **Language** | the language of StripWolf: English, German or Dutch. Your comics stay as they are |
| **Show where series and books are stored** | shows the folder or file on the server |
| **Show the book cover as a 3D book** | off: covers on book pages are flat |
| **Read manga right to left** | off: manga opens left to right |
| **Skip advertisements** | the same setting as in the reader |
| **Keep the screen on while reading** | off, 5 to 60 minutes after the last page turn, or as long as a book is open |
| **Keep opened comics on this device for reading offline** | how much space the comics you opened may use, or off. Comics you chose with **Keep offline** do not count |

These belong to **this browser**. Set them again on another device. Your reading progress is kept on the server and is the same
everywhere.

### Connect the StripWolf app

The [StripWolf app](https://github.com/dapplo/StripWolf) reads the same comics, also without a connection once they are
downloaded, and shares your progress with the browser.

1. Install the app on your phone, tablet or computer.
2. In the browser, open **Account** and find **Connect the StripWolf app**. Check that the address shown is the one the app will
   use, and press **Show QR code**.
3. Scan the code with the device's camera and confirm in the app. Without a camera, type the short code in the app.

The code works once and for a few minutes. Each connected app is listed under **API keys**, where you can take its access away,
for example when a phone is lost.

### Passwords and signing out

- **Change password** asks for the current one first.
- **Sign out everywhere** ends every browser session on all your devices. Connected apps keep working until you delete their key.
- **Lost your password?** Ask an admin for a setup link; with it you choose a new one. If you are the only admin, see
  [A lost admin password](install.md#a-lost-admin-password).

## Add comics

With the right "Upload comics" the menu has **Upload**. Drop files on the page or choose them: CBZ, CBR, CB7, CBT, PDF, EPUB or
ACBF. **Detect automatically** puts each one into the series it belongs to; you can also name the series yourself. You can keep
browsing while files upload, but leave the tab open. Details: [Uploads, replacing and
deleting](features.md#uploads-replacing-and-deleting).

## Questions and problems

### Why is this button missing?

| Missing | Reason |
|---|---|
| **Read** | your account lacks the right "Page streaming", or the file cannot be shown page by page (a text e-book, a damaged or a password-protected file) |
| **Download** | your account lacks the right "Download files" |
| **Upload** | your account lacks the right "Upload comics" |
| **Panel by panel** | the panels of this comic are not known |
| **Edit details**, **Add to collection** and the like | only admins have them |
| a whole library or series | your account may not see it |

An admin changes rights under **Users**.

### A page does not load

Press **Retry** on the page. If it happens with one comic only, tell the admin: its file may be damaged. If it happens everywhere,
check your connection to the server.

### My place in the book is wrong

The server keeps the place you read last, on any device. If another person uses your account, their reading moves your place: ask
the admin for an account for each reader.

### A new comic is not there yet

The server looks for new files by itself, usually within minutes. It then has to read each of them, which can take hours after a
large addition. An admin sees the progress under **Libraries**.

### Can I read without a connection?

Yes, the comics that are on this device: see [Read without a connection](#read-without-a-connection). The
[StripWolf app](#connect-the-stripwolf-app) can do it, too.

### "This connection is not encrypted"

The address starts with `http://`. That is fine at home. From elsewhere, use the `https://` address of the server, if it has one.

## For the person who runs the server

| I want to | Read |
|---|---|
| install, update or move the server, or reach it from outside | [Installation](install.md) |
| add a library and understand scans | [Libraries and scanning](features.md#libraries-and-scanning) |
| add family members, or give a child only hand-picked series | [Users and rights](features.md#users-rights-and-the-stripwolf-app), [Labels and shelves](features.md#labels-and-shelves) |
| fix titles, covers and authors, for many books at once too | [Editing and locks](features.md#editing-and-locks), [Selecting many](features.md#browsing-and-selecting-many) |
| have missing details filled in from online catalogues | [Book details from online catalogues](features.md#book-details-from-online-catalogues-by-isbn) |
| have new downloads sorted in | [Import folders](imports.md) |
| copy comics from a friend's server | [Syncing from other servers](features.md#syncing-from-other-servers) |
| find duplicates, missing numbers, broken files | [Duplicates](features.md#duplicates), [Missing books](missing-books.md), [Ignored files](features.md#conversions-and-ignored-files) |
| keep the server quiet and cool | [Background work](features.md#background-work) |
| be safe when a disk fails | [Backups and recovery](backup.md) |
