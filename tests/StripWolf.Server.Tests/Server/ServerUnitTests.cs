using StripWolf.Server.Application.Persistence;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using StripWolf.Server.Domain.Search;
using StripWolf.Server.StripWolfApi;

namespace StripWolf.Server.Tests.Server;

/// <summary>Host components without HTTP: password hashes, session tokens, the search_regex translation, ComicInfo mapping helpers</summary>
public class ServerUnitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Password_hashes_have_the_documented_format_and_verify()
    {
        var hasher = new PasswordHasher(new StripWolfOptions { PasswordIterations = 1000 });
        var hash = hasher.Hash("correct horse");
        var parts = hash.Split('$');
        Assert.Equal("pbkdf2-sha256", parts[0]);
        Assert.Equal("1000", parts[1]);
        Assert.Equal(16, Convert.FromBase64String(parts[2]).Length);
        Assert.Equal(32, Convert.FromBase64String(parts[3]).Length);
        Assert.True(hasher.Verify("correct horse", hash));
        Assert.False(hasher.Verify("wrong horse", hash));
        Assert.NotEqual(hash, hasher.Hash("correct horse"));

        // Iterations come from the stored hash, malformed hashes never verify
        Assert.True(new PasswordHasher(new StripWolfOptions { PasswordIterations = 2000 }).Verify("correct horse", hash));
        Assert.False(hasher.Verify("x", ""));
        Assert.False(hasher.Verify("x", "pbkdf2-sha256$1$AAAA$AAAA"));
        Assert.False(hasher.Verify("x", "pbkdf2-sha256$1000$not base64$AAAA"));
        Assert.False(hasher.Verify("x", "bcrypt$10$abc$def"));
        Assert.Equal(600_000, new StripWolfOptions().PasswordIterations);
    }

    [Theory]
    [InlineData("^A.*,TITLE", "A")]
    [InlineData(@"^Alpha\ S.*,TITLE", "Alpha S")]
    [InlineData(@"^\(1\)\.\+.*,TITLE_SORT", "(1).+")]
    [InlineData("^Ä.*,title", "Ä")]
    public void Prefix_regexes_become_beginsWith(string parameter, string prefix)
    {
        var condition = Assert.IsType<StringCondition>(QueryConditions.Regex(parameter));
        Assert.Equal(SearchOperator.BeginsWith, condition.Operator);
        Assert.Equal(prefix, condition.Value);
    }

    [Fact]
    public void Digit_regex_becomes_anyOf_digits()
    {
        var condition = Assert.IsType<AnyOfCondition>(QueryConditions.Regex("^[0-9].*,TITLE"));
        Assert.Equal(10, condition.Conditions.Count);
    }

    [Theory]
    [InlineData("(a+)+$,TITLE")]
    [InlineData("^a|b.*,TITLE")]
    [InlineData("^[a-z].*,TITLE")]
    [InlineData("^a.*,SUMMARY")]
    [InlineData("^a.*")]
    [InlineData(@"^a\d.*,TITLE")]
    public void Other_regexes_are_rejected(string parameter)
    {
        var exception = Assert.Throws<ServiceException>(() => QueryConditions.Regex(parameter));
        Assert.Equal(400, exception.Status);
    }

    [Theory]
    [InlineData("0-306-40615-2", "9780306406157")]
    [InlineData("978-0-306-40615-7", "9780306406157")]
    [InlineData("0-306-40615-3", null)]
    [InlineData("hello", null)]
    public void Isbns_are_validated_and_normalized(string value, string? expected) =>
        Assert.Equal(expected, ComicInfoMapping.ValidateIsbn(value));

    [Fact]
    public void A_crafted_ComicInfo_cannot_flood_the_database()
    {
        var many = string.Join(',', Enumerable.Range(0, 5000).Select(i => "n" + i));
        var info = new StripWolf.Formats.Metadata.ComicInfo
        {
            Title = new string('t', 100_000), Summary = new string('s', 100_000), Number = new string('9', 100_000),
            Series = new string('x', 100_000), Publisher = new string('p', 100_000),
            Writer = many, Tags = many + "," + new string('g', 100_000), Genre = many, SeriesGroup = many, StoryArc = many, AlternateSeries = new string('a', 100_000),
        };

        var book = ComicInfoMapping.ToBookMetadata(info);
        Assert.Equal(ComicInfoMapping.MaxShortText, book.Title!.Length);
        Assert.Equal(ComicInfoMapping.MaxLongText, book.Summary!.Length);
        Assert.Equal(ComicInfoMapping.MaxShortText, book.Number!.Length);
        Assert.Equal(ComicInfoMapping.MaxListEntries, book.Authors!.Count);
        Assert.Equal(ComicInfoMapping.MaxListEntries, book.Tags!.Count);
        Assert.All(book.Tags!, tag => Assert.True(tag.Length <= ComicInfoMapping.MaxShortText));

        var series = ComicInfoMapping.ToSeriesPatch(info, appendVolume: false);
        Assert.Equal(ComicInfoMapping.MaxShortText, series.Title!.Length);
        Assert.Equal(ComicInfoMapping.MaxShortText, series.Publisher!.Length);
        Assert.Equal(ComicInfoMapping.MaxListEntries, series.Genres!.Count);
        Assert.Equal(ComicInfoMapping.MaxNamedLists, series.Collections.Count);

        var lists = ComicInfoMapping.ToReadLists(info);
        Assert.Equal(ComicInfoMapping.MaxNamedLists + 1, lists.Count);
        Assert.All(lists, list => Assert.True(list.Name.Length <= ComicInfoMapping.MaxShortText));
    }

    [Fact]
    public void A_books_reading_direction_comes_from_Manga()
    {
        Assert.Equal(StripWolf.Server.Domain.ReadingDirection.RightToLeft, ComicInfoMapping.ToBookMetadata(new() { Manga = StripWolf.Formats.Metadata.Manga.YesAndRightToLeft }).ReadingDirection);
        Assert.Equal(StripWolf.Server.Domain.ReadingDirection.LeftToRight, ComicInfoMapping.ToBookMetadata(new() { Manga = StripWolf.Formats.Metadata.Manga.No }).ReadingDirection);
        Assert.Null(ComicInfoMapping.ToBookMetadata(new() { Manga = StripWolf.Formats.Metadata.Manga.Yes }).ReadingDirection);
        Assert.Null(ComicInfoMapping.ToBookMetadata(new()).ReadingDirection);
    }

    [Fact]
    public void The_cleanup_csv_defuses_formulas_in_file_names()
    {
        var csv = StripWolf.Server.StripWolfApi.DuplicateCleanup.Csv(
        [
            new DuplicateCleanupRow("ISBN", "+1", "B1", "@lib", "/comics/=HYPERLINK(\"http://x\").cbz", "=HYPERLINK(\"http://x\").cbz", 1, "cbz", "/comics/kept.cbz", true),
        ]);
        var row = csv.Split("\r\n")[1];
        Assert.Contains("\"/comics/=HYPERLINK(", row, StringComparison.Ordinal);
        Assert.Contains(",\"'@lib\",\"'=HYPERLINK(", row, StringComparison.Ordinal);
        Assert.Contains("\"'+1\",", row, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Session_tokens_are_signed_expire_and_follow_the_user()
    {
        using var server = new TestServer();
        using var client = server.Anonymous();
        using var claim = new HttpRequestMessage(HttpMethod.Post, "/api/stripwolf/v1/claim");
        claim.Headers.Add("X-Komga-Email", TestServer.AdminEmail);
        claim.Headers.Add("X-Komga-Password", TestServer.AdminPassword);
        var id = (await TestServer.JsonAsync(await client.SendAsync(claim, Ct)))["id"]!.GetValue<string>();
        var users = server.Services.GetRequiredService<IUserRepository>();
        var user = (await users.GetRecordAsync(id, Ct))!;

        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var tokens = new SessionTokens(server.Services.GetRequiredService<ServerSecret>(), new StripWolfOptions { SessionHours = 12 }, clock);
        var (value, token) = tokens.Issue(user, persistent: false);
        Assert.Equal(token.TokenId, tokens.Read(value)?.TokenId);
        Assert.True(tokens.MatchesUser(value, user));

        // Any change of the signed part invalidates it
        Assert.Null(tokens.Read(value.Replace(".0.", ".1.", StringComparison.Ordinal)));
        Assert.Null(tokens.Read(value + "0"));
        Assert.Null(tokens.Read(value[..^1] + (value[^1] == 'A' ? 'B' : 'A')));

        clock.Now += TimeSpan.FromHours(7);
        Assert.True(tokens.ShouldRenew(token));
        clock.Now += TimeSpan.FromHours(6);
        Assert.Null(tokens.Read(value));

        clock.Now -= TimeSpan.FromHours(13);
        await users.RotateSecurityStampAsync(id, Ct);
        Assert.False(tokens.MatchesUser(value, (await users.GetRecordAsync(id, Ct))!));

        var (other, otherToken) = tokens.Issue(user, persistent: true);
        tokens.Revoke(otherToken);
        Assert.Null(tokens.Read(other));

        // a logout ends its session even when the revocation list is full of live sessions
        for (var i = 0; i < 10_000; i++)
        {
            tokens.Revoke(otherToken with { TokenId = "filler" + i });
        }
        var (last, lastToken) = tokens.Issue(user, persistent: true);
        tokens.Revoke(lastToken);
        Assert.Null(tokens.Read(last));
    }

    [Fact]
    public void Server_secret_is_private()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        using var server = new TestServer();
        _ = server.Services.GetRequiredService<ServerSecret>();
        var file = Path.Combine(server.DataPath, "secret.key");
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.Equal(64, new FileInfo(file).Length);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
