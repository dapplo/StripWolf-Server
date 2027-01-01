using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Application.Imports;
using StripWolf.Server.Domain;
using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>
/// Import folders (docs/imports.md): files put into a library's import folder are identified, placed into its write folder when the
/// server is sure (existing series, or a new one two sources agree on), wait for a decision otherwise, and can be undone, set aside
/// and have their kept originals deleted.
/// </summary>
public sealed class ImportTests
{
    private const string Base = "/api/stripwolf/v1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Setup(TestServer Server, HttpClient Admin, string LibraryId, string WritePath, string ImportPath) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Admin.Dispose();
            await Server.DisposeAsync();
        }
    }

    /// <summary>A server with library "Comics" (Alpha 1-2, Beta 1, Lonely), a write folder and an import folder</summary>
    private static async Task<Setup> StartAsync(string mode = "WHEN_SURE", Action<IServiceCollection>? services = null)
    {
        var server = new TestServer { ExtraServices = services };
        server.Settings["StripWolf:ImportSettleSeconds"] = "0";
        TestComics.WriteLibrary(server.LibraryPath);
        using (var anonymous = server.Anonymous())
        using (var claim = new HttpRequestMessage(HttpMethod.Post, $"{Base}/claim"))
        {
            claim.Headers.Add("X-Komga-Email", TestServer.AdminEmail);
            claim.Headers.Add("X-Komga-Password", TestServer.AdminPassword);
            (await anonymous.SendAsync(claim, Ct)).EnsureSuccessStatusCode();
        }
        var admin = server.WithBasic(TestServer.AdminEmail, TestServer.AdminPassword);
        var writePath = Path.Combine(server.Root, "write");
        var library = await TestServer.JsonAsync(await admin.PostAsJsonAsync($"{Base}/admin/libraries", new { name = "Comics", root = server.LibraryPath, writePath }, Ct));
        var libraryId = library["id"]!.GetValue<string>();
        (await admin.PostAsync($"{Base}/admin/libraries/{libraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await server.WaitForIdleAsync();
        // the test drives the rounds itself (ImportWorker.RunOnceAsync): the server's own loop, which saving the folder wakes, would run beside it
        await server.Services.GetRequiredService<ImportWorker>().StopAsync(Ct);
        var importPath = Path.Combine(server.Root, "import");
        await TestServer.JsonAsync(await admin.PutAsJsonAsync($"{Base}/admin/imports/folders/{libraryId}", new { path = importPath, mode }, Ct));
        return new Setup(server, admin, libraryId, writePath, importPath);
    }

    private static void Put(Setup setup, string relative, byte[] content)
    {
        var path = Path.Combine(setup.ImportPath, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));
    }

    private static async Task<JsonArray> RoundAsync(Setup setup, string? state = null)
    {
        await setup.Server.Services.GetRequiredService<ImportWorker>().RunOnceAsync(Ct);
        await setup.Server.WaitForIdleAsync();
        return (JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports?state={state ?? ""}", Ct));
    }

    private static string Fixture(string name, [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "") =>
        Path.Combine(Path.GetDirectoryName(callerFile)!, "..", "Core", "Fixtures", name);

    /// <summary>The ComicInfo.xml of a placed CBZ</summary>
    private static string ComicInfoOf(string cbz)
    {
        using var zip = ZipFile.OpenRead(cbz);
        using var reader = new StreamReader(zip.GetEntry("ComicInfo.xml")!.Open());
        return reader.ReadToEnd();
    }

    private static JsonNode Item(JsonArray items, string path) => items.Single(item => item!["path"]!.GetValue<string>() == path)!;

    private static byte[] Comic(int seed, string? comicInfo = null)
    {
        var entries = new List<(string, byte[])>
        {
            ("01.jpg", CoreTestFiles.Jpeg(300, 450, new SixLabors.ImageSharp.PixelFormats.Rgba32((byte)seed, 20, 30))),
            ("02.jpg", CoreTestFiles.Jpeg(300, 450)),
        };
        if (comicInfo is not null)
        {
            entries.Add(("ComicInfo.xml", Encoding.UTF8.GetBytes(comicInfo)));
        }
        var path = Path.GetTempFileName();
        try
        {
            CoreTestFiles.WriteZip(path, [.. entries]);
            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string Kept(Setup setup, string relative) => Path.Combine(setup.ImportPath, ImportFiles.ImportedFolderName, relative);

    [Fact]
    public async Task Files_that_are_no_comics_move_aside_and_are_deleted_with_the_originals()
    {
        await using var setup = await StartAsync();
        Put(setup, "alpha.003.cbz", Comic(3));
        Put(setup, "release.NFO", [1]);
        Put(setup, "Unpacked/001.jpg", [1, 2]);
        Put(setup, "Unpacked/002.jpg", [1, 2, 3]);
        Put(setup, "Mixed/cover.jpg", [1]);
        Put(setup, "Mixed/notes.docx", [1]);

        var items = await RoundAsync(setup);

        Assert.Equal("PLACED", Item(items, "alpha.003.cbz")["state"]!.GetValue<string>());
        foreach (var cleaned in new[] { "release.NFO", "Unpacked/001.jpg", "Unpacked/002.jpg", "Mixed/cover.jpg" })
        {
            Assert.Equal("REMOVED", Item(items, cleaned)["state"]!.GetValue<string>());
            Assert.True(File.Exists(Kept(setup, cleaned)), cleaned);
            Assert.False(File.Exists(Path.Combine(setup.ImportPath, cleaned)), cleaned);
        }
        Assert.False(Directory.Exists(Path.Combine(setup.ImportPath, "Unpacked")));
        // not on the list: never touched
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "Mixed", "notes.docx")));
        // no cover.jpg next to the placed book
        Assert.Empty(Directory.EnumerateFiles(setup.WritePath, "*.jpg", SearchOption.AllDirectories));
        var folder = ((JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports/folders", Ct)))[0]!;
        Assert.Equal(5, folder["originals"]!.GetValue<int>());

        var deleted = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/originals/delete", null, Ct));

        Assert.Equal(5, deleted["deleted"]!.GetValue<int>());
        Assert.False(Directory.Exists(Kept(setup, "Unpacked")));
        Assert.Empty(await RoundAsync(setup, "REMOVED"));
        Assert.Single(await RoundAsync(setup, "PLACED"));
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "Mixed", "notes.docx")));
    }

    /// <summary>The repository, with something happening right after a round read the entries of the files it knows</summary>
    public class InterruptedRepository : DispatchProxy
    {
        public IImportRepository Inner { get; set; } = null!;

        public Func<Task>? AfterOpenItems { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var result = targetMethod!.Invoke(Inner, args);
            return targetMethod.Name == nameof(IImportRepository.OpenItemsAsync) && AfterOpenItems is { } action
                ? InterruptAsync((Task<Dictionary<string, ImportItem>>)result!, action)
                : result;
        }

        private async Task<Dictionary<string, ImportItem>> InterruptAsync(Task<Dictionary<string, ImportItem>> reading, Func<Task> action)
        {
            var items = await reading;
            AfterOpenItems = null;
            await action();
            return items;
        }
    }

    /// <summary>The round takes a file that is no longer in the folder for one deleted by hand; placed meanwhile, it keeps its entry and undo</summary>
    [Fact]
    public async Task A_file_placed_while_a_round_lists_the_folder_keeps_its_entry()
    {
        var repository = (InterruptedRepository)(object)DispatchProxy.Create<IImportRepository, InterruptedRepository>();
        await using var setup = await StartAsync("ASK", services => services.AddSingleton(provider =>
        {
            repository.Inner = ActivatorUtilities.CreateInstance<Persistence.Repositories.ImportRepository>(provider);
            return (IImportRepository)(object)repository;
        }));
        Put(setup, "Beta/Beta 2.cbz", Comic(21));
        var id = Item(await RoundAsync(setup), "Beta/Beta 2.cbz")["id"];
        repository.AfterOpenItems = async () =>
            await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{id}/place", null, Ct));

        var item = Assert.Single(await RoundAsync(setup))!;

        Assert.Null(repository.AfterOpenItems);
        Assert.Equal("PLACED", item["state"]!.GetValue<string>());
        var undone = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{id}/undo", null, Ct));
        Assert.Equal("NEEDS_DECISION", undone["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task Looking_now_for_one_library_leaves_the_folders_of_the_others_alone()
    {
        await using var setup = await StartAsync();
        var turns = setup.Server.Services.GetRequiredService<ImportTurns>();
        // saving the folder asked for a round over all
        Assert.Null(await turns.WaitForWakeAsync(Ct));
        (await setup.Admin.PostAsync($"{Base}/admin/imports/check-now?libraryId=other", null, Ct)).EnsureSuccessStatusCode();
        (await setup.Admin.PostAsync($"{Base}/admin/imports/check-now?libraryId=another", null, Ct)).EnsureSuccessStatusCode();
        var asked = await turns.WaitForWakeAsync(Ct);
        Assert.Equal(["another", "other"], asked!.Order());
        (await setup.Admin.PostAsync($"{Base}/admin/imports/check-now?libraryId=other", null, Ct)).EnsureSuccessStatusCode();
        (await setup.Admin.PostAsync($"{Base}/admin/imports/check-now", null, Ct)).EnsureSuccessStatusCode();
        Assert.Null(await turns.WaitForWakeAsync(Ct));

        Put(setup, "alpha.003.cbz", Comic(3));
        var worker = setup.Server.Services.GetRequiredService<ImportWorker>();
        await worker.RunOnceAsync(asked, Ct);
        Assert.Empty((JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports", Ct)));
        await worker.RunOnceAsync(new HashSet<string> { setup.LibraryId }, Ct);
        await setup.Server.WaitForIdleAsync();
        Assert.Single((JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports", Ct)));
    }

    [Fact]
    public async Task Without_a_write_folder_files_are_still_identified_and_other_problems_stop_the_folder()
    {
        await using var setup = await StartAsync();
        async Task<JsonNode> FolderAsync() => Assert.Single((JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports/folders", Ct)))!;
        Assert.Null((await FolderAsync())["problemCode"]);

        (await setup.Admin.PatchAsJsonAsync($"{Base}/admin/libraries/{setup.LibraryId}", new { writePath = "" }, Ct)).EnsureSuccessStatusCode();
        await setup.Server.WaitForIdleAsync();
        var folder = await FolderAsync();
        Assert.Equal("NO_WRITE_FOLDER", folder["problemCode"]!.GetValue<string>());
        Assert.StartsWith("The library has no write folder", folder["problem"]!.GetValue<string>(), StringComparison.Ordinal);
        Put(setup, "Alpha 09.cbz", Comic(9));
        var item = Item(await RoundAsync(setup), "Alpha 09.cbz");
        Assert.Equal("NEEDS_DECISION", item["state"]!.GetValue<string>());
        Assert.Equal("NO_WRITE_FOLDER", item["reason"]!.GetValue<string>());

        // a folder that is gone (an unmounted share) is left alone: its files are not forgotten
        Directory.Move(setup.ImportPath, setup.ImportPath + "-away");
        Assert.Equal("MISSING", (await FolderAsync())["problemCode"]!.GetValue<string>());
        Assert.Equal("NEEDS_DECISION", Item(await RoundAsync(setup), "Alpha 09.cbz")["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task Empty_folders_of_the_import_and_write_folder_are_removed_after_an_hour()
    {
        await using var setup = await StartAsync();
        var old = DateTime.UtcNow - ImportCleaner.EmptyFolderAge - TimeSpan.FromMinutes(5);
        string[] empty = [Path.Combine(setup.ImportPath, "Old"), Kept(setup, "Old"), Path.Combine(setup.WritePath, "Old"),
            Path.Combine(setup.WritePath, ".stripwolf-converted", "Old (c)")];
        foreach (var folder in empty)
        {
            Directory.CreateDirectory(folder);
            Directory.SetLastWriteTimeUtc(folder, old);
        }
        var fresh = Path.Combine(setup.ImportPath, "New");
        Directory.CreateDirectory(fresh);
        var inRoot = Path.Combine(setup.Server.LibraryPath, "Empty");
        Directory.CreateDirectory(inRoot);
        Directory.SetLastWriteTimeUtc(inRoot, old);

        // once an hour, and at the first round after a start
        using (var restarted = ActivatorUtilities.CreateInstance<ImportWorker>(setup.Server.Services))
        {
            await restarted.RunOnceAsync(Ct);
        }

        Assert.All(empty, folder => Assert.False(Directory.Exists(folder), folder));
        Assert.True(Directory.Exists(fresh));
        Assert.True(Directory.Exists(inRoot)); // the library's root is never touched
        Assert.True(Directory.Exists(setup.WritePath));
    }

    [Fact]
    public async Task Files_with_an_unclear_series_are_planned_again_once_after_a_start()
    {
        await using var setup = await StartAsync("ASK");
        Put(setup, "Alpha 09.cbz", Comic(9));
        Assert.Equal("READY", Item(await RoundAsync(setup), "Alpha 09.cbz")["state"]!.GetValue<string>());
        await TestServer.JsonAsync(await setup.Admin.PutAsJsonAsync($"{Base}/admin/imports/folders/{setup.LibraryId}", new { path = setup.ImportPath, mode = "WHEN_SURE" }, Ct));
        // as an older version left it, which took the names of its clues for two series
        var repository = setup.Server.Services.GetRequiredService<StripWolf.Server.Application.Persistence.IImportRepository>();
        var item = (await repository.OpenItemsAsync(setup.LibraryId, Ct)).Values.Single();
        await repository.UpdateItemAsync(item with { State = ImportStates.NeedsDecision, Reason = ImportReasons.SeveralSeries }, Ct);

        // not at every round
        Assert.Equal("NEEDS_DECISION", Item(await RoundAsync(setup), "Alpha 09.cbz")["state"]!.GetValue<string>());

        using (var restarted = ActivatorUtilities.CreateInstance<ImportWorker>(setup.Server.Services))
        {
            await restarted.RunOnceAsync(Ct);
        }
        await setup.Server.WaitForIdleAsync();
        Assert.Equal("PLACED", Item(await RoundAsync(setup), "Alpha 09.cbz")["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_list_of_files_to_clean_up_is_an_option_of_the_folder()
    {
        await using var setup = await StartAsync();
        var url = $"{Base}/admin/imports/folders/{setup.LibraryId}";
        async Task<string[]> SaveAsync(object body) =>
            [.. ((JsonArray)(await TestServer.JsonAsync(await setup.Admin.PutAsJsonAsync(url, body, Ct)))["cleanUp"]!).Select(ending => ending!.GetValue<string>())];

        Assert.Equal(StripWolf.Server.Contracts.Admin.ImportCleanUpDefaults.Endings, await SaveAsync(new { path = setup.ImportPath }));
        Assert.Equal([".nfo", ".txt"], await SaveAsync(new { path = setup.ImportPath, cleanUp = new[] { "*.NFO", "txt", ".nfo" } }));
        // left out: unchanged
        Assert.Equal([".nfo", ".txt"], await SaveAsync(new { path = setup.ImportPath, mode = "ASK" }));
        foreach (var refused in new[] { "cbz", ".pdf", "", "../x" })
        {
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await setup.Admin.PutAsJsonAsync(url, new { path = setup.ImportPath, cleanUp = new[] { refused } }, Ct)).StatusCode);
        }
        Put(setup, "cover.jpg", [1]);
        Put(setup, "release.nfo", [1]);
        Assert.Equal("release.nfo", Assert.Single(await RoundAsync(setup))!["path"]!.GetValue<string>());

        Assert.Empty(await SaveAsync(new { path = setup.ImportPath, cleanUp = Array.Empty<string>() }));
        Put(setup, "other.nfo", [1]);
        await RoundAsync(setup);
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "cover.jpg")));
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "other.nfo")));
    }

    [Fact]
    public void A_download_is_cleaned_up_only_when_all_of_it_has_settled()
    {
        var root = Directory.CreateTempSubdirectory("cleanup").FullName;
        try
        {
            var old = DateTime.UtcNow.AddHours(-1);
            void Write(string relative, DateTime time)
            {
                var path = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, [1]);
                File.SetLastWriteTimeUtc(path, time);
            }
            Write("loose.nfo", old);
            Write("Done/sub/cover.jpg", old);
            Write("Done/book.cbz", old);
            Write("Copying/cover.jpg", old);
            Write("Copying/sub/book.cbz", DateTime.UtcNow);
            Write("Downloading/cover.jpg", old);
            Write("Downloading/book.cbz.part", old);
            Write("Unpacking/001.jpg", old);
            Write(".imported/kept.nfo", old);
            Write("@eaDir/thumb.jpg", old);
            foreach (var folder in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Append(root))
            {
                Directory.SetLastWriteTimeUtc(folder, old);
            }
            // files with their old times are still arriving: only the folder's time says so
            Directory.SetLastWriteTimeUtc(Path.Combine(root, "Unpacking"), DateTime.UtcNow);

            string[] Find(DateTime settledBefore) =>
                [.. ImportFiles.FindCleanUp(root, StripWolf.Server.Domain.ImportCleanUp.Default, settledBefore).Select(file => Path.GetRelativePath(root, file.FullName).Replace('\\', '/')).Order(StringComparer.Ordinal)];

            Assert.Equal(["Done/sub/cover.jpg", "loose.nfo"], Find(DateTime.UtcNow.AddMinutes(-1)));
            Assert.Equal(["Copying/cover.jpg", "Done/sub/cover.jpg", "Unpacking/001.jpg", "loose.nfo"], Find(DateTime.UtcNow.AddMinutes(1)));
            Assert.Empty(ImportFiles.FindCleanUp(root, [], DateTime.UtcNow.AddMinutes(1)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void The_default_list_is_the_same_in_the_domain_and_the_browser() =>
        Assert.Equal(StripWolf.Server.Domain.ImportCleanUp.Default, StripWolf.Server.Contracts.Admin.ImportCleanUpDefaults.Endings);

    [Fact]
    public async Task A_book_of_an_existing_series_is_placed_and_can_be_undone()
    {
        await using var setup = await StartAsync();
        Put(setup, "alpha.003.cbz", Comic(3));

        var item = Item(await RoundAsync(setup), "alpha.003.cbz");

        Assert.Equal("PLACED", item["state"]!.GetValue<string>());
        // the series' title (from its ComicInfo), in its folder
        var placed = Path.Combine(setup.WritePath, "Alpha", "Alpha Saga 03.cbz");
        Assert.Equal(placed, item["placedPath"]!.GetValue<string>());
        Assert.True(File.Exists(placed));
        Assert.False(File.Exists(Path.Combine(setup.ImportPath, "alpha.003.cbz")));
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, ImportFiles.ImportedFolderName, "alpha.003.cbz")));
        var bookId = item["bookId"]!.GetValue<string>();
        var book = await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/books/{bookId}", Ct));
        Assert.Equal("Alpha Saga", book["seriesTitle"]!.GetValue<string>());
        var operations = (JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports/{item["id"]}/operations", Ct));
        Assert.Equal(["COPY", "MOVE"], operations.Select(operation => operation!["kind"]!.GetValue<string>()));
        // what the import found is written into the placed CBZ's ComicInfo.xml (it had none)
        var comicInfo = ComicInfoOf(placed);
        Assert.Contains("<Series>Alpha Saga</Series>", comicInfo, StringComparison.Ordinal);
        Assert.Contains("<Number>3</Number>", comicInfo, StringComparison.Ordinal);
        Assert.Contains("<PageCount>2</PageCount>", comicInfo, StringComparison.Ordinal);
        Assert.False(item["converted"]!.GetValue<bool>());

        var undone = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{item["id"]}/undo", null, Ct));

        Assert.Equal("NEEDS_DECISION", undone["state"]!.GetValue<string>());
        Assert.Equal("HELD", undone["reason"]!.GetValue<string>());
        Assert.True(undone["held"]!.GetValue<bool>());
        Assert.False(File.Exists(placed));
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "alpha.003.cbz")));
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Admin.GetAsync($"{Base}/books/{bookId}", Ct)).StatusCode);

        // a held file stays put on later rounds, until an admin places it
        Assert.Equal("NEEDS_DECISION", Item(await RoundAsync(setup), "alpha.003.cbz")["state"]!.GetValue<string>());
        var again = await TestServer.JsonAsync(await setup.Admin.PostAsJsonAsync($"{Base}/admin/imports/{item["id"]}/place", new { number = "3" }, Ct));
        Assert.Equal("PLACED", again["state"]!.GetValue<string>());
        Assert.True(File.Exists(placed));
    }

    [Fact]
    public async Task An_import_can_be_undone_after_its_book_moved_into_the_library()
    {
        await using var setup = await StartAsync();
        Put(setup, "alpha.003.cbz", Comic(3));
        var item = Item(await RoundAsync(setup), "alpha.003.cbz");
        (await setup.Admin.PatchAsJsonAsync($"{Base}/admin/libraries/{setup.LibraryId}", new { writable = true }, Ct)).EnsureSuccessStatusCode();
        await setup.Server.WaitForIdleAsync();
        (await setup.Admin.PostAsync($"{Base}/admin/libraries/{setup.LibraryId}/write-folder/move", null, Ct)).EnsureSuccessStatusCode();
        await setup.Server.WaitForIdleAsync();

        var moved = Path.Combine(setup.Server.LibraryPath, "Alpha", "Alpha Saga 03.cbz");
        item = Item(await RoundAsync(setup), "alpha.003.cbz");
        Assert.Equal(moved, item["placedPath"]!.GetValue<string>());
        Assert.True(File.Exists(moved));

        var undone = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{item["id"]}/undo", null, Ct));

        Assert.Equal("NEEDS_DECISION", undone["state"]!.GetValue<string>());
        Assert.False(File.Exists(moved));
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "alpha.003.cbz")));
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Admin.GetAsync($"{Base}/books/{item["bookId"]}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Imports_of_a_writable_library_go_straight_into_it_also_when_it_has_a_write_folder()
    {
        await using var setup = await StartAsync();
        (await setup.Admin.PatchAsJsonAsync($"{Base}/admin/libraries/{setup.LibraryId}", new { writable = true }, Ct)).EnsureSuccessStatusCode();
        await setup.Server.WaitForIdleAsync();
        Put(setup, "alpha.003.cbz", Comic(3));

        var item = Item(await RoundAsync(setup), "alpha.003.cbz");

        var placed = Path.Combine(setup.Server.LibraryPath, "Alpha", "Alpha Saga 03.cbz");
        Assert.Equal(placed, item["placedPath"]!.GetValue<string>());
        Assert.True(File.Exists(placed));
        Assert.Empty(Directory.EnumerateFiles(setup.WritePath, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_comic_info_with_values_keeps_them_and_only_gets_its_gaps_filled()
    {
        await using var setup = await StartAsync();
        Put(setup, "alpha 4.cbz", Comic(4, "<?xml version=\"1.0\"?><ComicInfo><Title>Own title</Title><Series>Alpha Saga</Series><Number>4</Number><Writer>Somebody</Writer><Pages><Page Image=\"0\" Type=\"FrontCover\" /></Pages></ComicInfo>"));

        var item = Item(await RoundAsync(setup), "alpha 4.cbz");

        Assert.Equal("PLACED", item["state"]!.GetValue<string>());
        var comicInfo = ComicInfoOf(item["placedPath"]!.GetValue<string>());
        Assert.Contains("<Title>Own title</Title>", comicInfo, StringComparison.Ordinal);
        Assert.Contains("<Writer>Somebody</Writer>", comicInfo, StringComparison.Ordinal);
        Assert.Contains("<Page Image=\"0\" Type=\"FrontCover\" />", comicInfo, StringComparison.Ordinal);
        // the page count goes in its place of the schema: after the writer, before the pages
        Assert.True(comicInfo.IndexOf("<Writer>", StringComparison.Ordinal) < comicInfo.IndexOf("<PageCount>2</PageCount>", StringComparison.Ordinal));
        Assert.True(comicInfo.IndexOf("<PageCount>", StringComparison.Ordinal) < comicInfo.IndexOf("<Pages>", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, ".cbr")]
    [InlineData(true, ".cbz")]
    public async Task An_archive_that_is_not_solid_is_converted_first_only_with_its_option(bool convertArchives, string placedAs)
    {
        await using var setup = await StartAsync();
        (await setup.Admin.PatchAsJsonAsync($"{Base}/admin/libraries/{setup.LibraryId}", new { convertToCbz = true, convertArchives }, Ct)).EnsureSuccessStatusCode();
        Put(setup, "StripWolf Test Series 07.cbr", File.ReadAllBytes(Fixture("comic.cbr")));

        var item = Item(await RoundAsync(setup), "StripWolf Test Series 07.cbr");

        Assert.Equal("PLACED", item["state"]!.GetValue<string>());
        Assert.Equal(convertArchives, item["converted"]!.GetValue<bool>());
        Assert.Equal(placedAs, Path.GetExtension(item["placedPath"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_solid_archive_or_pdf_is_converted_first_and_the_cbz_is_placed()
    {
        await using var setup = await StartAsync();
        // a library that converts to CBZ
        (await setup.Admin.PatchAsJsonAsync($"{Base}/admin/libraries/{setup.LibraryId}", new { convertToCbz = true }, Ct)).EnsureSuccessStatusCode();
        // its ComicInfo.xml: "StripWolf Test Series" 7, "The Wolf Strip"
        Put(setup, "StripWolf Test Series 07.cbr", File.ReadAllBytes(Fixture("comic_solid.cbr")));
        Put(setup, "Alpha Saga 5.pdf", StripWolf.Server.Tests.Core.PdfServiceTests.ComicPdf(3));

        var items = await RoundAsync(setup);

        var rar = Item(items, "StripWolf Test Series 07.cbr");
        Assert.Equal("PLACED", rar["state"]!.GetValue<string>());
        Assert.True(rar["converted"]!.GetValue<bool>());
        var rarPlaced = Path.Combine(setup.WritePath, "StripWolf Test Series", "StripWolf Test Series 07 - The Wolf Strip.cbz");
        Assert.Equal(rarPlaced, rar["placedPath"]!.GetValue<string>());
        // its own ComicInfo.xml is kept, the page count added
        var rarInfo = ComicInfoOf(rarPlaced);
        Assert.Contains("<Title>The Wolf Strip</Title>", rarInfo, StringComparison.Ordinal);
        Assert.Contains("<PageCount>", rarInfo, StringComparison.Ordinal);
        // the original is kept as it was
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, ImportFiles.ImportedFolderName, "StripWolf Test Series 07.cbr")));
        var book = await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/books/{rar["bookId"]}", Ct));
        Assert.StartsWith("StripWolf Test Series", book["seriesTitle"]!.GetValue<string>(), StringComparison.Ordinal);

        var pdf = Item(items, "Alpha Saga 5.pdf");
        Assert.Equal("PLACED", pdf["state"]!.GetValue<string>());
        Assert.True(pdf["converted"]!.GetValue<bool>());
        var pdfPlaced = pdf["placedPath"]!.GetValue<string>();
        Assert.Equal(".cbz", Path.GetExtension(pdfPlaced));
        using (var zip = ZipFile.OpenRead(pdfPlaced))
        {
            Assert.Equal(3, zip.Entries.Count(entry => entry.FullName.EndsWith(".jpg", StringComparison.Ordinal)));
        }
        // nothing left behind in the data folder
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(setup.Server.DataPath, ImportWorkFiles.WorkFolderName)));

        // undone after the original is deleted: the CBZ comes back
        (await setup.Admin.PostAsync($"{Base}/admin/imports/originals/delete?libraryId={setup.LibraryId}", null, Ct)).EnsureSuccessStatusCode();
        var undone = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{pdf["id"]}/undo", null, Ct));
        Assert.Equal("NEEDS_DECISION", undone["state"]!.GetValue<string>());
        Assert.Equal("Alpha Saga 5.cbz", undone["path"]!.GetValue<string>());
        Assert.False(undone["converted"]!.GetValue<bool>());
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "Alpha Saga 5.cbz")));
        Assert.False(File.Exists(pdfPlaced));
    }

    [Fact]
    public async Task A_one_shot_picked_as_the_series_joins_the_series_the_file_starts()
    {
        await using var setup = await StartAsync();
        // "Lonely" is a loose book in the library's root (a one-shot); an admin picks it as the series of "Lonely 2"
        var oneshot = (await TestServer.JsonAsync(await setup.Admin.GetAsync("/api/v1/series?search=Lonely", Ct)))["content"]![0]!;
        Assert.True(oneshot["oneshot"]!.GetValue<bool>());
        var oneshotId = oneshot["id"]!.GetValue<string>();
        var lonelyBook = (await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/series/{oneshotId}/books", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        var lonelyFile = Path.Combine(setup.Server.LibraryPath, "Lonely.cbz");
        var written = File.GetLastWriteTimeUtc(lonelyFile);
        Put(setup, "Lonely 2.cbz", Comic(31));
        var item = Item(await RoundAsync(setup), "Lonely 2.cbz");
        Assert.NotEqual("PLACED", item["state"]!.GetValue<string>());

        var placed = await TestServer.JsonAsync(await setup.Admin.PostAsJsonAsync($"{Base}/admin/imports/{item["id"]}/place", new { seriesId = oneshotId, number = "2" }, Ct));

        Assert.Equal("PLACED", placed["state"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(setup.WritePath, "Lonely", "Lonely 02.cbz")));
        // one series with both books: the loose book joined it (its file untouched), its one-shot series is gone
        var placedBook = await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/books/{placed["bookId"]}", Ct));
        var seriesId = placedBook["seriesId"]!.GetValue<string>();
        var joined = await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/books/{lonelyBook}", Ct));
        Assert.Equal(seriesId, joined["seriesId"]!.GetValue<string>());
        Assert.Equal(2, (await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/series/{seriesId}", Ct)))["booksCount"]!.GetValue<int>());
        Assert.True((await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/series/{oneshotId}", Ct)))["deleted"]!.GetValue<bool>());
        Assert.Equal(written, File.GetLastWriteTimeUtc(lonelyFile));
        var operations = (JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports/{item["id"]}/operations", Ct));
        Assert.Contains(operations, operation => operation!["kind"]!.GetValue<string>() == "JOIN");

        // undo: the placed file goes, the loose book is a one-shot again (same book id)
        var undone = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{item["id"]}/undo", null, Ct));
        Assert.Equal("NEEDS_DECISION", undone["state"]!.GetValue<string>());
        var back = await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/books/{lonelyBook}", Ct));
        var backSeries = await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/series/{back["seriesId"]!.GetValue<string>()}", Ct));
        Assert.True(backSeries["oneshot"]!.GetValue<bool>());
        Assert.True(File.Exists(lonelyFile));
    }

    [Fact]
    public async Task A_new_series_takes_in_the_one_shot_of_its_title()
    {
        await using var setup = await StartAsync();
        var oneshotId = (await TestServer.JsonAsync(await setup.Admin.GetAsync("/api/v1/series?search=Lonely", Ct)))["content"]![0]!["id"]!.GetValue<string>();
        Put(setup, "Lonely 2.cbz", Comic(32));
        var item = Item(await RoundAsync(setup), "Lonely 2.cbz");

        // the admin names the series instead of picking the one-shot
        var placed = await TestServer.JsonAsync(await setup.Admin.PostAsJsonAsync($"{Base}/admin/imports/{item["id"]}/place", new { newSeries = "lonely", number = "2" }, Ct));

        Assert.Equal("PLACED", placed["state"]!.GetValue<string>());
        var seriesId = (await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/books/{placed["bookId"]}", Ct)))["seriesId"]!.GetValue<string>();
        Assert.Equal(2, (await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/series/{seriesId}", Ct)))["booksCount"]!.GetValue<int>());
        Assert.True((await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/series/{oneshotId}", Ct)))["deleted"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_new_series_needs_two_sources_or_a_decision()
    {
        await using var setup = await StartAsync();
        // the file name alone names a series the library does not have: it waits
        Put(setup, "Gamma Ray 01.cbz", Comic(11));
        // folder and file name agree: a new series folder is made
        Put(setup, "Saga/saga_vol_01.cbz", Comic(12));

        var items = await RoundAsync(setup);

        var gamma = Item(items, "Gamma Ray 01.cbz");
        Assert.Equal("NEEDS_DECISION", gamma["state"]!.GetValue<string>());
        Assert.Equal("ONE_SOURCE", gamma["reason"]!.GetValue<string>());
        Assert.Equal("Gamma Ray", gamma["target"]!["series"]!.GetValue<string>());
        var saga = Item(items, "Saga/saga_vol_01.cbz");
        Assert.Equal("PLACED", saga["state"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(setup.WritePath, "Saga", "Saga 01.cbz")));
        // the emptied folder of the import folder is removed
        Assert.False(Directory.Exists(Path.Combine(setup.ImportPath, "Saga")));

        var placed = await TestServer.JsonAsync(await setup.Admin.PostAsJsonAsync($"{Base}/admin/imports/{gamma["id"]}/place", new { newSeries = "Gamma Ray", title = "Der Anfang" }, Ct));
        Assert.Equal("PLACED", placed["state"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(setup.WritePath, "Gamma Ray", "Gamma Ray 01 - Der Anfang.cbz")));
    }

    [Fact]
    public async Task Duplicates_wait_and_files_can_be_set_aside()
    {
        await using var setup = await StartAsync();
        // the very file the library has
        Put(setup, "copy.cbz", File.ReadAllBytes(Path.Combine(setup.Server.LibraryPath, "Alpha", "Alpha 001.cbz")));
        Put(setup, "broken.cbz", Encoding.UTF8.GetBytes("not a zip at all"));
        Put(setup, "notes.txt", Encoding.UTF8.GetBytes("ignored"));
        Put(setup, "half.cbz.part", Comic(1));

        var items = await RoundAsync(setup);

        Assert.Equal(2, items.Count);
        var copy = Item(items, "copy.cbz");
        Assert.Equal("DUPLICATE", copy["state"]!.GetValue<string>());
        Assert.Equal("SAME_FILE", copy["reason"]!.GetValue<string>());
        Assert.NotNull(copy["duplicateBookId"]);
        var broken = Item(items, "broken.cbz");
        Assert.Equal("FAILED", broken["state"]!.GetValue<string>());

        var discarded = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{broken["id"]}/discard", null, Ct));
        Assert.Equal("DISCARDED", discarded["state"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, ImportFiles.RejectedFolderName, "broken.cbz")));
        Assert.False(File.Exists(Path.Combine(setup.ImportPath, "broken.cbz")));

        // a duplicate the library has already can be deleted right away
        Put(setup, "sub/again.cbz", File.ReadAllBytes(Path.Combine(setup.Server.LibraryPath, "Alpha", "Alpha 001.cbz")));
        var again = Item(await RoundAsync(setup), "sub/again.cbz");
        Assert.Equal("DUPLICATE", again["state"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NoContent, (await setup.Admin.PostAsync($"{Base}/admin/imports/{again["id"]}/delete", null, Ct)).StatusCode);
        Assert.False(File.Exists(Path.Combine(setup.ImportPath, "sub", "again.cbz")));
        Assert.False(Directory.Exists(Path.Combine(setup.ImportPath, "sub")));
        // so can a file set aside
        Assert.Equal(HttpStatusCode.NoContent, (await setup.Admin.PostAsync($"{Base}/admin/imports/{broken["id"]}/delete", null, Ct)).StatusCode);
        Assert.False(File.Exists(Path.Combine(setup.ImportPath, ImportFiles.RejectedFolderName, "broken.cbz")));
        var left = await RoundAsync(setup);
        Assert.DoesNotContain(left, item => item!["path"]!.GetValue<string>() is "sub/again.cbz" or "broken.cbz");
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "copy.cbz")));
        Assert.Equal(HttpStatusCode.NotFound, (await setup.Admin.PostAsync($"{Base}/admin/imports/{again["id"]}/delete", null, Ct)).StatusCode);
        // all duplicates at once; the placed file and its book stay
        Put(setup, "Beta/Beta 2.cbz", Comic(31));
        Put(setup, "more/again 2.cbz", File.ReadAllBytes(Path.Combine(setup.Server.LibraryPath, "Alpha", "Alpha 001.cbz")));
        var round = await RoundAsync(setup);
        Assert.Equal("PLACED", Item(round, "Beta/Beta 2.cbz")["state"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.BadRequest, (await setup.Admin.PostAsync($"{Base}/admin/imports/delete?state=PLACED", null, Ct)).StatusCode);
        var all = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/delete?state=DUPLICATE", null, Ct));
        Assert.Equal(2, all["deleted"]!.GetValue<int>());
        Assert.False(File.Exists(Path.Combine(setup.ImportPath, "copy.cbz")));
        Assert.False(File.Exists(Path.Combine(setup.ImportPath, "more", "again 2.cbz")));
        Assert.True(File.Exists(Path.Combine(setup.WritePath, "Beta", "Beta 02.cbz")));
        Assert.Equal(["Beta/Beta 2.cbz"], (await RoundAsync(setup)).Select(item => item!["path"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Another_file_with_a_number_the_series_has_is_already_in_the_library()
    {
        await using var setup = await StartAsync();
        // another scan of Alpha 2: a different file, no ISBN, but the series has number 2
        Put(setup, "Alpha/Alpha 002.cbz", Comic(41));

        var item = Item(await RoundAsync(setup), "Alpha/Alpha 002.cbz");

        Assert.Equal("DUPLICATE", item["state"]!.GetValue<string>());
        Assert.Equal("SAME_NUMBER", item["reason"]!.GetValue<string>());
        Assert.Equal("Alpha Saga", item["detail"]!.GetValue<string>());
        var twin = await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/books/{item["duplicateBookId"]}", Ct));
        Assert.Equal("2", twin["metadata"]!["number"]!.GetValue<string>());
        Assert.False(File.Exists(Path.Combine(setup.WritePath, "Alpha", "Alpha 02.cbz")));
        // smaller pages than the library's (300x450 against 400x600): it waits, with the comparison
        Assert.Equal("WORSE", item["quality"]!["verdict"]!.GetValue<string>());
        Assert.Equal("LOWER_RESOLUTION", item["quality"]!["reason"]!.GetValue<string>());
        Assert.Equal(400, item["quality"]!["library"]!["width"]!.GetValue<int>());
        Assert.Equal(300, item["quality"]!["import"]!["width"]!.GetValue<int>());
        Assert.Null(item["replacesBookId"]);
        // deleting every duplicate at once keeps none back here
        Assert.Equal(1, (await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/delete?state=DUPLICATE", null, Ct)))["deleted"]!.GetValue<int>());
    }

    /// <summary>Alpha 2 again, in larger pages (the library's are 400x600)</summary>
    private static byte[] BetterAlpha2(int width = 800, int height = 1200)
    {
        var path = Path.GetTempFileName();
        try
        {
            CoreTestFiles.WriteZip(path,
            [
                ("01.jpg", CoreTestFiles.Jpeg(width, height, new SixLabors.ImageSharp.PixelFormats.Rgba32(200, 20, 30))),
                ("02.jpg", CoreTestFiles.Jpeg(width, height)),
                ("03.jpg", CoreTestFiles.Jpeg(width, height)),
            ]);
            return File.ReadAllBytes(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_better_copy_of_a_book_the_library_has_replaces_it_and_undo_brings_the_old_one_back()
    {
        await using var setup = await StartAsync();
        Put(setup, "Alpha/Alpha 002.cbz", BetterAlpha2());

        var item = Item(await RoundAsync(setup), "Alpha/Alpha 002.cbz");

        Assert.Equal("PLACED", item["state"]!.GetValue<string>());
        Assert.Equal("BETTER", item["quality"]!["verdict"]!.GetValue<string>());
        Assert.Equal("HIGHER_RESOLUTION", item["quality"]!["reason"]!.GetValue<string>());
        var oldId = item["duplicateBookId"]!.GetValue<string>();
        Assert.Equal(oldId, item["replacesBookId"]!.GetValue<string>());
        // into the series' folder of the write folder, under the series' naming; the library's file is untouched
        Assert.Equal(Path.Combine(setup.WritePath, "Alpha", "Alpha Saga 02.cbz"), item["placedPath"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(setup.Server.LibraryPath, "Alpha", "Alpha 002.cbz")));
        var newId = item["bookId"]!.GetValue<string>();
        var placed = await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/books/{newId}", Ct));
        Assert.Equal("2", placed["metadata"]!["number"]!.GetValue<string>());
        var seriesId = placed["seriesId"]!.GetValue<string>();
        var books = await SeriesBookIdsAsync(setup, seriesId);
        Assert.Contains(newId, books);
        Assert.DoesNotContain(oldId, books);
        Assert.Equal(2, books.Count);

        var undone = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{item["id"]}/undo", null, Ct));

        Assert.Equal("NEEDS_DECISION", undone["state"]!.GetValue<string>());
        Assert.Null(undone["replacesBookId"]);
        books = await SeriesBookIdsAsync(setup, seriesId);
        Assert.Contains(oldId, books);
        Assert.DoesNotContain(newId, books);
    }

    private static async Task<List<string>> SeriesBookIdsAsync(Setup setup, string seriesId)
    {
        await setup.Server.WaitForIdleAsync();
        var page = await TestServer.JsonAsync(await setup.Admin.GetAsync($"/api/v1/series/{seriesId}/books?size=50", Ct));
        return [.. ((JsonArray)page["content"]!).Select(book => book!["id"]!.GetValue<string>())];
    }

    [Fact]
    public async Task A_better_copy_waits_in_ask_mode_and_any_duplicate_can_replace_on_request()
    {
        await using var setup = await StartAsync("ASK");
        Put(setup, "Alpha/Alpha 002.cbz", BetterAlpha2());
        Put(setup, "Alpha/Alpha 001.cbz", Comic(61));

        var items = await RoundAsync(setup);

        var better = Item(items, "Alpha/Alpha 002.cbz");
        Assert.Equal("READY", better["state"]!.GetValue<string>());
        Assert.Equal("BETTER_QUALITY", better["reason"]!.GetValue<string>());
        Assert.NotNull(better["replacesBookId"]);
        var worse = Item(items, "Alpha/Alpha 001.cbz");
        Assert.Equal("DUPLICATE", worse["state"]!.GetValue<string>());
        // "Delete all" keeps the better copy (it is not a duplicate any more) and deletes the worse one
        Assert.Equal(1, (await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/delete?state=DUPLICATE", null, Ct)))["deleted"]!.GetValue<int>());

        var accepted = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{better["id"]}/place", null, Ct));
        Assert.Equal("PLACED", accepted["state"]!.GetValue<string>());
        Assert.Equal(better["replacesBookId"]!.GetValue<string>(), accepted["replacesBookId"]!.GetValue<string>());

        // the admin's choice: a copy that is not better replaces the library's all the same
        var chosen = Comic(62);
        Put(setup, "Alpha/Alpha 1.cbz", chosen);
        var other = Item(await RoundAsync(setup), "Alpha/Alpha 1.cbz");
        Assert.Equal("DUPLICATE", other["state"]!.GetValue<string>());
        var replaced = await TestServer.JsonAsync(await setup.Admin.PostAsJsonAsync($"{Base}/admin/imports/{other["id"]}/place", new { replace = true }, Ct));
        Assert.Equal("PLACED", replaced["state"]!.GetValue<string>());
        Assert.Equal(other["duplicateBookId"]!.GetValue<string>(), replaced["replacesBookId"]!.GetValue<string>());
        // a file that got its ComicInfo.xml filled in when it was placed is the same file when it comes again
        Put(setup, "again.cbz", chosen);
        Assert.Equal("SAME_FILE", Item(await RoundAsync(setup), "again.cbz")["reason"]!.GetValue<string>());
        // the same file can never replace
        Put(setup, "copy.cbz", File.ReadAllBytes(Path.Combine(setup.Server.LibraryPath, "Beta", "Beta 01.cbz")));
        var copy = Item(await RoundAsync(setup), "copy.cbz");
        Assert.Equal("SAME_FILE", copy["reason"]!.GetValue<string>());
        Assert.Null(copy["quality"]);
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Admin.PostAsJsonAsync($"{Base}/admin/imports/{copy["id"]}/place", new { replace = true }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Series_that_share_a_name_are_listed_on_the_duplicates_page()
    {
        await using var setup = await StartAsync();
        var none = (JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/duplicates/series", Ct));
        Assert.Empty(none);

        // a second "Beta" folder (another spelling, collection tag) with number 1 again
        var old = Path.Combine(setup.Server.LibraryPath, "Old", "beta (ic) 1-3");
        Directory.CreateDirectory(old);
        File.WriteAllBytes(Path.Combine(old, "beta 01.cbz"), Comic(51));
        File.WriteAllBytes(Path.Combine(old, "beta 03.cbz"), Comic(52));
        (await setup.Admin.PostAsync($"{Base}/admin/libraries/{setup.LibraryId}/scan", null, Ct)).EnsureSuccessStatusCode();
        await setup.Server.WaitForIdleAsync();

        var groups = (JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/duplicates/series?library_id={setup.LibraryId}", Ct));

        var group = Assert.Single(groups)!;
        Assert.Equal("Comics", group["libraryName"]!.GetValue<string>());
        Assert.Equal(["Beta", "Old/beta (ic) 1-3"], ((JsonArray)group["series"]!).Select(series => series!["folder"]!.GetValue<string>()));
        Assert.Equal(["1"], ((JsonArray)group["sharedNumbers"]!).Select(number => number!.GetValue<string>()));
        // not for everyone
        using var anonymous = setup.Server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Base}/admin/duplicates/series", Ct)).StatusCode);
    }

    [Fact]
    public async Task Ask_mode_waits_and_kept_originals_can_be_deleted_now()
    {
        await using var setup = await StartAsync("ASK");
        Put(setup, "Beta/Beta 2.cbz", Comic(21));

        var item = Item(await RoundAsync(setup), "Beta/Beta 2.cbz");
        Assert.Equal("READY", item["state"]!.GetValue<string>());
        Assert.Equal("ASK_MODE", item["reason"]!.GetValue<string>());

        var placed = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{item["id"]}/place", null, Ct));
        Assert.Equal("PLACED", placed["state"]!.GetValue<string>());
        Assert.True(placed["originalKept"]!.GetValue<bool>());
        var folders = (JsonArray)await TestServer.JsonAsync(await setup.Admin.GetAsync($"{Base}/admin/imports/folders", Ct));
        Assert.Equal(1, folders[0]!["originals"]!.GetValue<int>());

        var deleted = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/originals/delete?libraryId={setup.LibraryId}", null, Ct));

        Assert.Equal(1, deleted["deleted"]!.GetValue<int>());
        Assert.False(Directory.Exists(Path.Combine(setup.ImportPath, ImportFiles.ImportedFolderName, "Beta")));
        // undo still works: the placed file goes back
        var undone = await TestServer.JsonAsync(await setup.Admin.PostAsync($"{Base}/admin/imports/{item["id"]}/undo", null, Ct));
        Assert.Equal("NEEDS_DECISION", undone["state"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(setup.ImportPath, "Beta", "Beta 2.cbz")));
    }

    [Fact]
    public async Task The_import_folder_may_not_overlap_a_library_and_only_admins_see_it()
    {
        await using var setup = await StartAsync();

        var inside = await setup.Admin.PutAsJsonAsync($"{Base}/admin/imports/folders/{setup.LibraryId}", new { path = Path.Combine(setup.Server.LibraryPath, "inbox") }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, inside.StatusCode);
        var write = await setup.Admin.PutAsJsonAsync($"{Base}/admin/imports/folders/{setup.LibraryId}", new { path = setup.WritePath }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, write.StatusCode);

        using var anonymous = setup.Server.Anonymous();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Base}/admin/imports", Ct)).StatusCode);
    }
}
