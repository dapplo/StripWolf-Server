# Dapplo.StripWolf.Helpers

Makes a program a helper of a [StripWolf Server](https://github.com/dapplo/StripWolf-Server): a fast computer takes books off the
hands of a slow NAS, searches their pages for barcodes and printed ISBNs, and sends back what it found. The server program's own
helper mode and the [StripWolf](https://github.com/dapplo/StripWolf) desktop app both use it. AOT and trimming safe, plain .NET.

- `HelperRunner` is the whole helper behind a page or a window: pair, folders, speed, pause, stop, and `State` for a live view.
- `HelperWorker` is one run of it: the conversation with the server, the books at hand, the searches side by side.
- `HelperServerClient` talks to the server over HTTP; `HelperProtocol` is what they say.
- `BarcodeSearch` and `TextSearch` search a book; the server's own searches are the same code.

The program brings the rest along (`IHelperProgram`): decoding images, opening comic files (`ArchivePages` reads the pages of one), a barcode reader
(`Dapplo.StripWolf.Barcodes`), the text recognition when it has one (`Dapplo.StripWolf.Ocr`), and a place for the settings
(`IHelperStore`). It may also say when not to help (`MayHelpAsync`), such as while a laptop is away from home.

```csharp
using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
var server = new HelperServerClient(http, "MyReader/1.0", () => new MemoryStream());
var helper = new HelperRunner(server, program /* IHelperProgram */, store /* IHelperStore */, TimeProvider.System);
_ = helper.RunAsync(stopping);
await helper.PairAsync("http://nas:25600", "ABCD-EFGH", null, cancellationToken);
await helper.SetFoldersAsync([new HelperPlace("Comics", "/comics", @"\\nas\comics", true)], cancellationToken);
Console.WriteLine(helper.State.Phase);
```

## Versions

A server stores a helper's results as its own, so both must find codes in the same way. Every request says which versions of the
barcode reader, the text rules and the conversation the helper has (`HelperVersions`); when one differs from the server's, the helper
gets no work, and `HelperState.Fit` says which of the two needs the update. The versions of the programs themselves may differ.

How it all works: [helpers.md](https://github.com/dapplo/StripWolf-Server/blob/main/docs/helpers.md).
