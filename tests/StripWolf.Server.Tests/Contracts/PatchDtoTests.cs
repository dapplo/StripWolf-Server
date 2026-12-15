using System.Text.Json;
using StripWolf.Server.Contracts.Admin;
using StripWolf.Server.Contracts.Json;
using StripWolf.Server.Contracts.Komga;

namespace StripWolf.Server.Tests.Contracts;

/// <summary>PATCH bodies distinguish an absent field from an explicit null</summary>
public class PatchDtoTests
{
    [Fact]
    public void Absent_null_and_value_are_distinguished()
    {
        var patch = JsonSerializer.Deserialize("""{"title":"New","ageRating":null,"genres":["a","b"],"readingDirection":"right_to_left"}""",
            KomgaJsonContext.Default.SeriesMetadataUpdateDto)!;
        Assert.Equal("New", patch.Title);
        Assert.Null(patch.Summary);
        Assert.True(patch.AgeRating.IsSet);
        Assert.Null(patch.AgeRating.Value);
        Assert.False(patch.TotalBookCount.IsSet);
        Assert.Equal(["a", "b"], patch.Genres.Value!);
        Assert.Equal(ReadingDirection.RightToLeft, patch.ReadingDirection.Value);
        Assert.False(patch.Tags.IsSet);
    }

    [Fact]
    public void Book_patch_with_nested_lists_and_dates()
    {
        var patch = JsonSerializer.Deserialize("""
            {"summary":null,"releaseDate":"2020-02-29","authors":[{"name":"A","role":"writer"}],"links":null,"isbn":"978-3-16-148410-0"}
            """, KomgaJsonContext.Default.BookMetadataUpdateDto)!;
        Assert.True(patch.Summary.IsSet);
        Assert.Null(patch.Summary.Value);
        Assert.Equal(new DateOnly(2020, 2, 29), patch.ReleaseDate.Value);
        Assert.Equal("A", patch.Authors.Value![0].Name);
        Assert.True(patch.Links.IsSet);
        Assert.Null(patch.Links.Value);
        Assert.False(patch.Tags.IsSet);
    }

    [Fact]
    public void Unset_fields_are_omitted_when_a_client_serializes_a_patch()
    {
        var json = JsonSerializer.Serialize(new SeriesMetadataUpdateDto { AgeRating = new Optional<int?>(null), Genres = new Optional<IReadOnlyList<string>?>(["x"]) },
            KomgaJsonContext.Default.SeriesMetadataUpdateDto);
        Assert.Contains("\"ageRating\":null", json);
        Assert.Contains("\"genres\":[\"x\"]", json);
        Assert.DoesNotContain("\"totalBookCount\":", json);
        Assert.DoesNotContain("\"links\":", json);
    }

    [Fact]
    public void Invalid_enum_or_date_is_rejected()
    {
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize("""{"status":"BOGUS"}""", KomgaJsonContext.Default.SeriesMetadataUpdateDto));
        Assert.ThrowsAny<JsonException>(() => JsonSerializer.Deserialize("""{"releaseDate":"2020-13-01"}""", KomgaJsonContext.Default.BookMetadataUpdateDto));
    }

    [Theory]
    [InlineData(5, null, true)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData(null, null, false)]
    [InlineData(0, null, false)]
    public void Read_progress_update_validation(int? page, bool? completed, bool valid)
    {
        Assert.Equal(valid, new ReadProgressUpdateDto(page, completed).IsValid());
    }

    [Fact]
    public void Library_patch_optional_fields()
    {
        var patch = JsonSerializer.Deserialize("""{"oneshotsDirectory":null,"hashFiles":false}""", AdminJsonContext.Default.LibraryUpdateDto)!;
        Assert.True(patch.OneshotsDirectory.IsSet);
        Assert.False(patch.ScanDirectoryExclusions.IsSet);
        Assert.False(patch.HashFiles);
        Assert.Null(patch.Name);
    }
}
