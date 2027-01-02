using Demizon.Dal;
using Demizon.Dal.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Demizon.Core.Services.Storage;

/// <summary>
/// Purges stale AuditLog / RefreshToken / SentNotification / ActivityEntry rows and forces a WAL truncate.
/// The hosted service in MVC schedules this hourly on a short-lived scope so checkpoint
/// is not blocked by Blazor Server circuits holding a scoped <see cref="DemizonContext"/>.
/// </summary>
public sealed class DiskMaintenanceService(
    DemizonContext db,
    ILogger<DiskMaintenanceService> logger) : IDiskMaintenanceService
{
    public static readonly TimeSpan AuditLogRetention = TimeSpan.FromDays(90);
    public static readonly TimeSpan SentNotificationRetention = TimeSpan.FromDays(180);
    public static readonly TimeSpan ActivityRetention = TimeSpan.FromDays(30);

    public async Task RunCycleAsync(CancellationToken cancellationToken = default)
    {
        await PurgeAsync(cancellationToken);
        await CheckpointAndVacuumAsync(cancellationToken);
    }

    private async Task PurgeAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        var auditDeleted = await db.AuditLogs
            .Where(a => a.Timestamp < now - AuditLogRetention)
            .ExecuteDeleteAsync(ct);

        // A rotated token stays until it expires, otherwise its reuse would not be recognised.
        var tokensDeleted = await db.RefreshTokens
            .Where(t => (t.IsRevoked && t.RotatedAt == null) || t.ExpiresAt < now)
            .ExecuteDeleteAsync(ct);

        // The "new event" record is the only thing that stops the push from going out again, so it
        // stays as long as its event does (one row per event, deleted together with it).
        var notifDeleted = await db.SentNotifications
            .Where(n => n.SentAt < now - SentNotificationRetention
                        && !(n.NotificationType == NotificationType.NewEvent && n.EventId != null))
            .ExecuteDeleteAsync(ct);

        var activityDeleted = await db.ActivityEntries
            .Where(a => a.At < now - ActivityRetention)
            .ExecuteDeleteAsync(ct);

        if (auditDeleted > 0 || tokensDeleted > 0 || notifDeleted > 0 || activityDeleted > 0)
        {
            logger.LogInformation(
                "Purged {Audit} audit logs, {Tokens} refresh tokens, {Notifs} sent notifications, {Activity} activity entries.",
                auditDeleted, tokensDeleted, notifDeleted, activityDeleted);
        }
    }

    private async Task CheckpointAndVacuumAsync(CancellationToken ct)
    {
        // Reuse the context connection (already opened by purge). Do not Close() —
        // the short-lived DI scope disposes the context, and closing a shared
        // connection (in-memory tests, pooled connections) would drop the DB.
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(ct);

        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // Reclaims free pages only when auto_vacuum=INCREMENTAL is already active
        // on the DB file (requires one-time VACUUM after enabling — see interceptor docs).
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "PRAGMA incremental_vacuum(256);";
            await cmd.ExecuteNonQueryAsync(ct);
        }

        logger.LogInformation("SQLite wal_checkpoint(TRUNCATE) and incremental_vacuum completed.");
    }
}
