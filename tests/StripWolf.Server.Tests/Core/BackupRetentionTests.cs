using StripWolf.Server.Application.Backups;
using StripWolf.Server.Recovery;

namespace StripWolf.Server.Tests.Core;

/// <summary>Which backups are kept (docs/backup.md, "Retention") and the backup file names</summary>
public class BackupRetentionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static BackupEntry Entry(TimeSpan age, string reason = BackupReasons.Scheduled, long? books = 1000) =>
        new(BackupArchive.FileName(Now - age, reason), Now - age, reason, books);

    [Fact]
    public void Every_backup_of_the_last_day_then_one_per_day_week_and_month()
    {
        // every 6 hours for 400 days
        var backups = Enumerable.Range(0, 400 * 4).Select(i => Entry(TimeSpan.FromHours(6 * i))).ToList();
        var plan = BackupRetention.Plan(backups, Now, new BackupSettings());
        var kept = backups.Where(b => !plan.Delete.Contains(b.Name)).ToList();

        Assert.All(backups.Where(b => Now - b.Created < TimeSpan.FromHours(24)), b => Assert.Contains(b, kept));
        // 4 of the last day, 7 days, 5 weeks, 6 calendar months overlap: well under 25 files, the oldest from 6 months back
        Assert.InRange(kept.Count, 15, 25);
        Assert.InRange((Now - kept.Min(b => b.Created)).TotalDays, 130, 190);
        Assert.Null(plan.Protected);
        Assert.Empty(plan.Suspicious);
    }

    [Fact]
    public void An_emptied_database_cannot_rotate_the_last_normal_backup_away()
    {
        var normal = Entry(TimeSpan.FromDays(3), books: 10_701);
        // after the wipe: a backup every hour with no books, more than the retention keeps
        var wiped = Enumerable.Range(0, 40).Select(i => Entry(TimeSpan.FromHours(i), books: 0)).ToList();
        var settings = new BackupSettings { KeepHours = 0, KeepDays = 1, KeepWeeks = 0, KeepMonths = 0 };
        var plan = BackupRetention.Plan([.. wiped, normal], Now, settings);

        Assert.DoesNotContain(normal.Name, plan.Delete);
        Assert.Equal(normal.Name, plan.Protected);
        Assert.Contains(wiped.Last().Name, plan.Suspicious);
    }

    [Fact]
    public void Upgrade_backups_keep_the_newest_few_safety_backups_two_weeks_and_uploads_always()
    {
        var upgrades = Enumerable.Range(0, 6).Select(i => Entry(TimeSpan.FromHours(i + 1), BackupReasons.Upgrade)).ToList();
        var oldSafety = Entry(TimeSpan.FromDays(20), BackupReasons.BeforeDelete);
        var newSafety = Entry(TimeSpan.FromDays(2), BackupReasons.BeforeRestore);
        var upload = Entry(TimeSpan.FromDays(900), BackupReasons.Uploaded);
        var plan = BackupRetention.Plan([.. upgrades, oldSafety, newSafety, upload], Now, new BackupSettings { KeepUpgrades = 3 });

        Assert.Equal(upgrades.Skip(3).Select(u => u.Name).Order(StringComparer.Ordinal), plan.Delete.Where(n => n.Contains("upgrade")).Order(StringComparer.Ordinal));
        Assert.Contains(oldSafety.Name, plan.Delete);
        Assert.DoesNotContain(newSafety.Name, plan.Delete);
        Assert.DoesNotContain(upload.Name, plan.Delete);
    }

    [Fact]
    public void The_newest_backup_is_never_deleted()
    {
        var only = Entry(TimeSpan.FromDays(400));
        var plan = BackupRetention.Plan([only], Now, new BackupSettings { KeepHours = 0, KeepDays = 0, KeepWeeks = 0, KeepMonths = 0 });
        Assert.Empty(plan.Delete);
    }

    [Theory]
    [InlineData("stripwolf-backup-20261215-030000-scheduled.zip", true)]
    [InlineData("stripwolf-backup-20261215-030000-before-restore.zip", true)]
    [InlineData("stripwolf-backup-20261215-030000-other.zip", false)]
    [InlineData("stripwolf-backup-20261315-030000-manual.zip", false)]
    [InlineData("../stripwolf-backup-20261215-030000-manual.zip", false)]
    [InlineData("stripwolf-backup-20261215-030000-manual.zip/..", false)]
    [InlineData("stripwolf.db", false)]
    public void Only_backup_file_names_are_accepted(string name, bool valid)
    {
        Assert.Equal(valid, BackupArchive.TryParseName(name, out _, out _));
    }

    [Fact]
    public void A_name_carries_the_time_and_the_reason()
    {
        var name = BackupArchive.FileName(Now, BackupReasons.BeforeDelete);
        Assert.Equal("stripwolf-backup-20261215-120000-before-delete.zip", name);
        Assert.True(BackupArchive.TryParseName(name, out var created, out var reason));
        Assert.Equal(Now, created);
        Assert.Equal(BackupReasons.BeforeDelete, reason);
    }

    [Fact]
    public void The_recovery_page_has_every_text_in_every_language()
    {
        foreach (var (language, texts) in RecoveryTexts.All)
        {
            foreach (var key in RecoveryTexts.Keys)
            {
                Assert.True(texts.TryGetValue(key, out var text) && text.Length > 0, $"{language}: {key}");
            }
            Assert.Equal(RecoveryTexts.Keys.Length, texts.Count);
        }
        Assert.Equal("de", RecoveryTexts.Language(RecoveryTexts.For("de-DE,de;q=0.9,en;q=0.8")));
        Assert.Equal("nl", RecoveryTexts.Language(RecoveryTexts.For("nl")));
        Assert.Equal("en", RecoveryTexts.Language(RecoveryTexts.For("fr-FR")));
    }
}
