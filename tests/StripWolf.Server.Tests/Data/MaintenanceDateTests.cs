namespace StripWolf.Server.Tests.Data;

/// <summary>The daily maintenance counts from its last run, which the database keeps across restarts</summary>
public sealed class MaintenanceDateTests
{
    private static CancellationToken Ct => TestDatabase.Ct;

    [Fact]
    public async Task The_last_maintenance_is_kept_in_the_database()
    {
        await using var db = await TestDatabase.CreateAsync();
        Assert.Null(await db.Database.LastMaintenanceAsync(Ct));

        var at = new DateTimeOffset(2026, 12, 21, 18, 30, 15, TimeSpan.Zero);
        await db.Database.NoteMaintenanceAsync(at, Ct);
        await db.Database.NoteMaintenanceAsync(at.AddDays(1), Ct);

        Assert.Equal(at.AddDays(1), await db.Database.LastMaintenanceAsync(Ct));
    }
}
