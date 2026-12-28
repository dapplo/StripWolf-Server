using StripWolf.Server.Domain;
using StripWolf.Server.Persistence;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Tests.Data;

/// <summary>A controllable clock</summary>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>A fresh database in a temporary folder with all repositories and seeding helpers</summary>
public sealed class TestDatabase : IAsyncDisposable
{
    private TestDatabase(Database database, string folder, TestClock clock)
    {
        Database = database;
        Folder = folder;
        Clock = clock;
        Libraries = new LibraryRepository(database);
        Series = new SeriesRepository(database);
        Books = new BookRepository(database);
        Scan = new ScanRepository(database);
        Progress = new ReadProgressRepository(database);
        Bookmarks = new PageBookmarkRepository(database);
        Marks = new ReadingMarkRepository(database);
        History = new ReadingHistoryRepository(database);
        Users = new UserRepository(database);
        Collections = new CollectionRepository(database);
        ReadLists = new ReadListRepository(database);
        Metadata = new MetadataRepository(database);
        Referential = new ReferentialRepository(database);
        Thumbnails = new ThumbnailRepository(database);
        Sync = new SyncRepository(database);
    }

    public Database Database { get; }
    public string Folder { get; }
    public TestClock Clock { get; }
    public LibraryRepository Libraries { get; }
    public SeriesRepository Series { get; }
    public BookRepository Books { get; }
    public ScanRepository Scan { get; }
    public ReadProgressRepository Progress { get; }
    public PageBookmarkRepository Bookmarks { get; }

    public ReadingMarkRepository Marks { get; }

    public ReadingHistoryRepository History { get; }
    public UserRepository Users { get; }
    public CollectionRepository Collections { get; }
    public ReadListRepository ReadLists { get; }
    public MetadataRepository Metadata { get; }
    public ReferentialRepository Referential { get; }
    public ThumbnailRepository Thumbnails { get; }
    public SyncRepository Sync { get; }

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<TestDatabase> CreateAsync()
    {
        var folder = Path.Combine(Path.GetTempPath(), "stripwolf-tests", Guid.NewGuid().ToString("N"));
        var clock = new TestClock(new DateTimeOffset(2024, 5, 17, 12, 0, 0, TimeSpan.Zero));
        var database = await Database.OpenAsync(new DatabaseOptions { DataPath = folder, Clock = clock }, Ct);
        return new TestDatabase(database, folder, clock);
    }

    public async Task<Library> AddLibraryAsync(string name = "Comics", string? root = null)
    {
        return await Libraries.CreateAsync(new LibraryCreation { Name = name, Root = root ?? "/data/" + name }, Ct);
    }

    /// <summary>Scans one series folder with the given book file names (all analyzed as READY with <paramref name="pages"/> pages)</summary>
    public async Task<SeriesScanResult> AddSeriesAsync(Library library, string name, int pages = 10, params string[] bookNames)
    {
        var url = $"{library.Root}/{name}";
        var books = bookNames.Select(b => new ScannedBook($"{url}/{b}.cbz", b, 1000 + b.Length, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc))).ToList();
        var result = await Scan.ScanSeriesAsync(library.Id, new ScannedSeries(url, name, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)), books, Ct);
        foreach (var bookId in result.BooksAdded)
        {
            await Scan.SaveAnalysisAsync(bookId, new MediaAnalysis("READY", "application/zip", "",
                Enumerable.Range(1, pages).Select(i => new MediaPageInput($"page{i:000}.jpg", "image/jpeg", 300, 450, 5000 + i)).ToList()), Ct);
        }
        return result;
    }

    /// <summary>The book ids of a series in reading order</summary>
    public async Task<List<string>> BookIdsAsync(string seriesId)
    {
        var page = await Books.OfSeriesAsync(seriesId, null, "", LibraryAccess.All, PageRequest.Of(0, 2000), Ct);
        return page.Content.Select(b => b.Id).ToList();
    }

    public async Task<User> AddUserAsync(string email = "reader@example.com", bool admin = false, IReadOnlyList<string>? libraries = null)
    {
        return await Users.CreateAsync(new UserCreation
        {
            Email = email,
            Password = "x",
            Roles = admin ? [UserRoles.Admin] : [],
            SharedLibraries = libraries is null ? null : new SharedLibrariesUpdate(false, libraries),
        }, "pbkdf2-sha256$1$salt$hash", Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await Database.DisposeAsync();
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (IOException)
        {
            // best effort
        }
    }
}
