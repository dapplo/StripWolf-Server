# Test fixtures

Small archives that cannot be created by the tests (there is no RAR writer, and SharpCompress cannot write 7-Zip).

| File | Origin | License |
|---|---|---|
| `comic.cbr`, `comic_solid.cbr` (RAR 5), `comic.cb7`, `comic_solid.cb7` | StripWolf `StripWolf.Core.Tests/TestData` (made by its `generate_fixtures.py`) | GPL-3.0, same owner |
| `rar4.rar`, `rar4-encrypted.rar`, `7zip-encrypted.7z` | Komga `komga/src/test/resources/archives` | MIT, Copyright (c) 2019 Gauthier Roebroeck |

The StripWolf archives contain, in scrambled physical order: `page10.jpg` (300×450), `Thumbs.db`, `ComicInfo.xml`, `page2.png`
(300×450), `page1.jpg` (300×450), `page3-4.jpg` (600×450), `notes.txt` and `__MACOSX/._page1.jpg`.
