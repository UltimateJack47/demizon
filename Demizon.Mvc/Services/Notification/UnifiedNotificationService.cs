using Demizon.Common.Configuration;
using Demizon.Core.Services.Notification;
using Demizon.Core.Services.Rehearsal;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Demizon.Mvc.Services.Notification;

/// <summary>
/// Unified background service that handles all notification logic:
/// - "New event" push 1 hour after creation, at any time of day
/// - Rehearsal attendance reminders (5d, 3d, 1d before Friday), from 17:00 local time
/// - Event reminders with intelligent milestone timing (60d, 30d, 14d before event), from 17:00 local time
/// All sending is delegated to <see cref="AttendanceReminderService"/> so admin-triggered and
/// scheduled pushes share the same fan-out + cleanup logic.
/// </summary>
public sealed class UnifiedNotificationService(
    IServiceScopeFactory scopeFactory,
    ILogger<UnifiedNotificationService> logger)
    : BackgroundService
{
    /// <summary>Attendance reminders go out from this local hour on, never at night.</summary>
    private const int ReminderHour = 17;

    // Shortened by tests only.
    internal TimeSpan InitialDelay { get; init; } = TimeSpan.FromSeconds(30);
    internal TimeSpan Period { get; init; } = TimeSpan.FromHours(1);

    // Event milestones in days before event
    private static readonly (int Days, NotificationType Type)[] EventMilestones =
    [
        (60, NotificationType.EventReminder60Days),
        (30, NotificationType.EventReminder30Days),
        (14, NotificationType.EventReminder14Days),
    ];

    // Rehearsal milestones in days before rehearsal
    private static readonly (int Days, NotificationType Type)[] RehearsalMilestones =
    [
        (5, NotificationType.RehearsalReminder5Days),
        (3, NotificationType.RehearsalReminder3Days),
        (1, NotificationType.RehearsalReminder1Day),
    ];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("UnifiedNotificationService started.");

        // Small initial delay to let app fully start
        await Task.Delay(InitialDelay, stoppingToken);

        using var timer = new PeriodicTimer(Period);

        // Run immediately on startup, then every hour
        do
        {
            try
            {
                await RunCheckAsync(DateTime.UtcNow, stoppingToken);
            }
            // Not "ex is not OperationCanceledException": an HTTP timeout is one too, and it would stop the host.
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Error in UnifiedNotificationService check cycle.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <param name="now">UTC.</param>
    internal async Task RunCheckAsync(DateTime now, CancellationToken ct)
    {
        logger.LogInformation("Running notification check at {Time}.", now);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
        var sender = scope.ServiceProvider.GetRequiredService<AttendanceReminderService>();
        var rehearsals = scope.ServiceProvider.GetRequiredService<IRehearsalService>();

        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(
            scope.ServiceProvider.GetRequiredService<IOptions<GoogleCalendarSettings>>().Value.TimeZone);

        await CheckNewEventNotificationsAsync(db, sender, now, ct);

        // A missed hour is caught up by any later run: the same evening, or the next one,
        // because every milestone window spans at least two days.
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(now, timeZone);
        if (localNow.Hour < ReminderHour)
            return;

        await CheckEventMilestoneNotificationsAsync(db, sender, now, timeZone, ct);
        await CheckRehearsalRemindersAsync(db, sender, rehearsals, now, localNow, ct);
    }

    /// <summary>
    /// Send "new event" notification 1 hour after event creation.
    /// </summary>
    private async Task CheckNewEventNotificationsAsync(
        DemizonContext db, AttendanceReminderService sender, DateTime now, CancellationToken ct)
    {
        // Find events created more than 1 hour ago that haven't been notified yet
        // Skip events with DateTime.MinValue CreatedAt (legacy events from before this feature)
        var cutoff = now.AddHours(-1);
        var events = await db.Events
            .Where(e => !e.IsCancelled && e.DateFrom > now
                        && e.CreatedAt != DateTime.MinValue && e.CreatedAt <= cutoff)
            .ToListAsync(ct);

        foreach (var ev in events)
        {
            // Check if already sent
            var alreadySent = await db.SentNotifications
                .AnyAsync(n => n.EventId == ev.Id && n.NotificationType == NotificationType.NewEvent && n.MemberId == null, ct);

            if (alreadySent) continue;

            var title = "Nová akce";
            var body = $"{ev.Name} – {ev.DateFrom:d.M.yyyy}{(ev.Place != null ? $" ({ev.Place})" : "")}";

            await sender.SendToAllMembersAsync(title, body,
                new Dictionary<string, string> { ["eventId"] = ev.Id.ToString() }, ct);

            // Record as broadcast (MemberId = null)
            db.SentNotifications.Add(new SentNotification
            {
                EventId = ev.Id,
                NotificationType = NotificationType.NewEvent,
                SentAt = now,
                MemberId = null,
            });
            await db.SaveChangesAsync(ct);

            logger.LogInformation("Sent 'new event' notification for '{Name}'.", ev.Name);
        }
    }

    /// <summary>
    /// Intelligent milestone-based event reminders (60d, 30d, 14d).
    /// Sends per-member, only to those who haven't filled in attendance for the event and
    /// haven't already been covered by an admin-triggered manual reminder.
    /// Skips milestones that already passed at event creation time.
    /// </summary>
    private async Task CheckEventMilestoneNotificationsAsync(
        DemizonContext db, AttendanceReminderService sender, DateTime now, TimeZoneInfo timeZone,
        CancellationToken ct)
    {
        // Event.DateFrom is local, CreatedAt is UTC. Days are counted between local dates.
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(now, timeZone);
        var futureEvents = await db.Events
            .Where(e => !e.IsCancelled && e.DateFrom > localNow)
            .ToListAsync(ct);

        foreach (var ev in futureEvents)
        {
            var daysUntilEvent = (ev.DateFrom.Date - localNow.Date).TotalDays;
            var createdOn = TimeZoneInfo.ConvertTimeFromUtc(ev.CreatedAt, timeZone).Date;

            foreach (var (milestoneDays, notifType) in EventMilestones)
            {
                // Only trigger if we're within the milestone window
                if (daysUntilEvent > milestoneDays) continue;

                // Find the next smaller milestone to avoid duplicate-range notifications
                var nextSmallerMilestone = EventMilestones
                    .Where(m => m.Days < milestoneDays)
                    .Select(m => (int?)m.Days)
                    .Max() ?? 0;

                if (daysUntilEvent <= nextSmallerMilestone) continue;

                // Intelligent skip: if the event was created when this milestone had already passed, skip it
                var daysFromCreationToEvent = (ev.DateFrom.Date - createdOn).TotalDays;
                if (daysFromCreationToEvent <= milestoneDays)
                {
                    // This milestone was already irrelevant at creation time
                    // But only skip if there's a larger milestone that was also skipped
                    // (i.e., the event was created within this milestone window)
                    // We still want to send if this is the first applicable milestone
                    var largerMilestones = EventMilestones.Where(m => m.Days > milestoneDays).ToList();
                    if (largerMilestones.Count > 0 && daysFromCreationToEvent <= largerMilestones.Min(m => m.Days))
                    {
                        // All larger milestones were also irrelevant, skip this one only if
                        // the "new event" notification effectively covered it
                        continue;
                    }
                }

                // Legacy compat: pre-change runs stored broadcast records (MemberId == null).
                // If one exists for this event+milestone, consider it fully delivered under old rules
                // so we don't re-notify every member per-individually after deploy.
                var broadcastAlreadySent = await db.SentNotifications
                    .AnyAsync(n => n.EventId == ev.Id && n.NotificationType == notifType && n.MemberId == null, ct);
                if (broadcastAlreadySent) continue;

                // Members who already filled in attendance for this event – skip them at every milestone.
                var membersWithAttendance = await db.Attendances
                    .Where(a => a.EventId == ev.Id)
                    .Select(a => a.MemberId)
                    .ToListAsync(ct);

                // Members already covered by this milestone OR by an admin manual trigger.
                // The latter prevents double-spamming right after an admin fires "Doplň si docházku".
                var membersAlreadyNotified = await db.SentNotifications
                    .Where(n => n.EventId == ev.Id
                                && (n.NotificationType == notifType
                                    || n.NotificationType == NotificationType.EventManualReminder)
                                && n.MemberId != null)
                    .Select(n => n.MemberId!.Value)
                    .ToListAsync(ct);

                var membersToNotify = await db.Members
                    .Where(m => !membersWithAttendance.Contains(m.Id)
                                && !membersAlreadyNotified.Contains(m.Id))
                    .Select(m => m.Id)
                    .ToListAsync(ct);

                if (membersToNotify.Count == 0)
                {
                    logger.LogInformation("Milestone '{Type}' for '{Name}' – nobody to notify.",
                        notifType, ev.Name);
                    continue;
                }

                var daysText = milestoneDays switch
                {
                    >= 60 => "2 měsíce",
                    >= 30 => "měsíc",
                    >= 14 => "2 týdny",
                    _ => $"{milestoneDays} dní"
                };

                var title = $"Připomínka akce za {daysText}";
                var body = $"{ev.Name} – {ev.DateFrom:d.M.yyyy}{(ev.Place != null ? $" ({ev.Place})" : "")}";
                var data = new Dictionary<string, string> { ["eventId"] = ev.Id.ToString() };

                foreach (var memberId in membersToNotify)
                {
                    await sender.SendToMemberAsync(memberId, title, body, data, ct);

                    db.SentNotifications.Add(new SentNotification
                    {
                        EventId = ev.Id,
                        NotificationType = notifType,
                        SentAt = now,
                        MemberId = memberId,
                    });
                }

                await db.SaveChangesAsync(ct);

                logger.LogInformation("Sent '{Type}' for '{Name}' to {Count} members without attendance.",
                    notifType, ev.Name, membersToNotify.Count);
            }
        }
    }

    /// <summary>
    /// Rehearsal reminders for members who haven't filled in attendance.
    /// Checks 5d, 3d, 1d before each rehearsal. Cancelled rehearsals are skipped.
    /// </summary>
    private static async Task CheckRehearsalRemindersAsync(
        DemizonContext db, AttendanceReminderService sender, IRehearsalService rehearsals,
        DateTime now, DateTime localNow, CancellationToken ct)
    {
        // Zkoušky v příštích 7 dnech podle společného kalendáře: vícedenní akce
        // a zrušené zkoušky tím přeskočí stejně jako na všech ostatních místech.
        var today = DateOnly.FromDateTime(localNow);
        var rehearsalFridays = (await rehearsals.GetRangeAsync(today, today.AddDays(7), ct))
            // Dohnaná připomínka z předchozího dne nesmí přijít až po začátku zkoušky.
            .Where(r => !r.IsCancelled && r.StartsAt > localNow)
            .Select(r => r.Day)
            .ToList();

        foreach (var friday in rehearsalFridays)
        {
            var daysUntil = (friday - localNow.Date).TotalDays;

            foreach (var (milestoneDays, notifType) in RehearsalMilestones)
            {
                // Check if we're at this milestone (within 1-day window for hourly checks)
                if (daysUntil > milestoneDays || daysUntil < milestoneDays - 1) continue;

                // Find members without attendance for this rehearsal
                var membersWithAttendance = await db.Attendances
                    .Where(a => a.EventId == null && a.Date == friday)
                    .Select(a => a.MemberId)
                    .ToListAsync(ct);

                var membersToNotify = await db.Members
                    .Where(m => !membersWithAttendance.Contains(m.Id))
                    .Select(m => m.Id)
                    .ToListAsync(ct);

                foreach (var memberId in membersToNotify)
                {
                    // Already sent for this milestone, or covered by an admin manual reminder.
                    var alreadySent = await db.SentNotifications
                        .AnyAsync(n => n.MemberId == memberId
                            && n.RehearsalDate == friday
                            && (n.NotificationType == notifType
                                || n.NotificationType == NotificationType.EventManualReminder), ct);

                    if (alreadySent) continue;

                    var title = "Nevyplněná docházka na zkoušku";
                    var body = $"Zkouška {friday:d.M.yyyy} – nezapomeň vyplnit docházku!";
                    var data = new Dictionary<string, string>
                    {
                        ["rehearsalDate"] = friday.ToString("yyyy-MM-dd"),
                    };

                    await sender.SendToMemberAsync(memberId, title, body, data, ct);

                    db.SentNotifications.Add(new SentNotification
                    {
                        MemberId = memberId,
                        RehearsalDate = friday,
                        NotificationType = notifType,
                        SentAt = now,
                    });
                }

                await db.SaveChangesAsync(ct);
            }
        }
    }
}
