using StripWolf.Server.Application.Persistence;
using StripWolf.Server.Persistence.Repositories;

namespace StripWolf.Server.Tests.Data;

/// <summary>Rules of filling a book from a catalogue record (docs/isbn-lookup.md)</summary>
public class IsbnLookupDataTests
{
    [Theory]
    [InlineData("Die Legende der Drachenritter", "Drachenritter", true)]
    [InlineData("Die Legende der Drachenritter", "Die Legende der Drachenritter", true)]
    [InlineData("Spirou & Fantasio", "spirou & fantasio", true)]
    [InlineData("Die große Asterix-Comic-Kollektion", "Asterix", false)]
    [InlineData("Asterix", "Asterix der Gallier", false)]
    [InlineData("Thorgal", "Die Welten von Thorgal", false)]
    [InlineData("Hachette Comic-Kollektion", "Thorgal", false)]
    [InlineData(null, "Thorgal", false)]
    [InlineData("XO", "XO", true)]
    [InlineData("XO", "XOR", false)]
    public void Catalogue_series_must_match_the_book_series(string? catalogue, string series, bool same) =>
        Assert.Equal(same, IsbnLookupRepository.SameSeries(catalogue, series));

    [Theory]
    [InlineData("title:KB,authors:KB,links:KB", "", "title:KB,authors:KB,links:KB")]
    [InlineData("title:KB,links:KB", "summary:OPENLIBRARY,links:KB+OPENLIBRARY", "title:KB,summary:OPENLIBRARY,links:KB+OPENLIBRARY")]
    [InlineData("", "title:DNB", "title:DNB")]
    public void A_new_lookup_keeps_where_earlier_values_came_from(string earlier, string now, string expected) =>
        Assert.Equal(expected, IsbnLookupRepository.MergeFields(earlier, now));
}
