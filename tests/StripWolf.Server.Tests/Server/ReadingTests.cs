using System.Net;
using System.Net.Http.Headers;
using SixLabors.ImageSharp;

namespace StripWolf.Server.Tests.Server;

/// <summary>Page streaming details: conversion, negotiation, zero-based numbers, conditional requests, page thumbnails</summary>
public class ReadingTests(ScannedServer server) : IClassFixture<ScannedServer>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> FirstBookAsync(string seriesTitle)
    {
        var series = await server.SeriesAsync(seriesTitle);
        return (await server.BooksOfAsync(series["id"]!.GetValue<string>()))[0]!["id"]!.GetValue<string>();
    }

    [Fact]
    public async Task Pages_can_be_converted_and_numbered_from_zero()
    {
        var bookId = await FirstBookAsync("Alpha Saga");
        using var client = server.Admin();

        using (var zero = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/1?zero_based=true", Ct))
        {
            Assert.Equal("image/png", zero.Content.Headers.ContentType?.MediaType);
        }
        using (var converted = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/2?convert=jpeg", Ct))
        {
            Assert.Equal(HttpStatusCode.OK, converted.StatusCode);
            Assert.Equal("image/jpeg", converted.Content.Headers.ContentType?.MediaType);
            var image = Image.Identify(await converted.Content.ReadAsByteArrayAsync(Ct));
            Assert.Equal(400, image.Width);
        }
        using (var invalid = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/2?convert=gif", Ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/pages/2"))
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/jpeg"));
            using var negotiated = await client.SendAsync(request, Ct);
            Assert.Equal("image/jpeg", negotiated.Content.Headers.ContentType?.MediaType);
        }
        using (var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/pages/2?contentNegotiation=false"))
        {
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/jpeg"));
            using var raw = await client.SendAsync(request, Ct);
            Assert.Equal("image/png", raw.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task Tiff_pages_are_served_as_a_browser_format()
    {
        var bookId = await FirstBookAsync("Beta");
        using var client = server.Admin();
        using var page = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/2", Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains(page.Content.Headers.ContentType?.MediaType, new[] { "image/jpeg", "image/png" });
        var image = Image.Identify(await page.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal((120, 180), (image.Width, image.Height));
    }

    [Fact]
    public async Task Pages_answer_304_for_their_ETag()
    {
        var bookId = await FirstBookAsync("Alpha Saga");
        using var client = server.Admin();
        using var first = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/1", Ct);
        var cache = first.Headers.CacheControl!;
        Assert.True(cache.Private && cache.MustRevalidate && cache.MaxAge == TimeSpan.Zero, cache.ToString());
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/stripwolf/v1/books/{bookId}/pages/1");
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        using var second = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);

        // The converted variant has its own ETag
        using var converted = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/1?convert=png", Ct);
        Assert.NotEqual(first.Headers.ETag, converted.Headers.ETag);
    }

    [Fact]
    public async Task Page_thumbnails_are_small_jpegs()
    {
        var bookId = await FirstBookAsync("Alpha Saga");
        using var client = server.Admin();
        using var thumbnail = await client.GetAsync($"/api/stripwolf/v1/books/{bookId}/pages/1/thumbnail", Ct);
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        Assert.Equal("image/jpeg", thumbnail.Content.Headers.ContentType?.MediaType);
        var image = Image.Identify(await thumbnail.Content.ReadAsByteArrayAsync(Ct));
        Assert.True(image.Width <= 300 && image.Height <= 300, $"{image.Width}x{image.Height}");
    }

    [Fact]
    public async Task Previous_and_next_books()
    {
        var series = await server.SeriesAsync("Alpha Saga");
        var books = await server.BooksOfAsync(series["id"]!.GetValue<string>());
        var first = books[0]!["id"]!.GetValue<string>();
        var second = books[1]!["id"]!.GetValue<string>();
        using var client = server.Admin();

        Assert.Equal(second, (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{first}/next", Ct)))["id"]!.GetValue<string>());
        Assert.Equal(first, (await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/books/{second}/previous", Ct)))["id"]!.GetValue<string>());
        using var none = await client.GetAsync($"/api/stripwolf/v1/books/{first}/previous", Ct);
        Assert.Equal(HttpStatusCode.NotFound, none.StatusCode);
    }

    [Fact]
    public async Task Collections_from_ComicInfo_series_group()
    {
        var series = await server.SeriesAsync("Alpha Saga");
        using var client = server.Admin();
        var collections = await TestServer.JsonAsync(await client.GetAsync($"/api/stripwolf/v1/series/{series["id"]!.GetValue<string>()}/collections", Ct));
        Assert.Equal("Wolf Universe", Assert.Single(collections.AsArray())!["name"]!.GetValue<string>());
    }
}
