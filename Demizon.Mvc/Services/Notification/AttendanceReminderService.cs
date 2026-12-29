using Demizon.Common.Configuration;
using Demizon.Contracts.Notifications;
using Demizon.Core.Services.Attendance;
using Demizon.Core.Services.Notification;
using Demizon.Core.Services.Rehearsal;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Demizon.Mvc.Services.Notification;

/// <summary>
/// Shared push dispatch for both the admin "notify missing attendance" endpoint
/// and <see cref="UnifiedNotificationService"/>. Owns the web push + FCM fan-out primitives
/// so there is a single place that knows how to reach a member (or everyone).
/// </summary>
public sealed class AttendanceReminderService(
    DemizonContext db,
    IPushSubscriptionService subscriptionService,
    WebPushSender webPush,
    FcmService fcm,
    IRehearsalService rehearsals,
    IOptions<GoogleCalendarSettings> calendarOptions,
    ILogger<AttendanceReminderService> logger)
{
    /// <summary>
    /// Admin-triggered reminder for members who don't yet have an attendance record for the event.
    /// Records <see cref="NotificationType.EventManualReminder"/> per notified member so the scheduler
    /// skips them at the next milestone.
    /// </summary>
    public async Task<NotifyMissingAttendanceResult> NotifyMissingAttendanceAsync(
        int eventId, CancellationToken ct = default)
    {
        var ev = await db.Events.FirstOrDefaultAsync(e => e.Id == eventId, ct);
        if (ev is null) return NotifyMissingAttendanceResult.NotFound;
        if (ev.IsCancelled) return NotifyMissingAttendanceResult.Cancelled;

        // Event.DateFrom is local time.
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(calendarOptions.Value.TimeZone);
        if (ev.DateFrom <= TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, timeZone))
            return NotifyMissingAttendanceResult.AlreadyPast;

        var membersWithAttendance = await db.Attendances
            .Where(a => a.EventId == ev.Id)
            .Select(a => a.MemberId)
            .ToListAsync(ct);

        var membersToNotify = await db.Members
            .WhereAttendanceExpected()
            .Where(m => !membersWithAttendance.Contains(m.Id))
            .Select(m => m.Id)
            .ToListAsync(ct);

        if (membersToNotify.Count == 0)
            return NotifyMissingAttendanceResult.Ok(
                new NotifyMissingAttendanceResponse(0, membersWithAttendance.Count, 0));

        var title = "Doplň si docházku";
        var body = $"{ev.Name} – {ev.DateFrom:d.M.yyyy}{(ev.Place != null ? $" ({ev.Place})" : "")}";
        var data = new Dictionary<string, string> { ["eventId"] = ev.Id.ToString() };
        var now = DateTime.UtcNow;
        var actualNotifiedCount = 0;

        foreach (var memberId in membersToNotify)
        {
            var reached = await SendToMemberAsync(memberId, title, body, data, ct);
            if (reached) actualNotifiedCount++;

            db.SentNotifications.Add(new SentNotification
            {
                EventId = ev.Id,
                MemberId = memberId,
                NotificationType = NotificationType.EventManualReminder,
                SentAt = now,
            });
        }

        await db.SaveChangesAsync(ct);

        var skippedNoDevices = membersToNotify.Count - actualNotifiedCount;
        return NotifyMissingAttendanceResult.Ok(
            new NotifyMissingAttendanceResponse(actualNotifiedCount, membersWithAttendance.Count, skippedNoDevices));
    }

    /// <summary>
    /// Admin-triggered reminder for members who don't yet have an attendance record for the rehearsal on the given date.
    /// <see cref="NotifyMissingAttendanceOutcome.NotFound"/> also for a Friday with an event:
    /// that day has no rehearsal, so "zkouška" in the push would be a lie.
    /// </summary>
    public async Task<NotifyMissingAttendanceResult> NotifyMissingRehearsalAttendanceAsync(
        DateTime date, CancellationToken ct = default)
    {
        date = date.Date;
        var rehearsal = await rehearsals.GetAsync(DateOnly.FromDateTime(date), ct);
        if (rehearsal is null)
            return NotifyMissingAttendanceResult.NotFound;
        if (rehearsal.IsCancelled)
            return NotifyMissingAttendanceResult.Cancelled;

        if (rehearsal.StartsAtUtc <= DateTime.UtcNow)
            return NotifyMissingAttendanceResult.AlreadyPast;

        var membersWithAttendance = await db.Attendances
            .Where(a => a.EventId == null && a.Date == date)
            .Select(a => a.MemberId)
            .ToListAsync(ct);

        var membersToNotify = await db.Members
            .WhereAttendanceExpected()
            .Where(m => !membersWithAttendance.Contains(m.Id))
            .Select(m => m.Id)
            .ToListAsync(ct);

        if (membersToNotify.Count == 0)
            return NotifyMissingAttendanceResult.Ok(
                new NotifyMissingAttendanceResponse(0, membersWithAttendance.Count, 0));

        var title = "Doplň si docházku na zkoušku";
        var body = $"Zkouška {date:d.M.yyyy} v {rehearsal.StartsAt:H:mm}";
        var data = new Dictionary<string, string> { ["rehearsalDate"] = date.ToString("yyyy-MM-dd") };
        var now = DateTime.UtcNow;
        var actualNotifiedCount = 0;

        foreach (var memberId in membersToNotify)
        {
            var reached = await SendToMemberAsync(memberId, title, body, data, ct);
            if (reached) actualNotifiedCount++;

            db.SentNotifications.Add(new SentNotification
            {
                RehearsalDate = date,
                MemberId = memberId,
                // We use a general reminder type or could add RehearsalManualReminder if needed.
                // RehearsalReminder1Day is closest but this is manual. 
                // Let's use EventManualReminder even for rehearsals to block other reminders.
                NotificationType = NotificationType.EventManualReminder,
                SentAt = now,
            });
        }

        await db.SaveChangesAsync(ct);

        var skippedNoDevices = membersToNotify.Count - actualNotifiedCount;
        return NotifyMissingAttendanceResult.Ok(
            new NotifyMissingAttendanceResponse(actualNotifiedCount, membersWithAttendance.Count, skippedNoDevices));
    }

    /// <summary>
    /// Web Push + FCM fan-out to a single member.
    /// Returns <c>true</c> if the member had at least one notification channel (subscription or device token).
    /// </summary>
    /// <param name="url">Page the web push opens, <c>null</c> = attendance. Mobile navigates by <paramref name="data"/>.</param>
    public async Task<bool> SendToMemberAsync(
        int memberId, string title, string body,
        Dictionary<string, string>? data, CancellationToken ct = default, string? url = null)
    {
        var memberSubs = await subscriptionService.GetByMemberAsync(memberId);
        var reachedByAny = false;
        foreach (var sub in memberSubs)
        {
            await webPush.SendAsync(sub, title, body, url);
            reachedByAny = true;
        }

        var deviceTokens = await db.DeviceTokens
            .Where(d => d.MemberId == memberId)
            .ToListAsync(ct);

        foreach (var dt in deviceTokens)
        {
            var result = await fcm.SendAsync(dt.Token, title, body, data);
            if (result == FcmSendResult.Success)
            {
                reachedByAny = true;
            }
            else if (result == FcmSendResult.InvalidToken)
            {
                db.DeviceTokens.Remove(dt);
            }
        }

        if (db.ChangeTracker.HasChanges())
            await db.SaveChangesAsync(ct);

        return reachedByAny;
    }

    /// <summary>
    /// Web Push + FCM broadcast to every subscribed member / registered device.
    /// </summary>
    public async Task SendToAllMembersAsync(
        string title, string body,
        Dictionary<string, string>? data, CancellationToken ct = default)
    {
        var allSubscriptions = await subscriptionService.GetAllAsync();
        foreach (var sub in allSubscriptions)
            await webPush.SendAsync(sub, title, body);

        var allDeviceTokens = await db.DeviceTokens.ToListAsync(ct);
        foreach (var dt in allDeviceTokens)
        {
            var result = await fcm.SendAsync(dt.Token, title, body, data);
            if (result == FcmSendResult.InvalidToken)
            {
                db.DeviceTokens.Remove(dt);
            }
        }

        if (db.ChangeTracker.HasChanges())
            await db.SaveChangesAsync(ct);
    }
}

/// <summary>
/// Result of <see cref="AttendanceReminderService.NotifyMissingAttendanceAsync"/>.
/// </summary>
public readonly record struct NotifyMissingAttendanceResult(
    NotifyMissingAttendanceOutcome Outcome,
    NotifyMissingAttendanceResponse? Response)
{
    public static NotifyMissingAttendanceResult NotFound { get; } = new(NotifyMissingAttendanceOutcome.NotFound, null);
    public static NotifyMissingAttendanceResult Cancelled { get; } = new(NotifyMissingAttendanceOutcome.Cancelled, null);
    public static NotifyMissingAttendanceResult AlreadyPast { get; } = new(NotifyMissingAttendanceOutcome.AlreadyPast, null);
    public static NotifyMissingAttendanceResult Ok(NotifyMissingAttendanceResponse response) =>
        new(NotifyMissingAttendanceOutcome.Ok, response);
}

public enum NotifyMissingAttendanceOutcome
{
    Ok,
    NotFound,
    Cancelled,
    AlreadyPast,
}
