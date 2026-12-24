# Dapplo.StripWolf.Catalogues

The online book catalogues of [StripWolf Server](https://github.com/dapplo/StripWolf-Server), shared with the
[StripWolf](https://github.com/dapplo/StripWolf) app: what is known about a comic, by its ISBN or by the UPC of a US issue. Native AOT
and trimming safe, works on Android and iOS (plain .NET, no other library).

```csharp
using StripWolf.Catalogues;
using StripWolf.Formats.Catalogues;

using var transport = new CatalogueTransport();
var catalogues = new CatalogueClient(transport, settings /* ICatalogueSettings */, new CatalogueProduct("MyReader", "1.0", "https://example.org"), TimeProvider.System);

var records = new List<BookRecord>();
foreach (var source in catalogues.SourcesFor("9783958392441"))     // by the ISBN's country: the DNB first for a German one
{
    var answer = await catalogues.LookupAsync(source, "9783958392441", cancellationToken);
    if (answer.Record is { } record)
    {
        records.Add(record);
    }
    if (BookRecordMerge.IsComplete(records))
    {
        break;
    }
}
var book = BookRecordMerge.Merge(records);                         // title, series, number, authors, publisher, date, summary, language
```

- German ISBNs ask the Deutsche Nationalbibliothek, French ones the Bibliothèque nationale de France, Dutch and Flemish ones the
  KB, English ones the Library of Congress; then Open Library and Google Books. The UPC of a single issue (`IssueCodes`) asks Metron.
- The volumes of a series and their issues, to know which numbers exist: `SearchVolumesAsync` and `IssuesAsync` for Metron and the Grand
  Comics Database (`GCD`; comics.org), which needs no account for a few requests an hour. Its data is CC BY-SA 4.0: name it where you show it.
- No keys inside: Google Books and Metron use the key or account the user entered (`ICatalogueSettings`); without an account Metron
  is never asked.
- One request at a time per catalogue, paced; a catalogue that asks to slow down is left alone until it may be asked again.
- Only the code (or, for a search, the words) is sent. Answers are untrusted: bounded, no DTDs, no redirects to another host.
- What each catalogue answers and how it is read: [isbn-lookup.md](https://github.com/dapplo/StripWolf-Server/blob/main/docs/isbn-lookup.md).
