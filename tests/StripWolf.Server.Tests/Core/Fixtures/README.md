# Test fixtures

Small archives that cannot be created by the tests (there is no RAR writer, and SharpCompress cannot write 7-Zip), and an imprint
page with text for the OCR (the tests have no text renderer).

| File | Origin | License |
|---|---|---|
| `comic.cbr`, `comic_solid.cbr` (RAR 5), `comic.cb7`, `comic_solid.cb7` | StripWolf `StripWolf.Core.Tests/TestData` (made by its `generate_fixtures.py`) | GPL-3.0, same owner |
| `rar4.rar`, `rar4-encrypted.rar`, `7zip-encrypted.7z` | Komga `komga/src/test/resources/archives` | MIT, Copyright (c) 2019 Gauthier Roebroeck |
| `imprint.jpg` (1200×1650, an imprint page of made-up text with the ISBN 978-3-16-148410-0) | made by `make_imprint.py` (Pillow, Liberation Sans) | GPL-3.0, this project |
| `small-barcode.png` (188×100, the EAN-13 label 978-90-6969-345-3 cut from a 1517×1600 back cover scan, losslessly from its JPEG; about 1.7 px per module) | Robin's scan of "Drie Maagden 1" (2026-12-14): only the barcode and its printed numbers | barcode label, no artwork |
| `front-cover-upc.png` (155×294, the sideways UPC 0-75960-60420-2-9 with the issue add-on 00111 in the lower left corner of a US comic's front cover) and `indicia-upc.png` (270×135, the UPC 0-70985-30740-2-1 with the add-on 00421 from a US comic's indicia page 3), cut from 1024 px wide screenshots | Robin's files (2026-12-16): only the barcode box and its printed numbers | barcode labels, no artwork |
| `rar4_solid.rar` (solid RAR 4) | SharpCompress `tests/TestArchives/Archives/Rar.solid.rar` (https://github.com/adamhathcock/sharpcompress, branch `master`, fetched 2026-12-10), unchanged | MIT, Copyright (c) 2014 Adam Hathcock |

The StripWolf archives contain, in scrambled physical order: `page10.jpg` (300×450), `Thumbs.db`, `ComicInfo.xml`, `page2.png`
(300×450), `page1.jpg` (300×450), `page3-4.jpg` (600×450), `notes.txt` and `__MACOSX/._page1.jpg`.

`rar4_solid.rar` contains `тест.txt` (text), `exe/test.exe` (a small Windows executable, never extracted: it checks that the CBZ
conversion keeps no executables), `jpg/test.jpg` (the only page) and three folders. `comic_solid.cbr` is the solid RAR 5 fixture.
