using StripWolf.Server.Application.Persistence;

namespace StripWolf.Server.Application.Duplicates;

/// <summary>A series of a <see cref="SameNameSeriesGroup"/></summary>
/// <param name="Folder">Its folder relative to the library folder (or write folder) it lies in, else its full path</param>
/// <param name="Books">Its books that have a number</param>
public sealed record SameNameSeries(string Id, string Title, string Folder, int Books);

/// <summary>Series of one library whose names are the same once folded (the way imports and loose books compare them)</summary>
/// <param name="Name">The name they share (the first series' title)</param>
/// <param name="SharedNumbers">Book numbers more than one of them has (normalized, in order): likely the same books twice</param>
public sealed record SameNameSeriesGroup(string LibraryId, string LibraryName, string Name, IReadOnlyList<SameNameSeries> Series, IReadOnlyList<string> SharedNumbers);

/// <summary>
/// Finds series of a library that share a name (title or folder name, folded like <see cref="ImportPlanner.Key"/>, collection status
/// tags left out): usually a series folder that exists twice. They make imports and loose books unsure (<c>SEVERAL_SERIES</c>).
/// Read-only: the server never merges or deletes anything here.
/// </summary>
public sealed class SameNameSeriesService(IImportRepository imports, ILibraryRepository libraries)
{
    public async Task<List<SameNameSeriesGroup>> ListAsync(string? libraryId, LibraryAccess access, CancellationToken cancellationToken)
    {
        var groups = new List<SameNameSeriesGroup>();
        foreach (var library in (await libraries.ListAsync(access, cancellationToken)).Where(library => libraryId is null || library.Id == libraryId)
            .OrderBy(library => library.Name, StringComparer.OrdinalIgnoreCase))
        {
            var rules = NamingRules.For(library.NamingLanguages);
            var series = (await imports.SeriesAsync(library.Id, cancellationToken)).ToList();
            // series joined when their title or name keys meet (union-find over the keys)
            var parent = Enumerable.Range(0, series.Count).ToArray();
            int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
            var byKey = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < series.Count; i++)
            {
                foreach (var name in new[] { series[i].Candidate.Title, series[i].Candidate.Name })
                {
                    if (ImportPlanner.Key(name, rules) is not { Length: > 0 } key)
                    {
                        continue;
                    }
                    if (byKey.TryGetValue(key, out var other))
                    {
                        parent[Find(i)] = Find(other);
                    }
                    else
                    {
                        byKey[key] = i;
                    }
                }
            }
            foreach (var members in Enumerable.Range(0, series.Count).GroupBy(Find).Where(group => group.Count() > 1))
            {
                var entries = new List<SameNameSeries>();
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var index in members)
                {
                    var (candidate, url) = series[index];
                    var numbers = (await imports.NumbersAsync(candidate.Id, cancellationToken)).Select(ImportPlanner.NormalizeNumber).OfType<string>().ToList();
                    foreach (var number in numbers.Distinct(StringComparer.Ordinal))
                    {
                        counts[number] = counts.GetValueOrDefault(number) + 1;
                    }
                    entries.Add(new SameNameSeries(candidate.Id, candidate.Title, Relative(library, url), numbers.Count));
                }
                var shared = counts.Where(entry => entry.Value > 1).Select(entry => entry.Key)
                    .OrderBy(number => double.TryParse(number, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : double.MaxValue)
                    .ThenBy(number => number, StringComparer.Ordinal)
                    .ToList();
                groups.Add(new SameNameSeriesGroup(library.Id, library.Name, entries[0].Title, entries.OrderBy(entry => entry.Folder, StringComparer.OrdinalIgnoreCase).ToList(), shared));
            }
        }
        return groups.OrderBy(group => group.LibraryName, StringComparer.OrdinalIgnoreCase).ThenBy(group => group.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string Relative(Library library, string url)
    {
        foreach (var folder in new[] { library.Root, library.WritePath })
        {
            if (!string.IsNullOrEmpty(folder) && PathSafety.IsUnder(url, folder))
            {
                return Path.GetRelativePath(folder, url).Replace('\\', '/');
            }
        }
        return url;
    }
}
