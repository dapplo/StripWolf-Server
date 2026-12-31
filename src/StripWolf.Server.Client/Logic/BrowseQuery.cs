using System.Text;

namespace StripWolf.Server.Client.Logic;

/// <summary>The series browser's state as it is kept in the URL query (so back/forward and links work)</summary>
public sealed record BrowseQuery
{
    public string Sort { get; init; } = "title";
    public bool Descending { get; init; }
    public IReadOnlyList<string> ReadStatus { get; init; } = [];
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<string> Tags { get; init; } = [];
    public IReadOnlyList<string> Publishers { get; init; } = [];
    public IReadOnlyList<string> Languages { get; init; } = [];
    public IReadOnlyList<string> AgeRatings { get; init; } = [];
    /// <summary>Series labels (Komga's sharing labels)</summary>
    public IReadOnlyList<string> Labels { get; init; } = [];
    /// <summary>Only series whose sort title starts with this letter ('#': with none of A to Z)</summary>
    public string? Letter { get; init; }

    /// <summary>Browsing by folder: only series directly in this folder ("" for the library folder); null: every series of the library</summary>
    public string? Folder { get; init; }

    /// <summary>Sort keys shown in the UI and their Komga sort property</summary>
    public static readonly (string Key, string Property)[] Sorts =
    [
        ("title", "metadata.titleSort"),
        ("added", "createdDate"),
        ("updated", "lastModifiedDate"),
        ("release", "booksMetadata.releaseDate"),
        ("books", "booksCount"),
    ];

    public static readonly string[] ReadStatuses = ["UNREAD", "IN_PROGRESS", "READ"];

    public string KomgaSort
    {
        get
        {
            var property = Sorts.FirstOrDefault(s => s.Key == Sort).Property ?? "metadata.titleSort";
            return property + (Descending ? ",desc" : ",asc");
        }
    }

    public bool HasFilters => ReadStatus.Count + Genres.Count + Tags.Count + Publishers.Count + Languages.Count + AgeRatings.Count + Labels.Count > 0 || Letter is not null;

    public int FilterCount => ReadStatus.Count + Genres.Count + Tags.Count + Publishers.Count + Languages.Count + AgeRatings.Count + Labels.Count;

    public static BrowseQuery From(string? sort, string? dir, string[]? read, string[]? genre, string[]? tag, string[]? publisher, string[]? language, string[]? age, string? letter, string[]? label = null, string? folder = null) => new()
    {
        Sort = Sorts.Any(s => s.Key == sort) ? sort! : "title",
        Descending = dir == "desc",
        ReadStatus = Clean(read).Where(r => ReadStatuses.Contains(r)).ToList(),
        Genres = Clean(genre),
        Tags = Clean(tag),
        Publishers = Clean(publisher),
        Languages = Clean(language),
        AgeRatings = Clean(age),
        Labels = Clean(label),
        Letter = letter is { Length: 1 } && Alphabet.Letters.Contains(letter[0]) ? letter : null,
        Folder = folder is { Length: <= 1000 } ? folder : null,
    };

    /// <summary>The query string (without '?'), only non-default values</summary>
    public string ToQueryString()
    {
        var sb = new StringBuilder();
        void Add(string name, string value)
        {
            sb.Append(sb.Length == 0 ? "" : "&").Append(name).Append('=').Append(Uri.EscapeDataString(value));
        }
        if (Sort != "title") Add("sort", Sort);
        if (Descending) Add("dir", "desc");
        foreach (var v in ReadStatus) Add("read", v);
        foreach (var v in Genres) Add("genre", v);
        foreach (var v in Tags) Add("tag", v);
        foreach (var v in Publishers) Add("publisher", v);
        foreach (var v in Languages) Add("language", v);
        foreach (var v in AgeRatings) Add("age", v);
        foreach (var v in Labels) Add("label", v);
        if (Letter is not null) Add("letter", Letter);
        if (Folder is not null) Add("folder", Folder);
        return sb.ToString();
    }

    public BrowseQuery Toggle(string kind, string value)
    {
        static IReadOnlyList<string> Flip(IReadOnlyList<string> list, string v) => list.Contains(v) ? list.Where(x => x != v).ToList() : [.. list, v];
        return kind switch
        {
            "read" => this with { ReadStatus = Flip(ReadStatus, value) },
            "genre" => this with { Genres = Flip(Genres, value) },
            "tag" => this with { Tags = Flip(Tags, value) },
            "publisher" => this with { Publishers = Flip(Publishers, value) },
            "language" => this with { Languages = Flip(Languages, value) },
            "age" => this with { AgeRatings = Flip(AgeRatings, value) },
            "label" => this with { Labels = Flip(Labels, value) },
            _ => this,
        };
    }

    private static List<string> Clean(string[]? values) =>
        values is null ? [] : values.Where(v => !string.IsNullOrWhiteSpace(v) && v.Length <= 200).Distinct().Take(50).ToList();
}
