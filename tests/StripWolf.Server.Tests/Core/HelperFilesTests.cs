using System.IO.Compression;
using Microsoft.Extensions.Logging.Abstractions;
using StripWolf.Server.Application.Helpers;
using StripWolf.Server.Domain.Formats;

namespace StripWolf.Server.Tests.Core;

public sealed class HelperFilesTests : IDisposable
{
    private readonly TempFolder _folder = new();
    private readonly ArchiveCache _archives = new(new StripWolf.Server.Files.ComicFiles(), new StripWolfOptions { OpenArchives = 1 }, NullLogger<ArchiveCache>.Instance);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _archives.Dispose();
        _folder.Dispose();
    }

    private string Book(int number)
    {
        var path = Path.Combine(_folder.Path, number + ".cbz");
        if (!File.Exists(path))
        {
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            zip.CreateEntry("1.jpg");
        }
        return path;
    }

    private async Task ReadAsync(string path) => (await _archives.AcquireAsync(path, 1, default, BookFormat.Cbz, Ct)).Dispose();

    [Fact]
    public async Task Archives_stay_open_until_their_book_is_done_but_not_too_many()
    {
        var files = new HelperFiles(_archives);
        for (var book = 0; book <= HelperFiles.Most; book++)
        {
            // the first one is read all the time
            files.Use("0", Book(0));
            await ReadAsync(Book(0));
            files.Use(book.ToString(), Book(book));
            await ReadAsync(Book(book));
        }
        Assert.Equal(HelperFiles.Most, _archives.Count);
        Assert.True(_archives.Contains(Book(0)));
        Assert.False(_archives.Contains(Book(1)));

        for (var book = 0; book <= HelperFiles.Most; book++)
        {
            files.Done(book.ToString());
        }
        Assert.Equal(0, _archives.Count);
    }

    [Fact]
    public async Task A_book_someone_reads_stays_open()
    {
        var files = new HelperFiles(_archives);
        await ReadAsync(Book(0));
        files.Use("0", Book(0));
        files.Done("0");
        Assert.True(_archives.Contains(Book(0)));
    }
}
