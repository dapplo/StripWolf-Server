namespace StripWolf.Server.Application.RemoteSync;

/// <summary>
/// Finds the local book a remote book is by its names, for the same comic in another file: a CBR here and a CBZ there, another
/// scan (docs/imports.md, "The same comic in another file"). Two books are the same when their series, number and title agree. The
/// title decides between the languages of one series ("Azimut 1" is another book in Dutch than in German), so a book whose title
/// is known only on one side is not matched, and one without a title only in a library that is not in another language.
/// </summary>
public sealed class LocalBookNames
{
    private readonly Dictionary<string, List<(LocalBookName Book, BookName Name)>> _bySeries = new(StringComparer.Ordinal);

    public LocalBookNames(IEnumerable<LocalBookName> books)
    {
        foreach (var book in books)
        {
            var name = new BookName(book.FileName, book.Title, book.Oneshot ? [] : [book.SeriesTitle, book.SeriesFolder]);
            foreach (var key in name.SeriesKeys)
            {
                if (!_bySeries.TryGetValue(key, out var list))
                {
                    _bySeries[key] = list = [];
                }
                list.Add((book, name));
            }
        }
    }

    /// <summary>The local book with the series, number and title of <paramref name="remote"/>, null when there is none</summary>
    /// <param name="remote">The remote book</param>
    /// <param name="otherLanguage">
    /// The local libraries in another language than the remote book's library: a series and a number without a title are the same in
    /// every language, so they do not match there
    /// </param>
    public LocalBookName? Find(RemoteBook remote, IReadOnlySet<string> otherLanguage)
    {
        var name = NameOf(remote);
        LocalBookName? untitled = null;
        foreach (var key in name.SeriesKeys)
        {
            foreach (var (book, local) in _bySeries.GetValueOrDefault(key) ?? [])
            {
                switch (Compare(name, local))
                {
                    case Match.Title:
                        return book;
                    case Match.NumberOnly when !otherLanguage.Contains(book.LibraryId):
                        untitled ??= book;
                        break;
                }
            }
        }
        return untitled;
    }

    /// <summary>
    /// Whether a local book can match one of <paramref name="remotes"/> at all: its names mention one of their series. Cheap, so that
    /// only the few books that can match are read closely.
    /// </summary>
    public static Func<LocalBookName, bool> Candidates(IEnumerable<RemoteBook> remotes)
    {
        var keys = remotes.SelectMany(remote => NameOf(remote).SeriesKeys).ToHashSet(StringComparer.Ordinal);
        return book =>
        {
            var names = $" {RemoteSyncMatching.Key(book.SeriesTitle)} | {RemoteSyncMatching.Key(book.SeriesFolder)} | {NamingRules.FitsMost.Fold(book.FileName)} ";
            return keys.Any(key => names.Contains($" {key} ", StringComparison.Ordinal));
        };
    }

    private static BookName NameOf(RemoteBook remote) => new(remote.FileName, remote.Title, remote.Oneshot ? [] : [remote.SeriesTitle, remote.Folder]);

    private enum Match
    {
        None,

        /// <summary>The same number of the same series, neither file name has a title</summary>
        NumberOnly,

        /// <summary>The same title, and no different number</summary>
        Title,
    }

    /// <summary>Compares two books that share a series name</summary>
    private static Match Compare(BookName a, BookName b)
    {
        if (a.Number is not null && b.Number is not null && a.Number != b.Number)
        {
            return Match.None;
        }
        var sameNumber = a.Number is not null && b.Number is not null;
        if (a.Titles.Any(title => b.Titles.Any(other => SameTitle(title, other, sameNumber))))
        {
            return Match.Title;
        }
        if (a.FileName == b.FileName)
        {
            return Match.NumberOnly;
        }
        if (a.Titles.Count > 0 && b.Titles.Count > 0)
        {
            return Match.None;
        }
        // without titles in the file names (one server may know a title from a catalogue) these must name the same series ("Assassin's Creed - Locus 1" lies in the folder "Assassin's
        // Creed" but is not its number 1), and no different year ("Batman 1" of 2011 and of 2016)
        return sameNumber && !a.FileHasTitle && !b.FileHasTitle
            && (a.FileSeries is null || b.FileSeries is null || a.FileSeries == b.FileSeries)
            && (a.Year is null || b.Year is null || Math.Abs(a.Year.Value - b.Year.Value) <= 1)
            ? Match.NumberOnly
            : Match.None;
    }

    /// <summary>
    /// Whether two folded titles are one title: the same words but for typing errors, or (with the same number) one being the other
    /// with something added
    /// </summary>
    private static bool SameTitle(string a, string b, bool sameNumber)
    {
        if (a == b)
        {
            return true;
        }
        if (sameNumber && ($" {a} ".Contains($" {b} ", StringComparison.Ordinal) || $" {b} ".Contains($" {a} ", StringComparison.Ordinal)))
        {
            return true;
        }
        var words = a.Split(' ');
        var others = b.Split(' ');
        return words.Length == others.Length && words.Zip(others).All(pair => SameWord(pair.First, pair.Second));
    }

    /// <summary>
    /// Whether two words are one but for a typing error ("Laguna", "Lagune"). Articles count as the same ("The" in one title, "De" in
    /// the other), numbers never do ("Part 1" and "Part 2", "II" and "III").
    /// </summary>
    private static bool SameWord(string a, string b)
    {
        if (a == b)
        {
            return true;
        }
        if (Articles.Contains(a) && Articles.Contains(b))
        {
            return true;
        }
        return !a.Any(char.IsAsciiDigit) && !b.Any(char.IsAsciiDigit) && Distance(a, b) <= Math.Max(a.Length, b.Length) / 5;
    }

    internal static readonly HashSet<string> Articles = new(StringComparer.Ordinal) { "the", "de", "het", "der", "die", "das", "le", "la", "les" };

    /// <summary>Levenshtein distance: the letters to insert, delete or replace to turn one text into the other</summary>
    private static int Distance(string a, string b)
    {
        var previous = Enumerable.Range(0, b.Length + 1).ToArray();
        var current = new int[b.Length + 1];
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                current[j] = Math.Min(Math.Min(current[j - 1], previous[j]) + 1, previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }

    /// <summary>
    /// What the names of a book say, folded to compare. The number comes from the file name alone: the number a server lists can be
    /// just the position in its series.
    /// </summary>
    private sealed class BookName
    {
        public BookName(string fileName, string title, string?[] series)
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var parsed = BookNameParser.Parse(stem);
            FileName = NamingRules.FitsMost.Fold(stem);
            Number = parsed.Number?.ToLowerInvariant();
            Year = parsed.Year;
            FileSeries = RemoteSyncMatching.Key(parsed.Series) is { Length: > 0 } fileSeries ? fileSeries : null;
            // a file name without a number is the title of a one-shot, or of a book in its series
            var fileTitle = parsed.Number is null ? parsed.CleanName : parsed.Title;
            SeriesKeys = series.Select(RemoteSyncMatching.Key).Append(FileSeries ?? "").Where(key => key.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            var known = SeriesKeys.SelectMany(key => key.Split(' ')).ToHashSet(StringComparer.Ordinal);
            if (SeriesKeys.Count == 0 && RemoteSyncMatching.Key(fileTitle) is { Length: > 0 } own)
            {
                // a one-shot is found by its title
                SeriesKeys = [own];
            }
            var titles = new List<string>();
            Add(fileTitle);
            FileHasTitle = titles.Count > 0;
            // a server's title is often just the file name
            if (NamingRules.FitsMost.Fold(title) is var listed && listed != FileName && listed != NamingRules.FitsMost.Fold(parsed.CleanName))
            {
                Add(title);
            }
            Titles = titles;

            void Add(string? text)
            {
                var folded = NamingRules.FitsMost.Fold(text ?? "");
                // "Deel 1" or the series' own name says nothing the series and number do not
                if (folded.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(word => !word.All(char.IsAsciiDigit) && !NamingRules.FitsMost.IsNumberWord(word) && !known.Contains(word))
                    && !titles.Contains(folded))
                {
                    titles.Add(folded);
                }
            }
        }

        public List<string> SeriesKeys { get; }

        /// <summary>The whole file name without its ending</summary>
        public string FileName { get; }

        /// <summary>The series the file name gives, null when it gives none</summary>
        public string? FileSeries { get; }

        public string? Number { get; }

        public int? Year { get; }

        /// <summary>Whether the file name has one of <see cref="Titles"/></summary>
        public bool FileHasTitle { get; }

        /// <summary>The titles that tell the book apart from others of its series; empty when it has none</summary>
        public List<string> Titles { get; }
    }
}
