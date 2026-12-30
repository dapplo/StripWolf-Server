using System.Text.Json;
using System.Text.Json.Nodes;
using StripWolf.Server.Contracts.Admin;
using StripWolf.Server.Contracts.Json;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Tests.Contracts;

/// <summary>The JSON must match what StripWolf's Komga models read (shapes from StripWolf.Core.Tests/Infrastructure/KomgaJson.cs)</summary>
public class KomgaJsonShapeTests
{
    private static readonly DateTime Created = new(2024, 5, 17, 12, 0, 0, 123, DateTimeKind.Utc);
    private static readonly DateTime Modified = new(2024, 5, 18, 12, 0, 0, DateTimeKind.Utc);

    private static JsonObject ToJson<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
    {
        return JsonNode.Parse(JsonSerializer.Serialize(value, typeInfo))!.AsObject();
    }

    private static string[] Keys(JsonObject o) => o.Select(p => p.Key).ToArray();

    private static BookDto SampleBook(ReadProgressDto? progress = null) => new()
    {
        Id = "0BOOK1",
        SeriesId = "0SER1",
        SeriesTitle = "Wolf Strips",
        LibraryId = "0LIB1",
        Name = "Wolf Strips 001",
        Url = "/data/comics/Wolf Strips/Wolf Strips 001.cbz",
        Number = 1,
        Created = Created,
        LastModified = Modified,
        FileLastModified = Modified,
        SizeBytes = 15105,
        Size = ByteSize.Format(15105),
        Media = new MediaDto { Status = "READY", MediaType = "application/zip", PagesCount = 4, MediaProfile = MediaProfiles.FromMediaType("application/zip") },
        Metadata = new BookMetadataDto
        {
            Title = "The Wolf Strip",
            Number = "1.5",
            NumberSort = 1.5f,
            ReleaseDate = new DateOnly(2024, 5, 17),
            Authors = [new AuthorDto("Alice Writer", "writer")],
            Tags = ["test"],
            Created = Created,
            LastModified = Modified,
        },
        ReadProgress = progress,
        FileHash = "abc123",
    };

    [Fact]
    public void Book_has_komga_field_names_in_order()
    {
        var json = ToJson(SampleBook(), KomgaJsonContext.Default.BookDto);
        Assert.Equal(
            ["id", "seriesId", "seriesTitle", "libraryId", "name", "url", "number", "created", "lastModified", "fileLastModified", "sizeBytes", "size",
             "media", "metadata", "readProgress", "deleted", "fileHash", "oneshot",
             // StripWolf addition after Komga's fields
             "thumbnailId", "original"],
            Keys(json));
        Assert.Equal(
            ["status", "mediaType", "pagesCount", "comment", "epubDivinaCompatible", "epubIsKepub", "mediaProfile", "contentKind", "solid"],
            Keys(json["media"]!.AsObject()));
        Assert.Equal(
            ["title", "titleLock", "summary", "summaryLock", "number", "numberLock", "numberSort", "numberSortLock", "releaseDate", "releaseDateLock",
             "authors", "authorsLock", "notableEntities", "notableEntitiesLock", "tags", "tagsLock", "isbn", "isbnLock", "links", "linksLock", "created", "lastModified",
             // StripWolf additions after Komga's fields
             "comicInfo", "isbnSource", "otherIsbns", "readingDirection", "readingDirectionLock", "publisher", "publisherLock"],
            Keys(json["metadata"]!.AsObject()));
        // a book without ComicInfo.xml: an explicit null
        Assert.True(json["metadata"]!.AsObject().ContainsKey("comicInfo"));
        Assert.Null(json["metadata"]!["comicInfo"]);
    }

    [Fact]
    public void ComicInfo_addition_shape()
    {
        var book = SampleBook() with
        {
            Metadata = SampleBook().Metadata with
            {
                ComicInfo = new BookComicInfoDto { Imprint = "Vertigo", CommunityRating = 4.5m, BlackAndWhite = "No", Characters = ["Ada"] },
            },
        };
        var json = ToJson(book, KomgaJsonContext.Default.BookDto)["metadata"]!["comicInfo"]!.AsObject();
        Assert.Equal(
            ["series", "volume", "count", "alternateSeries", "alternateNumber", "alternateCount", "storyArc", "storyArcNumber", "seriesGroup",
             "imprint", "format", "notes", "scanInformation", "review", "communityRating", "blackAndWhite", "manga", "ageRating", "languageIso",
             "gtin", "characters", "teams", "locations", "mainCharacterOrTeam", "pageCount"],
            Keys(json));
        Assert.Equal("Vertigo", json["imprint"]!.GetValue<string>());
        Assert.Equal(4.5m, json["communityRating"]!.GetValue<decimal>());
        Assert.Null(json["volume"]);
        Assert.Equal(["Ada"], json["characters"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Empty(json["teams"]!.AsArray());
    }

    [Fact]
    public void Book_dates_nulls_and_values_are_like_komga()
    {
        var json = ToJson(SampleBook(), KomgaJsonContext.Default.BookDto);
        // seconds precision, UTC, trailing Z (the 123 ms are dropped)
        Assert.Equal("2024-05-17T12:00:00Z", json["created"]!.GetValue<string>());
        Assert.Equal("2024-05-18T12:00:00Z", json["metadata"]!["lastModified"]!.GetValue<string>());
        Assert.Equal("2024-05-17", json["metadata"]!["releaseDate"]!.GetValue<string>());
        // unread: an explicit null, not a missing property
        Assert.True(json.ContainsKey("readProgress"));
        Assert.Null(json["readProgress"]);
        Assert.Equal("14.8 KiB", json["size"]!.GetValue<string>());
        Assert.Equal("DIVINA", json["media"]!["mediaProfile"]!.GetValue<string>());
        Assert.Equal(1.5, json["metadata"]!["numberSort"]!.GetValue<double>());
        Assert.False(json["deleted"]!.GetValue<bool>());
    }

    [Fact]
    public void Read_progress_shape()
    {
        var progress = new ReadProgressDto { Page = 3, Completed = false, ReadDate = Modified, Created = Created, LastModified = Modified };
        var json = ToJson(SampleBook(progress), KomgaJsonContext.Default.BookDto)["readProgress"]!.AsObject();
        Assert.Equal(["page", "completed", "readDate", "created", "lastModified", "deviceId", "deviceName"], Keys(json));
        Assert.Equal(3, json["page"]!.GetValue<int>());
        Assert.Equal("", json["deviceId"]!.GetValue<string>());
        Assert.Equal("2024-05-18T12:00:00Z", json["readDate"]!.GetValue<string>());
    }

    [Fact]
    public void Series_has_komga_field_names_and_nulls()
    {
        var series = new SeriesDto
        {
            Id = "0SER1",
            LibraryId = "0LIB1",
            Name = "Wolf Strips",
            Url = "/data/comics/Wolf Strips",
            Created = Created,
            LastModified = Modified,
            FileLastModified = Modified,
            BooksCount = 3,
            Metadata = new SeriesMetadataDto { Title = "Wolf Strips", TitleSort = "Wolf Strips", Created = Created, LastModified = Modified },
            BooksMetadata = new BookMetadataAggregationDto { Created = Created, LastModified = Modified },
        };
        var json = ToJson(series, KomgaJsonContext.Default.SeriesDto);
        Assert.Equal(
            ["id", "libraryId", "name", "url", "created", "lastModified", "fileLastModified", "booksCount", "booksReadCount", "booksUnreadCount",
             "booksInProgressCount", "metadata", "booksMetadata", "deleted", "oneshot",
             // StripWolf addition after Komga's fields
             "thumbnailId"],
            Keys(json));
        var metadata = json["metadata"]!.AsObject();
        Assert.Equal(
            ["status", "statusLock", "title", "titleLock", "titleSort", "titleSortLock", "summary", "summaryLock", "readingDirection", "readingDirectionLock",
             "publisher", "publisherLock", "ageRating", "ageRatingLock", "language", "languageLock", "genres", "genresLock", "tags", "tagsLock",
             "totalBookCount", "totalBookCountLock", "sharingLabels", "sharingLabelsLock", "links", "linksLock", "alternateTitles", "alternateTitlesLock",
             "created", "lastModified"],
            Keys(metadata));
        Assert.True(metadata.ContainsKey("ageRating"));
        Assert.Null(metadata["ageRating"]);
        Assert.Null(metadata["totalBookCount"]);
        Assert.Equal("", metadata["readingDirection"]!.GetValue<string>());
        var aggregation = json["booksMetadata"]!.AsObject();
        Assert.Equal(["authors", "notableEntities", "tags", "releaseDate", "summary", "summaryNumber", "created", "lastModified"], Keys(aggregation));
        Assert.Null(aggregation["releaseDate"]);
        Assert.True(aggregation.ContainsKey("releaseDate"));
    }

    [Fact]
    public void Page_shape_never_has_null_numbers()
    {
        var page = new PageDto { Number = 1, FileName = "page1.jpg", MediaType = "image/jpeg", Width = 300, Height = 450, SizeBytes = 5448, Size = ByteSize.Format(5448) };
        var json = JsonNode.Parse(JsonSerializer.Serialize(new List<PageDto> { page, new() { Number = 2, Size = ByteSize.Format(0) } }, KomgaJsonContext.Default.ListPageDto))!.AsArray();
        // Komga's fields first, then the StripWolf additions from ComicInfo and the repeated-page skip
        Assert.Equal(["number", "fileName", "mediaType", "width", "height", "sizeBytes", "size", "type", "doublePage", "bookmark", "skip"], Keys(json[0]!.AsObject()));
        Assert.False(json[0]!["skip"]!.GetValue<bool>());
        Assert.Null(json[0]!["type"]);
        Assert.False(json[0]!["doublePage"]!.GetValue<bool>());
        Assert.Null(json[0]!["bookmark"]);
        Assert.Equal("5.3 KiB", json[0]!["size"]!.GetValue<string>());
        Assert.Equal(0, json[1]!["width"]!.GetValue<int>());
        Assert.Equal("0 B", json[1]!["size"]!.GetValue<string>());
    }

    [Fact]
    public void Komga_payloads_from_the_client_tests_deserialize()
    {
        const string book = """
            {"id":"0BOOK1","seriesId":"0SER1","seriesTitle":"Wolf Strips","libraryId":"0LIB1","name":"Wolf Strips 001","url":"/x.cbz","number":1,
             "created":"2024-05-17T12:00:00Z","lastModified":"2024-05-18T12:00:00Z","fileLastModified":"2024-05-17T11:00:00Z","sizeBytes":15105,"size":"14.8 KiB",
             "media":{"status":"READY","mediaType":"application/zip","pagesCount":4,"comment":"","epubDivinaCompatible":false,"epubIsKepub":false,"mediaProfile":"DIVINA"},
             "metadata":{"title":"The Wolf Strip","titleLock":false,"summary":"Book summary","summaryLock":false,"number":"1.5","numberLock":false,"numberSort":1.5,
               "numberSortLock":false,"releaseDate":"2024-05-17","releaseDateLock":false,"authors":[{"name":"Alice Writer","role":"writer"}],"authorsLock":false,
               "tags":["test"],"tagsLock":false,"isbn":"","isbnLock":false,"links":[],"linksLock":false,"created":"2024-05-17T12:00:00Z","lastModified":"2024-05-18T12:00:00Z"},
             "readProgress":{"page":2,"completed":false,"readDate":"2024-05-17T12:00:00.000Z","created":"2024-05-17T12:00:00Z","lastModified":"2024-05-17T12:00:00.000Z","deviceId":"","deviceName":""},
             "deleted":false,"fileHash":"abc123","oneshot":false}
            """;
        var dto = JsonSerializer.Deserialize(book, KomgaJsonContext.Default.BookDto)!;
        Assert.Equal(new DateOnly(2024, 5, 17), dto.Metadata.ReleaseDate);
        Assert.Equal(2, dto.ReadProgress!.Page);
        Assert.Equal(DateTimeKind.Utc, dto.Created.Kind);
        Assert.Equal(new DateTime(2024, 5, 17, 11, 0, 0, DateTimeKind.Utc), dto.FileLastModified);
    }

    [Fact]
    public void Spring_page_shape_and_math()
    {
        var page = KomgaPage.Create<string>(["a", "b"], 1, 2, 5, sorted: true);
        var json = ToJson(page, KomgaJsonContext.Default.KomgaPageString);
        Assert.Equal(["content", "pageable", "last", "totalElements", "totalPages", "first", "size", "number", "sort", "numberOfElements", "empty"], Keys(json));
        Assert.Equal(["sort", "offset", "pageNumber", "pageSize", "paged", "unpaged"], Keys(json["pageable"]!.AsObject()));
        Assert.Equal(["sorted", "unsorted", "empty"], Keys(json["sort"]!.AsObject()));
        Assert.Equal(3, json["totalPages"]!.GetValue<int>());
        Assert.Equal(2, json["pageable"]!["offset"]!.GetValue<int>());
        Assert.False(json["first"]!.GetValue<bool>());
        Assert.False(json["last"]!.GetValue<bool>());
        Assert.True(json["sort"]!["sorted"]!.GetValue<bool>());

        var last = KomgaPage.Create<string>(["e"], 2, 2, 5, sorted: false);
        Assert.True(last.Last);
        Assert.Equal(1, last.NumberOfElements);
        Assert.False(last.Sort.Sorted);
        Assert.True(last.Sort.Unsorted);

        var beyond = KomgaPage.Create<string>([], 9, 2, 5, sorted: false);
        Assert.True(beyond.Empty);
        Assert.True(beyond.Last);
        Assert.Equal(5, beyond.TotalElements);

        // PageImpl derives the total from a short last page
        var shortPage = KomgaPage.Create<string>(["a", "b", "c", "d", "e"], 2, 40, 100, sorted: false);
        Assert.Equal(85, shortPage.TotalElements);

        var empty = KomgaPage.Create<string>([], 0, 20, 0, sorted: false);
        Assert.Equal(0, empty.TotalPages);
        Assert.True(empty.First);
        Assert.True(empty.Last);
    }

    [Fact]
    public void Library_enums_and_user_null_handling()
    {
        var library = ToJson(new LibraryDto { Id = "L", ScanInterval = ScanInterval.Every12H, SeriesCover = SeriesCover.FirstUnreadOrLast }, KomgaJsonContext.Default.LibraryDto);
        Assert.Equal("EVERY_12H", library["scanInterval"]!.GetValue<string>());
        Assert.Equal("FIRST_UNREAD_OR_LAST", library["seriesCover"]!.GetValue<string>());
        Assert.True(library.ContainsKey("oneshotsDirectory"));
        // StripWolf additions after Komga's fields; the library settings are only in the admin API's AdminLibraryDto
        Assert.Equal(["unavailable", "writable", "acceptsUploads"], Keys(library)[^3..]);
        Assert.False(library["writable"]!.GetValue<bool>());

        var settings = ToJson(new AdminLibraryDto { Id = "L" }, AdminJsonContext.Default.AdminLibraryDto);
        Assert.Equal(["unavailable", "writable", "writePath", "convertTextBooks", "includeTextBooks", "convertSolidArchives", "watchForChanges",
            "watchSettleSeconds", "namingLanguages", "lookupIsbnMetadata", "importOcrIsbn", "scanDiskReads", "scanWorkers", "scanReadKilobytes",
            "backgroundPriority", "writeDetailsToFiles", "matchIsbnByTitle", "convertArchives"],
            Keys(settings)[^18..]);
        Assert.Equal(Keys(library)[..^1], Keys(settings)[..(Keys(library).Length - 1)]);
        Assert.True(settings["watchForChanges"]!.GetValue<bool>());
        Assert.Equal(60, settings["watchSettleSeconds"]!.GetValue<int>());
        Assert.False(settings["lookupIsbnMetadata"]!.GetValue<bool>());

        var user = ToJson(new UserDto { Id = "U", Email = "a@b.c", Roles = ["ADMIN", "USER"] }, KomgaJsonContext.Default.UserDto);
        Assert.False(user.ContainsKey("ageRestriction"));
        var restricted = ToJson(new UserDto { Id = "U", AgeRestriction = new AgeRestrictionDto(12, "ALLOW_ONLY") }, KomgaJsonContext.Default.UserDto);
        Assert.Equal(12, restricted["ageRestriction"]!["age"]!.GetValue<int>());

        var parsed = JsonSerializer.Deserialize("""{"name":"x","root":"/r","scanInterval":"weekly","seriesCover":"last"}""", AdminJsonContext.Default.LibraryCreationDto)!;
        Assert.Equal(ScanInterval.Weekly, parsed.ScanInterval);
        Assert.Equal(SeriesCover.Last, parsed.SeriesCover);
        Assert.True(parsed.ImportComicInfoBook);
        Assert.False(parsed.Writable);
        Assert.True(JsonSerializer.Deserialize("""{"name":"x","root":"/r","writable":true}""", AdminJsonContext.Default.LibraryCreationDto)!.Writable);
        Assert.Null(JsonSerializer.Deserialize("""{"name":"x"}""", AdminJsonContext.Default.LibraryUpdateDto)!.Writable);
    }

    [Fact]
    public void Error_claim_and_actuator_bodies()
    {
        var error = ToJson(new KomgaErrorDto(new DateTimeOffset(2024, 5, 17, 12, 0, 0, TimeSpan.Zero), 404, "Not Found", "", "/api/stripwolf/v1/books/x"), KomgaJsonContext.Default.KomgaErrorDto);
        Assert.Equal(["timestamp", "status", "error", "message", "path"], Keys(error));
        Assert.Equal("2024-05-17T12:00:00.000+00:00", error["timestamp"]!.GetValue<string>());
        Assert.Equal("""{"isClaimed":true}""", JsonSerializer.Serialize(new ClaimStatusDto(true), KomgaJsonContext.Default.ClaimStatusDto));
        Assert.Equal("""{"build":{"version":"1.2.3"}}""", JsonSerializer.Serialize(new ActuatorInfoDto(new BuildInfoDto("1.2.3")), KomgaJsonContext.Default.ActuatorInfoDto));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1,023 B")]
    [InlineData(1024, "1 KiB")]
    [InlineData(2044, "2 KiB")]
    [InlineData(5448, "5.3 KiB")]
    [InlineData(15105, "14.8 KiB")]
    [InlineData(1572864, "1.5 MiB")]
    [InlineData(5368709120, "5 GiB")]
    public void Byte_sizes_are_formatted_like_komga(long bytes, string expected)
    {
        Assert.Equal(expected, ByteSize.Format(bytes));
    }
}
