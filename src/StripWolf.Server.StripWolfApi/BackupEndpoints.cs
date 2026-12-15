using Microsoft.AspNetCore.Http.Features;
using StripWolf.Server.Application.Backups;

namespace StripWolf.Server.StripWolfApi;

/// <summary>
/// Backups of the database for admins (docs/stripwolf-api.md, "Backups", docs/backup.md): <c>GET admin/backups</c> (the overview),
/// <c>POST admin/backups</c> (back up now), <c>POST admin/backups/check</c> (check the database now), <c>POST admin/backups/upload</c>
/// (store a backup file), <c>GET admin/backups/{name}/download</c>, <c>DELETE admin/backups/{name}</c> and
/// <c>POST admin/backups/{name}/restore</c> (restarts the server on that backup)
/// </summary>
public static class BackupEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(Api.AdminPrefix + "/backups").RequireAuthorization(Policies.Admin);

        group.MapGet("", async (HttpContext context, BackupService backups, IDatabaseBackups database, StripWolfOptions options) =>
        {
            var list = backups.List();
            var restore = await backups.LastRestoreAsync(context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.Ok(new BackupOverviewDto(
                options.Backup.Enabled,
                Math.Clamp(options.Backup.IntervalHours, 1, 24),
                backups.Folder,
                context.RequestServices.GetRequiredService<ServerPaths>().DataPath,
                backups.SameDiskAsData,
                backups.AvailableBytes == long.MaxValue ? -1 : backups.AvailableBytes,
                list.Sum(b => b.Bytes),
                backups.Running is { } running ? new BackupRunDto(running.Reason, running.Started.UtcDateTime) : null,
                backups.LastResult is { } result ? new BackupResultDto(result.Time.UtcDateTime, result.Reason, result.Name, result.Error) : null,
                backups.LastCheck is { } check ? new DatabaseCheckDto(check.Time.UtcDateTime, check.Problem) : null,
                backups.Damage is { } damage ? new DatabaseDamageDto(damage.Since.UtcDateTime, damage.Message) : null,
                restore is null ? null : new RestoreRecordDto(restore.BackupName, restore.BackupCreated.UtcDateTime, restore.Restored.UtcDateTime),
                [.. list.Select(b => ToDto(b, database.LatestSchemaVersion))]));
        });

        group.MapPost("", (BackupService backups) =>
            backups.Start(BackupReasons.Manual) ? Results.Accepted() : throw new ServiceException(ServiceError.Conflict, "A backup is running"));

        group.MapPost("/check", async (HttpContext context, BackupService backups) =>
        {
            var check = await backups.CheckAsync(context.RequestAborted);
            return TypedResults.Ok(new DatabaseCheckDto(check.Time.UtcDateTime, check.Problem));
        });

        group.MapPost("/upload", async (HttpContext context, BackupService backups, IDatabaseBackups database) =>
        {
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = BackupService.MaxUploadBytes;
            }
            var stored = await backups.StoreUploadAsync(context.Request.Body, context.RequestAborted);
            return TypedResults.Ok(ToDto(stored, database.LatestSchemaVersion));
        }).RequirePasswordOrSession();

        // A backup holds the server secret and the password hashes, and a restored one replaces the users: like the other steps
        // that hand out accounts, download, upload, restore and delete need the password or a browser session, not an API key
        group.MapGet("/{name}/download", (string name, HttpContext context, BackupService backups) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return TypedResults.PhysicalFile(backups.PathOf(name), "application/zip", name, enableRangeProcessing: true);
        }).RequirePasswordOrSession();

        group.MapDelete("/{name}", (string name, BackupService backups) =>
        {
            backups.Delete(name);
            return TypedResults.NoContent();
        }).RequirePasswordOrSession();

        group.MapPost("/{name}/restore", async (string name, HttpContext context, BackupService backups) =>
        {
            await backups.RequestRestoreAsync(name, context.RequestAborted);
            return TypedResults.Accepted((string?)null);
        }).RequirePasswordOrSession();
    }

    private static BackupDto ToDto(BackupInfo backup, int latestSchemaVersion)
    {
        var manifest = backup.Manifest;
        return new BackupDto(backup.Name, backup.Created.UtcDateTime, backup.Reason, backup.Bytes, manifest?.ServerVersion, manifest?.PreviousVersion,
            manifest?.Counts is { } c ? new BackupCountsDto(c.Libraries, c.Series, c.Books, c.Users, c.ReadProgress, c.Collections, c.ReadLists) : null,
            manifest is not null && manifest.SchemaVersion <= latestSchemaVersion, backup.Suspicious, backup.Protected);
    }
}
