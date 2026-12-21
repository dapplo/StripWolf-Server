namespace StripWolf.Server.Application.Identification;

/// <summary>
/// Identification files (docs/identification-file.md): an admin downloads what this server's barcode search and OCR found per book
/// file (with the catalogue answers for the codes), and uploads such a file to a server set up afresh, which then takes the results
/// over for every book whose file has the same hash instead of reading the file again: hours of barcode and OCR work saved.
/// <para>
/// The uploaded records are kept (<c>known_identification</c>): books scanned later take them over too. A library takes a result
/// over only where its own search would run (library options <c>importBarcodeIsbn</c>, <c>importOcrIsbn</c>), and never over a
/// result of its own search; it does so right after the upload and before each run of its barcode search and OCR
/// (<see cref="ApplyAsync"/>). A result of an older reader version is taken over like one the server found itself: the search
/// reads such a book again where a newer reader would (the OCR from the kept page lines, without reading the file).
/// </para>
/// </summary>
public sealed class KnownIdentificationService(
    IKnownIdentificationRepository known,
    ILibraryRepository libraries,
    TaskQueue queue,
    TimeProvider clock,
    ILogger<KnownIdentificationService> logger)
{
    /// <summary>The largest upload (compressed)</summary>
    public const long MaxUploadBytes = 1024L * 1024 * 1024;

    /// <summary>The most book files one upload stores (far above a large collection; a made-up file must not fill the disk)</summary>
    public const int MaxRecords = 2_000_000;

    /// <summary>Book files read, stored and taken over per database round</summary>
    private const int Batch = 500;

    /// <summary>
    /// Writes the identification file of this server to <paramref name="destination"/>: every book file's results (by hash) and the
    /// catalogue answers; the number of book files written
    /// </summary>
    public async Task<int> ExportAsync(Stream destination, CancellationToken cancellationToken)
    {
        var files = 0;
        await using (var gzip = await IdentificationFile.StartAsync(destination, clock.GetUtcNow().UtcDateTime, cancellationToken))
        {
            string? after = null;
            while (true)
            {
                var chunk = await known.ListOwnAsync(after, Batch, cancellationToken);
                foreach (var file in chunk)
                {
                    await IdentificationFile.WriteAsync(gzip, file, cancellationToken);
                }
                files += chunk.Count;
                if (chunk.Count < Batch)
                {
                    break;
                }
                after = chunk[^1].FileHash;
            }
            (string, string)? afterLookup = null;
            while (true)
            {
                var chunk = await known.ListLookupsAsync(afterLookup, Batch, cancellationToken);
                foreach (var lookup in chunk)
                {
                    await IdentificationFile.WriteAsync(gzip, lookup, cancellationToken);
                }
                if (chunk.Count < Batch)
                {
                    break;
                }
                afterLookup = (chunk[^1].Code, chunk[^1].Source);
            }
        }
        logger.LogInformation("Wrote the identification file: {Files} book files", files);
        return files;
    }

    /// <summary>
    /// Reads an identification file: stores its book files' results and its catalogue answers, then lets the books of every library
    /// take them over. Throws <see cref="InvalidDataException"/> when it is no identification file this server reads.
    /// </summary>
    public async Task<KnownImport> ImportAsync(Stream source, CancellationToken cancellationToken)
    {
        int files = 0, lookups = 0, skipped = 0;
        var records = new List<KnownRecord>(Batch);
        var answers = new List<KnownLookup>(Batch);
        await foreach (var entry in IdentificationFile.ReadAsync(source, cancellationToken))
        {
            if (entry.Book is { } book)
            {
                if (files >= MaxRecords)
                {
                    throw new InvalidDataException($"The file holds more than {MaxRecords:N0} book files");
                }
                records.Add(new KnownRecord(book.FileHash, book.Barcode is not null, book.Ocr is not null, IdentificationFile.Pack(book)));
                files++;
                if (records.Count == Batch)
                {
                    await known.StoreAsync(records, cancellationToken);
                    records.Clear();
                }
            }
            else if (entry.Lookup is { } lookup)
            {
                answers.Add(lookup);
                if (answers.Count == Batch)
                {
                    lookups += await known.StoreLookupsAsync(answers, cancellationToken);
                    answers.Clear();
                }
            }
            else
            {
                skipped++;
            }
        }
        if (records.Count > 0)
        {
            await known.StoreAsync(records, cancellationToken);
        }
        if (answers.Count > 0)
        {
            lookups += await known.StoreLookupsAsync(answers, cancellationToken);
        }
        logger.LogInformation("Read an identification file: {Files} book files, {Lookups} new catalogue answers, {Skipped} lines skipped", files, lookups, skipped);
        var books = 0;
        foreach (var library in await libraries.ListAsync(LibraryAccess.All, cancellationToken))
        {
            books += await ApplyAsync(library, cancellationToken);
        }
        return new KnownImport(files, lookups, skipped, books);
    }

    /// <summary>
    /// Lets the books of a library take over the stored results of their files (where its searches would run and it has none of its
    /// own); the number of books that took results over. Queues the catalogue lookup of the codes taken over and the OCR of the books
    /// whose barcode search is done now.
    /// </summary>
    public async Task<int> ApplyAsync(Library library, CancellationToken cancellationToken)
    {
        if (library.Unavailable || !(library.ImportBarcodeIsbn || library.ImportOcrIsbn))
        {
            return 0;
        }
        int books = 0, isbns = 0, barcodes = 0;
        string? after = null;
        while (true)
        {
            var matches = await known.ListMatchesAsync(library.Id, library.ImportBarcodeIsbn, library.ImportOcrIsbn, after, Batch, cancellationToken);
            if (matches.Count == 0)
            {
                break;
            }
            var results = new List<KnownApply>(matches.Count);
            foreach (var match in matches)
            {
                if (IdentificationFile.Unpack(match.Record) is not { } record)
                {
                    continue;
                }
                var barcode = match.Barcode ? record.Barcode : null;
                var ocr = match.Ocr ? record.Ocr : null;
                if (barcode is null && ocr is null)
                {
                    continue;
                }
                var isbn = barcode is { Result: BarcodeResults.Found, Code: { Length: >= 13 } code } && Isbn.IsIsbn13(code[..13]) ? code[..13] : null;
                results.Add(new KnownApply(match.BookId, match.FileSize, match.FileLastModified, barcode, isbn, ocr));
                if (barcode is not null)
                {
                    barcodes++;
                }
            }
            isbns += await known.ApplyAsync(results, cancellationToken);
            books += results.Count;
            after = matches[^1].BookId;
        }
        if (books == 0)
        {
            return 0;
        }
        logger.LogInformation("{Books} books of library {Library} took over the results of an identification file: {Isbns} ISBNs", books, library.Name, isbns);
        if (barcodes > 0 && library.ImportOcrIsbn)
        {
            // the books whose barcode search is done now are the OCR's (it reads only books searched for a barcode)
            queue.Enqueue(new ReadIsbnTextTask(library.Id));
        }
        if (library.LookupIsbnMetadata)
        {
            // the ISBNs and UPCs taken over are looked up (mostly from the catalogue answers of the file)
            queue.Enqueue(new LookupIsbnTask(library.Id));
        }
        return books;
    }

    /// <summary>What the stored records hold</summary>
    public Task<KnownIdentificationCounts> CountAsync(CancellationToken cancellationToken) => known.CountAsync(cancellationToken);

    /// <summary>Removes every stored record (results taken over stay with their books)</summary>
    public Task ClearAsync(CancellationToken cancellationToken) => known.ClearAsync(cancellationToken);

    /// <summary>Forgets the stored record of the book's file: someone asked to read the book again</summary>
    public Task ForgetAsync(string bookId, CancellationToken cancellationToken) => known.ForgetAsync(bookId, cancellationToken);
}

/// <summary>What an upload of an identification file did</summary>
/// <param name="Files">Book files stored</param>
/// <param name="Lookups">Catalogue answers added to the cache (new or newer than the ones it had)</param>
/// <param name="Skipped">Lines that were not valid</param>
/// <param name="Books">Books that took results over at once (more follow as books are scanned)</param>
public sealed record KnownImport(int Files, int Lookups, int Skipped, int Books);
