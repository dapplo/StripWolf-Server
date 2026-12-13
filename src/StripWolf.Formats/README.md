# Dapplo.StripWolf.Formats

The comic file formats of [StripWolf Server](https://github.com/dapplo/StripWolf-Server) and the
[StripWolf](https://github.com/dapplo/StripWolf) app, in one place so both read the same files the same way. Pure .NET without
dependencies, Native AOT and trimming safe. Every parser treats its input as untrusted: no DTDs, bounded sizes and counts.

- `StripWolf.Formats.Metadata`: ComicInfo.xml (`ComicInfo`, `ComicInfoParser`, `ComicInfoWriter`, page types in
  `ComicInfoPages`) and ACBF (`AcbfParser`, `AcbfDocument` with its ComicInfo mapping, `AcbfPages` to match pages to images,
  `AcbfRewriter`). Details: [comicinfo.md](https://github.com/dapplo/StripWolf-Server/blob/main/docs/comicinfo.md),
  [acbf.md](https://github.com/dapplo/StripWolf-Server/blob/main/docs/acbf.md).
- `StripWolf.Formats.Sorting`: `NaturalComparer` and `NaturalPathComparer`, the page order (page numbers in read progress
  depend on it, so the app and the server must sort alike).
- `StripWolf.Formats.Images`: `ImageHeaders` reads the type, width and height of JPEG, PNG, GIF, WebP, BMP and QOI images from
  their first bytes without decoding them; `PageMediaTypes` maps extensions and file signatures to media types.

Versioning: semantic versioning of the public API; a change in what the parsers return for the same file is at least a minor
version.
