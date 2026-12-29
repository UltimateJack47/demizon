using Demizon.Common.Configuration;
using Demizon.Contracts.Events;
using Demizon.Contracts.Notifications;
using Demizon.Core.Services.Attendance;
using Demizon.Core.Services.Event;
using Demizon.Core.Services.Rehearsal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Extensions;
using Demizon.Mvc.Mapping;
using Demizon.Mvc.Services.Authentication;
using Demizon.Mvc.Services.Events;
using Demizon.Mvc.Services.Notification;
using Demizon.Mvc.Services.Rehearsal;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Demizon.Mvc.Controllers.Api;

[ApiController]
[Route("api/events")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
public class EventsController(
    IEventService eventService,
    EventLineupService eventLineup,
    IAttendanceService attendanceService,
    IRehearsalService rehearsalService,
    RehearsalWorkflow rehearsalWorkflow,
    EventWorkflow eventWorkflow,
    AttendanceReminderService attendanceReminder,
    IOptions<GoogleCalendarSettings> calendarOptions,
    TimeProvider timeProvider) : ControllerBase
{
    [HttpGet("upcoming")]
    public async Task<ActionResult<List<EventDto>>> GetUpcoming()
    {
        var memberId = User.GetMemberId();

        // Event.DateFrom je místní čas.
        var timeZone = TimeZoneInfo.FindSystemTimeZoneById(calendarOptions.Value.TimeZone);
        var today = TimeZoneInfo.ConvertTimeFromUtc(timeProvider.GetUtcNow().UtcDateTime, timeZone).Date;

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
            await eventWorkflow.SyncCalendarAsync(ev);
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

            var deleted = await eventWorkflow.DeleteAsync(id);
            if (!deleted.IsSuccess)
                return deleted.ToErrorResponse();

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
}
