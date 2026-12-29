using Demizon.Contracts.Events;
using Demizon.Contracts.Notifications;
using Demizon.Core.Services.Attendance;
using Demizon.Core.Services.Event;
using Demizon.Core.Services.GoogleCalendar;
using Demizon.Core.Services.Member;
using Demizon.Core.Services.Rehearsal;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Extensions;
using Demizon.Mvc.Mapping;
using Demizon.Mvc.Services.Authentication;
using Demizon.Mvc.Services.Notification;
using Demizon.Mvc.Services.Rehearsal;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Demizon.Mvc.Controllers.Api;

[ApiController]
[Route("api/events")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
public class EventsController(
    IEventService eventService,
    EventLineupService eventLineup,
    IAttendanceService attendanceService,
    IMemberService memberService,
    IGoogleCalendarService googleCalendarService,
    DemizonContext dbContext,
    IRehearsalService rehearsalService,
    RehearsalWorkflow rehearsalWorkflow,
    AttendanceReminderService attendanceReminder,
    ILogger<EventsController> logger) : ControllerBase
{
    [HttpGet("upcoming")]
    public async Task<ActionResult<List<EventDto>>> GetUpcoming()
    {
        var memberId = User.GetMemberId();
        var today = DateTime.UtcNow.Date;

        var events = await eventService.GetAll()
            .Where(e => e.DateFrom >= today)
            .Include(e => e.Attendances)
            .OrderBy(e => e.DateFrom)
            .ToListAsync();

        var result = events.Select(e =>
        {
            var myAttendance = e.Attendances.FirstOrDefault(a => a.MemberId == memberId);
            return e.ToDto(myAttendance?.ToDto());
        }).ToList();

        return Ok(result);
    }

    [HttpGet("month")]
    public async Task<ActionResult<List<EventDto>>> GetByMonth([FromQuery] int year, [FromQuery] int month)
    {
        // 9998, not 9999: the range ends on the first day of the following month.
        if (year is < 1 or > 9998 || month is < 1 or > 12)
            return BadRequest(new { error = "Neplatný rok nebo měsíc." });

        var memberId = User.GetMemberId();
        var from = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddMonths(1);

        // Load events for the month
        var events = await eventService.GetAll()
            .Where(e => e.DateFrom >= from && e.DateFrom < to)
            .Include(e => e.Attendances)
            .OrderBy(e => e.DateFrom)
            .ToListAsync();

        var monthStart = new DateOnly(year, month, 1);
        var rehearsals = await rehearsalService.GetRangeAsync(monthStart, monthStart.AddMonths(1));
        var rehearsalDays = rehearsals.Select(r => r.Day).ToList();

        // Docházka na zkoušku: EventId == null, Date = půlnoc dne zkoušky
        var rehearsalAttendances = rehearsalDays.Count > 0
            ? await attendanceService.GetAll()
                .Where(a => a.MemberId == memberId && a.EventId == null && rehearsalDays.Contains(a.Date))
                .ToListAsync()
            : [];

        var result = new List<EventDto>();

        result.AddRange(events.Select(e =>
        {
            var myAttendance = e.Attendances.FirstOrDefault(a => a.MemberId == memberId);
            return e.ToDto(myAttendance?.ToDto());
        }));

        result.AddRange(rehearsals.Select(r =>
        {
            var myAttendance = rehearsalAttendances.FirstOrDefault(a => a.Date == r.Day);
            return new EventDto(0, "Zkouška", r.StartsAt, r.EndsAt,
                null, r.IsCancelled, "none", myAttendance?.ToDto(), IsRehearsal: true,
                CancellationReason: r.CancellationReason);
        }));

        return Ok(result.OrderBy(e => e.DateFrom).ToList());
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<EventDto>> GetOne(int id)
    {
        var memberId = User.GetMemberId();

        try
        {
            var e = await eventService.GetOneAsync(id);
            var myAttendance = e.Attendances.FirstOrDefault(a => a.MemberId == memberId);
            return Ok(e.ToDto(myAttendance?.ToDto()));
        }
        catch (Common.Exceptions.EntityNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.EventManagers)]
    public async Task<ActionResult<EventDto>> Create([FromBody] CreateEventRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { error = "Název akce je povinný." });

        if (request.DateFrom >= request.DateTo)
            return BadRequest(new { error = "Datum začátku musí být před datem konce." });

        var meeting = EventRules.ValidateMeeting(request.DateFrom, request.MeetingAt);
        if (!meeting.IsSuccess)
            return meeting.ToErrorResponse();

        var recurrence = request.Recurrence?.ToLowerInvariant() switch
        {
            "weekly" => Dal.Entities.RecurrenceType.Weekly,
            "monthly" => Dal.Entities.RecurrenceType.Monthly,
            _ => Dal.Entities.RecurrenceType.None
        };

        var ev = new Dal.Entities.Event
        {
            Name = request.Name,
            DateFrom = request.DateFrom,
            DateTo = request.DateTo,
            Place = request.Place,
            Recurrence = recurrence,
            Information = string.IsNullOrWhiteSpace(request.Information) ? null : request.Information,
            MeetingAt = request.MeetingAt,
            MeetingPlace = request.MeetingPlace,
            CostumeNote = request.CostumeNote,
        };

        var created = await eventService.CreateAsync(ev);
        if (!created.IsSuccess)
            return created.ToErrorResponse();

        await rehearsalWorkflow.EventChangedAsync(null, Span(ev));

        return CreatedAtAction(nameof(GetOne), new { id = ev.Id }, ev.ToDto());
    }

    [HttpGet("{id:int}/attendees")]
    public async Task<ActionResult<EventAttendeesDto>> GetAttendees(int id)
    {
        var lineup = await eventLineup.GetAsync(id);
        if (lineup is null)
            return NotFound();

        return Ok(new EventAttendeesDto(lineup.Select(m => m.ToDto()).ToList()));
    }

    [HttpPut("{id:int}")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.EventManagers)]
    public async Task<IActionResult> Update(
        int id, [FromBody] UpdateEventRequest request, [FromQuery] bool notify = false)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { error = "Název akce je povinný." });

        if (request.DateFrom >= request.DateTo)
            return BadRequest(new { error = "Datum začátku musí být před datem konce." });

        var meeting = EventRules.ValidateMeeting(request.DateFrom, request.MeetingAt);
        if (!meeting.IsSuccess)
            return meeting.ToErrorResponse();

        try
        {
            var ev = await eventService.GetOneAsync(id);
            var before = Span(ev);

            var recurrence = request.Recurrence?.ToLowerInvariant() switch
            {
                "weekly" => RecurrenceType.Weekly,
                "monthly" => RecurrenceType.Monthly,
                _ => RecurrenceType.None
            };

            ev.Name = request.Name;
            ev.DateFrom = request.DateFrom;
            ev.DateTo = request.DateTo;
            ev.Place = request.Place;
            ev.Recurrence = recurrence;
            ev.IsPublic = request.IsPublic;
            ev.IsCancelled = request.IsCancelled;
            if (request.Information is not null)
                ev.Information = string.IsNullOrWhiteSpace(request.Information) ? null : request.Information;
            ev.MeetingAt = request.MeetingAt;
            ev.MeetingPlace = request.MeetingPlace;
            ev.CostumeNote = request.CostumeNote;

            await eventService.UpdateAsync(id, ev);

            // Sync updated time/name to Google Calendar for all attendees
            await SyncGoogleCalendarForEventAsync(ev);
            await rehearsalWorkflow.EventChangedAsync(before, Span(ev));
            if (notify)
                await rehearsalWorkflow.NotifyEventChangedAsync(id);

            return Ok(ev.ToDto());
        }
        catch (Common.Exceptions.EntityNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpDelete("{id:int}")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "Admin")]
    public async Task<IActionResult> Delete(int id)
    {
        try
        {
            // Verify event exists
            var before = Span(await eventService.GetOneAsync(id));

            var calendarAttendances = await GetCalendarAttendancesAsync(id);

            // One transaction: a failed event delete must not leave the event without its attendance.
            await using (var transaction = await dbContext.Database.BeginTransactionAsync())
            {
                await DeleteAttendancesForEventAsync(id);

                var deleted = await eventService.DeleteAsync(id);
                if (!deleted.IsSuccess)
                    return deleted.ToErrorResponse();

                await transaction.CommitAsync();
            }

            await CleanupGoogleCalendarAsync(calendarAttendances);

            // Pátek po smazané akci je zase zkouška.
            await rehearsalWorkflow.EventChangedAsync(before, null);
            return NoContent();
        }
        catch (Common.Exceptions.EntityNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPatch("{id:int}/cancel")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.EventManagers)]
    public async Task<IActionResult> ToggleCancelled(int id, [FromQuery] bool notify = false)
    {
        try
        {
            var ev = await eventService.GetOneAsync(id);
            var cancelling = !ev.IsCancelled;
            await eventService.SetCancelledAsync(id, cancelling);

            // Zrušená akce zkoušku vrací, obnovená ji zase bere.
            await rehearsalWorkflow.EventChangedAsync(Span(ev), null);
            if (cancelling && notify)
                await rehearsalWorkflow.NotifyEventCancelledAsync(id);

            return Ok();
        }
        catch (Common.Exceptions.EntityNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPatch("{id:int}/public")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.EventManagers)]
    public async Task<IActionResult> TogglePublic(int id)
    {
        try
        {
            var ev = await eventService.GetOneAsync(id);
            ev.IsPublic = !ev.IsPublic;
            await eventService.UpdateAsync(id, ev);
            return Ok();
        }
        catch (Common.Exceptions.EntityNotFoundException)
        {
            return NotFound();
        }
    }

    /// <summary>
    /// Admin: manually fires an "unfilled attendance" reminder to all members who don't have
    /// an attendance record for this event. Sends via both Web Push and FCM.
    /// </summary>
    [HttpPost("{id:int}/notify-missing-attendance")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "Admin")]
    public async Task<ActionResult<NotifyMissingAttendanceResponse>> NotifyMissingAttendance(int id)
    {
        var result = await attendanceReminder.NotifyMissingAttendanceAsync(id);
        return result.Outcome switch
        {
            NotifyMissingAttendanceOutcome.NotFound => NotFound(),
            NotifyMissingAttendanceOutcome.Cancelled => BadRequest(new { error = "Akce je zrušená." }),
            NotifyMissingAttendanceOutcome.AlreadyPast => BadRequest(new { error = "Akce už proběhla." }),
            NotifyMissingAttendanceOutcome.Ok => Ok(result.Response),
            _ => StatusCode(500),
        };
    }

    [HttpPost("rehearsals/notify-missing-attendance")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = "Admin")]
    public async Task<ActionResult<NotifyMissingAttendanceResponse>> NotifyMissingRehearsalAttendance([FromQuery] DateTime date)
    {
        var result = await attendanceReminder.NotifyMissingRehearsalAttendanceAsync(date);
        return result.Outcome switch
        {
            NotifyMissingAttendanceOutcome.NotFound => NotFound(),
            NotifyMissingAttendanceOutcome.Cancelled => BadRequest(new { error = "Zkouška je zrušená." }),
            NotifyMissingAttendanceOutcome.AlreadyPast => BadRequest(new { error = "Zkouška už proběhla." }),
            NotifyMissingAttendanceOutcome.Ok => Ok(result.Response),
            _ => StatusCode(500),
        };
    }

    private static EventSpan Span(Dal.Entities.Event ev) => new(ev.DateFrom, ev.DateTo, ev.IsCancelled);

    /// <summary>Docházka na akci, která má událost v Google Calendar propojeného člena.</summary>
    private Task<List<Dal.Entities.Attendance>> GetCalendarAttendancesAsync(int eventId) =>
        attendanceService.GetAll()
            .AsNoTracking()
            .Include(a => a.Member)
            .Where(a => a.EventId == eventId && a.GoogleEventId != null && a.GoogleEventId != "")
            .Where(a => a.Member.GoogleRefreshToken != null && a.Member.GoogleRefreshToken != ""
                        && a.Member.GoogleCalendarId != null && a.Member.GoogleCalendarId != "")
            .ToListAsync();

    /// <summary>
    /// Aktualizuje Google Calendar události pro všechny členy, kteří mají attendance s GoogleEventId pro danou akci.
    /// </summary>
    private async Task SyncGoogleCalendarForEventAsync(Dal.Entities.Event ev)
    {
        foreach (var att in await GetCalendarAttendancesAsync(ev.Id))
        {
            try
            {
                await googleCalendarService.UpdateEventAsync(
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

    /// <summary>
    /// Smaže Google Calendar události smazané akce. Volá se až po smazání z DB, jinak by neúspěšné smazání
    /// nechalo docházku s ID událostí, které už neexistují.
    /// </summary>
    private async Task CleanupGoogleCalendarAsync(List<Dal.Entities.Attendance> attendances)
    {
        foreach (var att in attendances)
        {
            try
            {
                await googleCalendarService.DeleteEventAsync(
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
    private async Task HandleCalendarErrorAsync(Exception error, Dal.Entities.Attendance att)
    {
        logger.LogWarning(error, "Google Calendar sync selhal pro člena {MemberId}, akce {EventId}.",
            att.MemberId, att.EventId);

        if (error is not Common.Exceptions.GoogleTokenRevokedException)
            return;

        try
        {
            await memberService.DisconnectGoogleCalendarAsync(att.MemberId);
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
        var attendances = await dbContext.Attendances
            .Where(a => a.EventId == eventId)
            .ToListAsync();
        dbContext.Attendances.RemoveRange(attendances);

        var notifications = await dbContext.SentNotifications
            .Where(n => n.EventId == eventId)
            .ToListAsync();
        dbContext.SentNotifications.RemoveRange(notifications);

        await dbContext.SaveChangesAsync();
    }
}
