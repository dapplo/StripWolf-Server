using System.Globalization;

namespace StripWolf.Server.Application.Backups;

/// <summary>A backup as the retention sees it</summary>
/// <param name="Name">File name</param>
/// <param name="Created">When it was taken</param>
/// <param name="Reason">One of <see cref="BackupReasons"/></param>
/// <param name="Books">Books in it, null when its manifest could not be read</param>
public sealed record BackupEntry(string Name, DateTimeOffset Created, string Reason, long? Books);

/// <summary>What the retention decided</summary>
/// <param name="Delete">Backups to delete</param>
/// <param name="Protected">The newest backup that still looks normal while newer ones hold far fewer books (never deleted), or null</param>
/// <param name="Suspicious">Backups with less than half the books of the backup before them (a wiped or emptied database)</param>
public sealed record RetentionPlan(IReadOnlyList<string> Delete, string? Protected, IReadOnlySet<string> Suspicious);

/// <summary>
/// Which backups to keep (docs/backup.md): scheduled and manual ones by age (every one of the last hours, then one per day, week and
/// month), the newest few upgrade backups, the backups made before a deletion or a restore for two weeks, uploaded ones always. The
/// newest backup overall is never deleted, and neither is the newest one that looks normal when newer ones suddenly hold far fewer
/// books, so a wiped database cannot rotate the good backups away.
/// </summary>
public static class BackupRetention
{
    /// <summary>How long backups made before a deletion or a restore are kept</summary>
    public static readonly TimeSpan SafetyBackupDays = TimeSpan.FromDays(14);

    public static RetentionPlan Plan(IReadOnlyList<BackupEntry> backups, DateTimeOffset now, BackupSettings settings)
    {
        var newestFirst = backups.OrderByDescending(b => b.Created).ThenBy(b => b.Name, StringComparer.Ordinal).ToList();
        var keep = new HashSet<string>(StringComparer.Ordinal);
        if (newestFirst.Count > 0)
        {
            keep.Add(newestFirst[0].Name);
        }

        // scheduled and manual: grandfather-father-son
        var regular = newestFirst.Where(b => b.Reason is BackupReasons.Scheduled or BackupReasons.Manual).ToList();
        var recent = TimeSpan.FromHours(Math.Max(0, settings.KeepHours));
        foreach (var backup in regular.Where(b => now - b.Created < recent))
        {
            keep.Add(backup.Name);
        }
        KeepNewestPerPeriod(regular, Math.Max(0, settings.KeepDays), b => b.Created.UtcDateTime.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), keep);
        KeepNewestPerPeriod(regular, Math.Max(0, settings.KeepWeeks), b => WeekOf(b.Created), keep);
        KeepNewestPerPeriod(regular, Math.Max(0, settings.KeepMonths), b => b.Created.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture), keep);

        foreach (var backup in newestFirst.Where(b => b.Reason == BackupReasons.Upgrade).Take(Math.Max(0, settings.KeepUpgrades)))
        {
            keep.Add(backup.Name);
        }
        foreach (var backup in newestFirst.Where(b => b.Reason is BackupReasons.BeforeDelete or BackupReasons.BeforeRestore && now - b.Created < SafetyBackupDays))
        {
            keep.Add(backup.Name);
        }
        foreach (var backup in newestFirst.Where(b => b.Reason == BackupReasons.Uploaded))
        {
            keep.Add(backup.Name);
        }

        // the guard against backing up a disaster
        var suspicious = new HashSet<string>(StringComparer.Ordinal);
        var known = newestFirst.Where(b => b.Books is not null).ToList();
        for (var i = 0; i < known.Count - 1; i++)
        {
            if (known[i].Books * 2 < known[i + 1].Books)
            {
                suspicious.Add(known[i].Name);
            }
        }
        string? protectedName = null;
        if (known.Count > 0)
        {
            var most = known.Max(b => b.Books!.Value);
            var normal = known.FirstOrDefault(b => b.Books!.Value * 2 >= most);
            if (normal is not null && !ReferenceEquals(normal, known[0]))
            {
                protectedName = normal.Name;
                keep.Add(normal.Name);
            }
        }
        var delete = newestFirst.Where(b => !keep.Contains(b.Name)).Select(b => b.Name).ToList();
        return new RetentionPlan(delete, protectedName, suspicious);
    }

    private static void KeepNewestPerPeriod(List<BackupEntry> newestFirst, int periods, Func<BackupEntry, string> period, HashSet<string> keep)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var backup in newestFirst)
        {
            if (seen.Count >= periods && !seen.Contains(period(backup)))
            {
                break;
            }
            if (seen.Add(period(backup)))
            {
                keep.Add(backup.Name);
            }
        }
    }

    private static string WeekOf(DateTimeOffset time)
    {
        var date = time.UtcDateTime;
        return ISOWeek.GetYear(date).ToString(CultureInfo.InvariantCulture) + "-W" + ISOWeek.GetWeekOfYear(date).ToString("00", CultureInfo.InvariantCulture);
    }
}
