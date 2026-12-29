using Demizon.Common;
using Demizon.Common.Exceptions;
using Demizon.Core.Services.Event;
using Demizon.Core.Services.GoogleCalendar;
using Demizon.Core.Services.Member;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Dal.Extensions;
using Microsoft.EntityFrameworkCore;

namespace Demizon.Mvc.Services.Events;

/// <summary>
/// Úprava a smazání akce v Google Calendar členů, kteří na ni jdou. Volá ho API i Blazor,
/// aby se obojí chovalo stejně. Události zkoušek řeší <c>RehearsalWorkflow</c>.
/// </summary>
public sealed class EventWorkflow(
    DemizonContext db,
    IEventService events,
    IGoogleCalendarService calendar,
    IMemberService members,
    ILogger<EventWorkflow> logger)
{
    /// <summary>
    /// Aktualizuje Google Calendar události pro všechny členy, kteří mají attendance s GoogleEventId pro danou akci.
    /// </summary>
    public async Task SyncCalendarAsync(Event ev)
    {
        foreach (var att in await GetCalendarAttendancesAsync(ev.Id))
        {
            try
            {
                await calendar.UpdateEventAsync(
                    att.Member.GoogleRefreshToken!,
                    att.Member.GoogleCalendarId!,
                    att.GoogleEventId!,
                    ev.DateFrom,
                    ev.DateTo,
                    ev.Name);
            }
            catch (Exception ex)
            {
                await HandleCalendarErrorAsync(ex, att);
            }
        }
    }

    /// <summary>Smaže akci s docházkou a programem a potom její události v Google Calendar členů.</summary>
    public async Task<Result> DeleteAsync(int eventId)
    {
        var calendarAttendances = await GetCalendarAttendancesAsync(eventId);

        // One transaction: a failed event delete must not leave the event without its attendance.
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await DeleteAttendancesForEventAsync(eventId);
            await db.EventProgramItems.Where(i => i.EventId == eventId).ExecuteDeleteAsync();

            var deleted = await events.DeleteAsync(eventId);
            if (!deleted.IsSuccess)
                return deleted;

            await transaction.CommitAsync();
        }

        await CleanupCalendarAsync(calendarAttendances);
        return Result.Ok();
    }

    /// <summary>Docházka na akci, která má událost v Google Calendar propojeného člena.</summary>
    private Task<List<Attendance>> GetCalendarAttendancesAsync(int eventId) =>
        db.Attendances
            .AsNoTracking()
            .Include(a => a.Member)
            .Where(a => a.EventId == eventId && a.GoogleEventId != null && a.GoogleEventId != "")
            .Where(a => a.Member.GoogleRefreshToken != null && a.Member.GoogleRefreshToken != ""
                        && a.Member.GoogleCalendarId != null && a.Member.GoogleCalendarId != "")
            .ToListAsync();

    /// <summary>
    /// Smaže Google Calendar události smazané akce. Volá se až po smazání z DB, jinak by neúspěšné smazání
    /// nechalo docházku s ID událostí, které už neexistují.
    /// </summary>
    private async Task CleanupCalendarAsync(List<Attendance> attendances)
    {
        foreach (var att in attendances)
        {
            try
            {
                await calendar.DeleteEventAsync(
                    att.Member.GoogleRefreshToken!,
                    att.Member.GoogleCalendarId!,
                    att.GoogleEventId!);
            }
            catch (Exception ex)
            {
                await HandleCalendarErrorAsync(ex, att);
            }
        }
    }

    /// <summary>
    /// Chyba kalendáře u jednoho člena nesmí shodit změnu akce ani zastavit ostatní členy.
    /// </summary>
    private async Task HandleCalendarErrorAsync(Exception error, Attendance att)
    {
        logger.LogWarning(error, "Google Calendar sync selhal pro člena {MemberId}, akce {EventId}.",
            att.MemberId, att.EventId);

        if (error is not GoogleTokenRevokedException)
            return;

        try
        {
            await members.DisconnectGoogleCalendarAsync(att.MemberId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Odpojení Google Calendar člena {MemberId} selhalo.", att.MemberId);
        }
    }

    /// <summary>
    /// Smaže všechny attendance a sent notification záznamy pro daný event.
    /// SQLite nemá spolehlivý ON DELETE CASCADE, proto mažeme ručně.
    /// </summary>
    private async Task DeleteAttendancesForEventAsync(int eventId)
    {
        var attendances = await db.Attendances
            .Where(a => a.EventId == eventId)
            .ToListAsync();
        db.Attendances.RemoveRange(attendances);

        var notifications = await db.SentNotifications
            .Where(n => n.EventId == eventId)
            .ToListAsync();
        db.SentNotifications.RemoveRange(notifications);

        // Kontext na webu žije celý okruh, neúspěšné smazání by se přehrálo s příštím uložením.
        await db.SaveChangesWithRecoveryAsync();
    }
}
