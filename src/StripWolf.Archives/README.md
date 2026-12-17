# Dapplo.StripWolf.Archives

The comic archive readers of [StripWolf Server](https://github.com/dapplo/StripWolf-Server), shared with the
[StripWolf](https://github.com/dapplo/StripWolf) app so both open the same files. Native AOT and trimming safe.

```csharp
using StripWolf.Archives;
using StripWolf.Formats.Archives;

using var archive = ComicArchive.Open(path);          // the format from the content, not the extension (or Open(stream))
foreach (var entry in archive.Entries) { ... }        // archive order, folders left out
using var page = archive.OpenEntry(entry);            // one entry (slow in a solid archive)
archive.ReadEntries(e => wanted(e), (e, s) => ...);   // many entries in one pass (fast in a solid archive)
```

- ZIP (CBZ, and EPUB as the ZIP it is) through `System.IO.Compression`; RAR 4 and 5 (CBR), 7-Zip (CB7) and TAR (CBT) through
  [SharpCompress](https://github.com/adamhathcock/sharpcompress).
- Bounded by `ArchiveLimits` (entry count, entry size while reading whatever the header claims, name length).
- Damaged files are read as far as they go: in a non-solid archive an entry that cannot be decompressed fails only when it is read
  (`FailedEntryStream`); a RAR cut off at the end keeps its complete entries and says why in `IComicArchive.Incomplete`; RAR 2.x
  archives with a comment in the main header open (SharpCompress checks that header's CRC differently from unrar);
  decompressor crashes inside SharpCompress become `ArchiveException`s with the reason.
- `ArchiveQuality.Measure` measures an archive for `CopyQuality` (Dapplo.StripWolf.Formats): the page images by name, their sizes
  from the image headers (only the start of each page is read, nothing is decoded), in one pass.
- `CbzPanelWriter.Write` writes panels (and page types into an existing ComicInfo.xml) into a copy of a CBZ: the ACBF document a
  reader uses gets the new frames of the given pages and keeps everything else, a CBZ without one gets `book.acbf`; every other
  entry is copied unchanged. The server's "Save panels into the file" and the app's saved panel fixes use it.
- Every failure is an `ArchiveException` (`ArchiveEncryptedException`, `ArchiveMultiVolumeException`,
  `ArchiveLimitExceededException`), apart from `InvalidDataException` for a damaged ZIP.

The types a caller works with (`IComicArchive`, `ComicArchiveEntry`, `ArchiveLimits`, the exceptions) are in
[Dapplo.StripWolf.Formats](https://www.nuget.org/packages/Dapplo.StripWolf.Formats), namespace `StripWolf.Formats.Archives`.
