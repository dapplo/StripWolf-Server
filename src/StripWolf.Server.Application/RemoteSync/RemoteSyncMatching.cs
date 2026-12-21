namespace StripWolf.Server.Application.RemoteSync;

/// <summary>
/// Name matching for the remote sync (docs/remote-sync.md): which local library a remote library suggests (the same name, or the
/// same language), and which local series a remote series is (the same title or folder name, ignoring case, accents, punctuation and
/// collection status tags like "(ic) 1-12").
/// </summary>
public static class RemoteSyncMatching
{
    /// <summary>Words that name a language in a library name, grouped by language (in German, English, French and Dutch)</summary>
    private static readonly string[][] Languages =
    [
        ["nederlands", "nederlandse", "nederlandstalig", "dutch", "niederlandisch", "neerlandais", "nl", "vlaams", "flemish"],
        ["english", "englisch", "engels", "anglais", "en"],
        ["deutsch", "deutsche", "german", "duits", "allemand", "de"],
        ["francais", "french", "franzosisch", "frans", "fr"],
        ["espanol", "spanish", "spanisch", "spaans", "espagnol", "es"],
        ["italiano", "italian", "italienisch", "italiaans", "italien", "it"],
    ];

    /// <summary>A key to compare names: lower case, no accents, punctuation as single spaces, status tags dropped</summary>
    public static string Key(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "" : NamingRules.FitsMost.Fold(SeriesNameChooser.WithoutStatusTags(name.Trim())).Trim();

    /// <summary>
    /// The local library a remote library should go to: the one of the same name, else the one of the same language; null when none
    /// or several fit. Only <paramref name="targets"/> (libraries that can take copies) are considered.
    /// </summary>
    public static string? SuggestLibrary(string remoteName, IReadOnlyList<(string Id, string Name)> targets)
    {
        var key = Key(remoteName);
        if (key.Length == 0)
        {
            return null;
        }
        var same = targets.Where(target => Key(target.Name) == key).ToList();
        if (same.Count == 1)
        {
            return same[0].Id;
        }
        if (Language(key) is not { } language)
        {
            return null;
        }
        var sameLanguage = targets.Where(target => Language(Key(target.Name)) == language).ToList();
        return sameLanguage.Count == 1 ? sameLanguage[0].Id : null;
    }

    /// <summary>The local libraries whose names say another language than the remote library's; none when that says no language</summary>
    public static HashSet<string> InOtherLanguage(string? remoteName, IEnumerable<Library> libraries) =>
        Language(Key(remoteName)) is { } language
            ? libraries.Where(library => Language(Key(library.Name)) is { } local && local != language).Select(library => library.Id).ToHashSet(StringComparer.Ordinal)
            : [];

    /// <summary>The language group a name mentions (index into <see cref="Languages"/>), null: none or more than one</summary>
    private static int? Language(string key)
    {
        var words = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int? found = null;
        for (var i = 0; i < Languages.Length; i++)
        {
            if (words.Any(word => Languages[i].Contains(word, StringComparer.Ordinal)))
            {
                if (found is not null)
                {
                    return null;
                }
                found = i;
            }
        }
        return found;
    }

    /// <summary>Local series by their keys (title and folder name), to find the ones a remote series matches</summary>
    public sealed class SeriesIndex
    {
        private readonly Dictionary<string, List<LocalSeriesEntry>> _byKey = new(StringComparer.Ordinal);

        public SeriesIndex(IEnumerable<LocalSeriesEntry> series)
        {
            foreach (var entry in series)
            {
                foreach (var key in new[] { Key(entry.Title), Key(entry.Name) }.Where(key => key.Length > 0).Distinct(StringComparer.Ordinal))
                {
                    if (!_byKey.TryGetValue(key, out var list))
                    {
                        _byKey[key] = list = [];
                    }
                    list.Add(entry);
                }
            }
        }

        /// <summary>The local series whose title or folder name matches the remote title or folder name, each once, by id</summary>
        public List<LocalSeriesEntry> Find(string title, string? folder)
        {
            var found = new Dictionary<string, LocalSeriesEntry>(StringComparer.Ordinal);
            foreach (var key in new[] { Key(title), Key(folder) }.Where(key => key.Length > 0))
            {
                if (_byKey.TryGetValue(key, out var list))
                {
                    foreach (var entry in list)
                    {
                        found.TryAdd(entry.Id, entry);
                    }
                }
            }
            return found.Values.OrderBy(entry => entry.Id, StringComparer.Ordinal).ToList();
        }
    }
}
