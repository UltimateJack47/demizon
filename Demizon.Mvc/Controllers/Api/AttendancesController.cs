using Demizon.Common.Exceptions;
using Demizon.Contracts.Attendances;
using Demizon.Core.Services.Attendance;
using Demizon.Core.Services.Event;
using Demizon.Core.Services.GoogleCalendar;
using Demizon.Core.Services.Member;
using Demizon.Core.Services.Rehearsal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Extensions;
using Demizon.Mvc.Mapping;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Demizon.Mvc.Controllers.Api;

[ApiController]
[Route("api/attendances")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
public class AttendancesController(
    IAttendanceService attendanceService,
    IEventService eventService,
    IMemberService memberService,
    IGoogleCalendarService googleCalendarService,
    IAttendanceReportService reportService,
    IRehearsalService rehearsalService,
    ILogger<AttendancesController> logger) : ControllerBase
{
    private const string CalendarWarningHeader = "X-GCal-Warning";

    // ASCII only: Kestrel throws on any other character in a header value.
    private const string CalendarDisconnected = "gcal-disconnected";

    [HttpGet("me")]
    public async Task<ActionResult<List<AttendanceDto>>> GetMyAttendances()
    {
        var memberId = User.GetMemberId();

        var attendances = await attendanceService.GetAll()
            .Where(a => a.MemberId == memberId)
            .Include(a => a.Event)
            // Attendance.Date se při přesunu akce nemění, u akce proto rozhoduje její začátek.
            .OrderByDescending(a => a.Event == null ? a.Date : a.Event.DateFrom)
            .ToListAsync();

        return Ok(attendances.Select(a => a.ToDto()).ToList());
    }

    [HttpPut("{eventId:int}")]
    public async Task<ActionResult<AttendanceDto>> Upsert(int eventId, [FromBody] UpsertAttendanceRequest request)
    {
        var memberId = User.GetMemberId();

        Dal.Entities.Event ev;
        try { ev = await eventService.GetOneAsync(eventId); }
        catch (EntityNotFoundException) { return NotFound(); }

        var existing = await attendanceService.GetAll()
            .FirstOrDefaultAsync(a => a.MemberId == memberId && a.EventId == eventId);

        var attendance = existing ?? new Dal.Entities.Attendance
        {
            MemberId = memberId,
            EventId = eventId,
            Date = ev.DateFrom,
        };

        attendance.Status = ParseStatus(request.Status);
        attendance.Comment = request.Comment;
        attendance.ActivityRole = ParseActivityRole(request.ActivityRole);

        // Google Calendar sync — pouze PŘED uložením do DB
        var member = await memberService.GetOneAsync(memberId);
        var tokenRevoked = false;
        // Jen událost vytvořená v tomhle requestu se dá bezpečně vrátit zpět,
        // když se docházka neuloží. Už existující se rušit nesmí.
        var createdGoogleEventId = (string?)null;
        var deletedGoogleEventId = (string?)null;
        if (!string.IsNullOrEmpty(member.GoogleRefreshToken) && !string.IsNullOrEmpty(member.GoogleCalendarId))
        {
            try
            {
                if (attendance.Status == AttendanceStatus.Yes)
                {
                    if (string.IsNullOrEmpty(attendance.GoogleEventId))
                    {
                        logger.LogInformation(
                            "Vytvářím GCal událost pro člena {MemberId}, akce {EventId} ({EventName}), DateFrom={DateFrom}, DateTo={DateTo}.",
                            memberId, ev.Id, ev.Name, ev.DateFrom, ev.DateTo);
                        var googleEventId = await googleCalendarService.CreateEventAsync(
                            member.GoogleRefreshToken, member.GoogleCalendarId, ev.DateFrom, ev.DateTo, ev.Name);
                        if (googleEventId is not null)
                        {
                            attendance.GoogleEventId = googleEventId;
                            createdGoogleEventId = googleEventId;
                        }
                        else
                        {
                            logger.LogWarning("GCal CreateEvent vrátil null pro člena {MemberId}, akce {EventId}.", memberId, ev.Id);
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(attendance.GoogleEventId))
                {
                    var deleted = await googleCalendarService.DeleteEventAsync(
                        member.GoogleRefreshToken, member.GoogleCalendarId, attendance.GoogleEventId);
                    // Po neúspěchu ID nechat, jinak by událost v kalendáři už nešla dohledat.
                    if (deleted)
                    {
                        deletedGoogleEventId = attendance.GoogleEventId;
                        attendance.GoogleEventId = null;
                    }
                }
            }
            catch (Common.Exceptions.GoogleTokenRevokedException)
            {
                tokenRevoked = true;
            }
        }
        else
        {
            logger.LogDebug(
                "GCal sync přeskočen pro člena {MemberId}: RefreshToken={HasToken}, CalendarId={HasCalId}.",
                memberId, !string.IsNullOrEmpty(member.GoogleRefreshToken), !string.IsNullOrEmpty(member.GoogleCalendarId));
        }

        // TEPRVE POTOM ulož do DB (s GoogleEventId buď vyplněným nebo null)
        var saved = await attendanceService.CreateOrUpdateAsync(attendance);
        var disconnected = tokenRevoked && await TryDisconnectCalendarAsync(memberId);
        if (!saved.IsSuccess)
        {
            // Dřív se tady výsledek zahodil a akce vrátila 200 s DTO, takže
            // klient ukázal docházku jako uloženou, i když v databázi nebyla.
            await ReconcileCalendarAfterFailedSaveAsync(
                member, attendance.Id, createdGoogleEventId, deletedGoogleEventId);
            return saved.ToErrorResponse();
        }

        if (disconnected)
            Response.Headers.Append(CalendarWarningHeader, CalendarDisconnected);
        return Ok(attendance.ToDto());
    }

    [HttpGet("stats")]
    public async Task<ActionResult<List<MemberAttendanceStatDto>>> GetStats(
        [FromQuery] DateTime from, [FromQuery] DateTime to)
    {
        var stats = await reportService.GetMemberStatsAsync(from, to);
        return Ok(stats.Select(s => new MemberAttendanceStatDto(
            s.MemberId, s.FullName,
            s.TotalRehearsals, s.AttendedRehearsals, s.RehearsalRate,
            s.TotalActions, s.AttendedActions, s.ActionRate)).ToList());
    }

    [HttpPut("rehearsal")]
    public async Task<ActionResult<AttendanceDto>> UpsertRehearsal(
        [FromQuery] DateTime date, [FromBody] UpsertAttendanceRequest request)
    {
        var memberId = User.GetMemberId();
        var day = date.Date;

        // Před synchronizací s kalendářem: jinak by v Google vznikla událost
        // na den, kdy žádná zkouška není.
        var rejection = await RejectUnlessRehearsalAsync(day);
        if (rejection is not null) return rejection;

        var existing = await attendanceService.GetAll()
            .FirstOrDefaultAsync(a => a.MemberId == memberId && a.EventId == null && a.Date == day);

        var attendance = existing ?? new Dal.Entities.Attendance
        {
            MemberId = memberId,
            EventId = null,
            Date = day,
        };

        attendance.Status = ParseStatus(request.Status);
        attendance.Comment = request.Comment;
        attendance.ActivityRole = ParseActivityRole(request.ActivityRole);

        // Google Calendar sync pro zkoušky
        var member = await memberService.GetOneAsync(memberId);
        var tokenRevoked = false;
        var createdGoogleEventId = (string?)null;
        var deletedGoogleEventId = (string?)null;
        if (!string.IsNullOrEmpty(member.GoogleRefreshToken) && !string.IsNullOrEmpty(member.GoogleCalendarId))
        {
            try
            {
                if (attendance.Status == AttendanceStatus.Yes)
                {
                    if (string.IsNullOrEmpty(attendance.GoogleEventId))
                    {
                        var title = $"Zkouška Demizon – {day:d. M. yyyy}";
                        var googleEventId = await googleCalendarService.CreateEventAsync(
                            member.GoogleRefreshToken, member.GoogleCalendarId, day, null, title);
                        if (googleEventId is not null)
                        {
                            attendance.GoogleEventId = googleEventId;
                            createdGoogleEventId = googleEventId;
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(attendance.GoogleEventId))
                {
                    var deleted = await googleCalendarService.DeleteEventAsync(
                        member.GoogleRefreshToken, member.GoogleCalendarId, attendance.GoogleEventId);
                    // Po neúspěchu ID nechat, jinak by událost v kalendáři už nešla dohledat.
                    if (deleted)
                    {
                        deletedGoogleEventId = attendance.GoogleEventId;
                        attendance.GoogleEventId = null;
                    }
                }
            }
            catch (Common.Exceptions.GoogleTokenRevokedException)
            {
                tokenRevoked = true;
            }
        }

        var saved = await attendanceService.CreateOrUpdateAsync(attendance);
        var disconnected = tokenRevoked && await TryDisconnectCalendarAsync(memberId);
        if (!saved.IsSuccess)
        {
            await ReconcileCalendarAfterFailedSaveAsync(
                member, attendance.Id, createdGoogleEventId, deletedGoogleEventId);
            return saved.ToErrorResponse();
        }

        if (disconnected)
            Response.Headers.Append(CalendarWarningHeader, CalendarDisconnected);
        var result = attendance.ToDto();
        return Ok(result);
    }

    /// <summary>
    /// Admin: gets a specific member's attendance for an event.
    /// </summary>
    [HttpGet("{eventId:int}/member/{memberId:int}")]
    [Authorize(Roles = "Admin", AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    public async Task<ActionResult<AttendanceDto>> GetMemberAttendance(int eventId, int memberId)
    {
        var att = await attendanceService.GetAll()
            .FirstOrDefaultAsync(a => a.MemberId == memberId && a.EventId == eventId);

        if (att is null)
        {
            try { await eventService.GetOneAsync(eventId); }
            catch (EntityNotFoundException) { return NotFound(); }
            return Ok(new AttendanceDto(0, "no", null, null, DateTime.MinValue));
        }

        return Ok(att.ToDto());
    }

    /// <summary>
    /// Admin: upserts a specific member's attendance for an event.
    /// </summary>
    [HttpPut("{eventId:int}/member/{memberId:int}")]
    [Authorize(Roles = "Admin", AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    public async Task<ActionResult<AttendanceDto>> UpsertMemberAttendance(int eventId, int memberId, [FromBody] UpsertAttendanceRequest request)
    {
        Dal.Entities.Event ev;
        try { ev = await eventService.GetOneAsync(eventId); }
        catch (EntityNotFoundException) { return NotFound(); }

        var existing = await attendanceService.GetAll()
            .FirstOrDefaultAsync(a => a.MemberId == memberId && a.EventId == eventId);

        var attendance = existing ?? new Dal.Entities.Attendance
        {
            MemberId = memberId,
            EventId = eventId,
            Date = ev.DateFrom,
        };

        attendance.Status = ParseStatus(request.Status);
        attendance.Comment = request.Comment;
        attendance.ActivityRole = ParseActivityRole(request.ActivityRole);

        // Google Calendar sync for the target member.
        // member je deklarovaný před try, aby ho měl k dispozici i rollback níž.
        Dal.Entities.Member? member = null;
        var tokenRevoked = false;
        var createdGoogleEventId = (string?)null;
        var deletedGoogleEventId = (string?)null;
        try
        {
            member = await memberService.GetOneAsync(memberId);
            if (!string.IsNullOrEmpty(member.GoogleRefreshToken) && !string.IsNullOrEmpty(member.GoogleCalendarId))
            {
                if (attendance.Status == AttendanceStatus.Yes)
                {
                    if (string.IsNullOrEmpty(attendance.GoogleEventId))
                    {
                        var googleEventId = await googleCalendarService.CreateEventAsync(
                            member.GoogleRefreshToken, member.GoogleCalendarId, ev.DateFrom, ev.DateTo, ev.Name);
                        if (googleEventId is not null)
                        {
                            attendance.GoogleEventId = googleEventId;
                            createdGoogleEventId = googleEventId;
                        }
                    }
                }
                else if (!string.IsNullOrEmpty(attendance.GoogleEventId))
                {
                    var deleted = await googleCalendarService.DeleteEventAsync(
                        member.GoogleRefreshToken, member.GoogleCalendarId, attendance.GoogleEventId);
                    // Po neúspěchu ID nechat, jinak by událost v kalendáři už nešla dohledat.
                    if (deleted)
                    {
                        deletedGoogleEventId = attendance.GoogleEventId;
                        attendance.GoogleEventId = null;
                    }
                }
            }
        }
        catch (Common.Exceptions.GoogleTokenRevokedException)
        {
            tokenRevoked = true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Google Calendar sync selhal pro člena {MemberId}, akce {EventId}.", memberId, eventId);
        }

        var saved = await attendanceService.CreateOrUpdateAsync(attendance);
        if (tokenRevoked)
            await TryDisconnectCalendarAsync(memberId);
        if (!saved.IsSuccess)
        {
            await ReconcileCalendarAfterFailedSaveAsync(
                member, attendance.Id, createdGoogleEventId, deletedGoogleEventId);
            return saved.ToErrorResponse();
        }

        return Ok(attendance.ToDto());
    }

    /// <summary>
    /// Admin: gets a specific member's rehearsal attendance for a date.
    /// </summary>
    [HttpGet("rehearsal/member/{memberId:int}")]
    [Authorize(Roles = "Admin", AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    public async Task<ActionResult<AttendanceDto>> GetMemberRehearsal(int memberId, [FromQuery] DateTime date)
    {
        var day = date.Date;
        var att = await attendanceService.GetAll()
            .FirstOrDefaultAsync(a => a.MemberId == memberId && a.EventId == null && a.Date == day);

        if (att is null)
            return Ok(new AttendanceDto(0, "no", null, null, DateTime.MinValue));

        return Ok(att.ToDto());
    }

    /// <summary>
    /// Admin: upserts a specific member's rehearsal attendance for a date.
    /// </summary>
    [HttpPut("rehearsal/member/{memberId:int}")]
    [Authorize(Roles = "Admin", AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    public async Task<ActionResult<AttendanceDto>> UpsertMemberRehearsal(int memberId, [FromQuery] DateTime date, [FromBody] UpsertAttendanceRequest request)
    {
        var day = date.Date;

        var rejection = await RejectUnlessRehearsalAsync(day);
        if (rejection is not null) return rejection;

        var existing = await attendanceService.GetAll()
            .FirstOrDefaultAsync(a => a.MemberId == memberId && a.EventId == null && a.Date == day);

        var attendance = existing ?? new Dal.Entities.Attendance
        {
            MemberId = memberId,
            EventId = null,
            Date = day,
        };

        attendance.Status = ParseStatus(request.Status);
        attendance.Comment = request.Comment;
        // ActivityRole záměrně ne: klienti adminovi výběr role u zkoušky nenabízí
        // a posílají null, takže by smazal roli, kterou si člen uložil sám.

        var saved = await attendanceService.CreateOrUpdateAsync(attendance);
        if (!saved.IsSuccess)
            return saved.ToErrorResponse();

        return Ok(attendance.ToDto());
    }

    [HttpGet("rehearsal")]
    public async Task<ActionResult<AttendanceDto>> GetRehearsal([FromQuery] DateTime date)
    {
        var memberId = User.GetMemberId();
        var day = date.Date;

        var att = await attendanceService.GetAll()
            .FirstOrDefaultAsync(a => a.MemberId == memberId && a.EventId == null && a.Date == day);

        if (att is null) return NotFound();
        return Ok(att.ToDto());
    }

    [HttpDelete("{eventId:int}")]
    public async Task<IActionResult> DeleteEventAttendance(int eventId)
    {
        var memberId = User.GetMemberId();

        var att = await attendanceService.GetAll()
            .FirstOrDefaultAsync(a => a.MemberId == memberId && a.EventId == eventId);

        if (att is null) return NoContent();

        await RemoveCalendarEventBeforeDeleteAsync(att);

        var deleted = await attendanceService.DeleteAsync(att.Id);
        if (!deleted.IsSuccess)
            return deleted.ToErrorResponse();

        return NoContent();
    }

    [HttpDelete("rehearsal")]
    public async Task<IActionResult> DeleteRehearsalAttendance([FromQuery] DateTime date)
    {
        var memberId = User.GetMemberId();
        var day = date.Date;

        var att = await attendanceService.GetAll()
            .FirstOrDefaultAsync(a => a.MemberId == memberId && a.EventId == null && a.Date == day);

        if (att is null) return NoContent();

        await RemoveCalendarEventBeforeDeleteAsync(att);

        var deleted = await attendanceService.DeleteAsync(att.Id);
        if (!deleted.IsSuccess)
            return deleted.ToErrorResponse();

        return NoContent();
    }

    /// <summary>Smaže událost mazané docházky z kalendáře. Selhání mazání docházky nezastaví.</summary>
    private async Task RemoveCalendarEventBeforeDeleteAsync(Dal.Entities.Attendance att)
    {
        try
        {
            var member = await memberService.GetOneAsync(att.MemberId);
            if (string.IsNullOrEmpty(member.GoogleRefreshToken) ||
                string.IsNullOrEmpty(member.GoogleCalendarId) ||
                string.IsNullOrEmpty(att.GoogleEventId))
                return;

            try
            {
                var removed = await googleCalendarService.DeleteEventAsync(
                    member.GoogleRefreshToken, member.GoogleCalendarId, att.GoogleEventId);
                if (!removed)
                {
                    logger.LogError(
                        "GCal událost {GoogleEventId} se nepodařilo smazat, po smazání docházky {AttendanceId} zůstane osiřelá.",
                        att.GoogleEventId, att.Id);
                }
            }
            catch (GoogleTokenRevokedException)
            {
                if (await TryDisconnectCalendarAsync(att.MemberId))
                    Response.Headers.Append(CalendarWarningHeader, CalendarDisconnected);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Úklid Google Calendar selhal při mazání docházky {AttendanceId}.", att.Id);
        }
    }

    /// <summary>
    /// Zapomene odvolaný Google token. Neúspěch se jen zaloguje, docházka na něm nestojí.
    /// </summary>
    /// <remarks>
    /// Volat až po uložení docházky: neúspěšné odpojení zahodí rozpracované změny v change trackeru,
    /// takže by se docházka uložila s původními hodnotami.
    /// </remarks>
    private async Task<bool> TryDisconnectCalendarAsync(int memberId)
    {
        logger.LogWarning("Google token pro člena {MemberId} byl odvolán — mažu uložené credentials.", memberId);
        try
        {
            await memberService.DisconnectGoogleCalendarAsync(memberId);
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Odpojení Google Calendar člena {MemberId} selhalo.", memberId);
            return false;
        }
    }

    [HttpGet("table")]
    public async Task<ActionResult<MonthlyAttendanceTableDto>> GetMonthlyTable(
        [FromQuery] int year, [FromQuery] int month)
    {
        if (month < 1 || month > 12 || year < 2000 || year > 2100)
            return BadRequest("Neplatný rok nebo měsíc.");

        var from = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddMonths(1);

        var events = await eventService.GetAll()
            .Where(e => e.DateFrom >= from && e.DateFrom < to)
            .OrderBy(e => e.DateFrom)
            .ToListAsync();

        var monthStart = new DateOnly(year, month, 1);
        var rehearsals = await rehearsalService.GetRangeAsync(monthStart, monthStart.AddMonths(1));

        // Datum sloupce zkoušky je půlnoc: podle něj se páruje docházka (Attendance.Date)
        // a Flutter z něj staví ?date=. Skutečný čas zkoušky nese GetByMonth.
        var rehearsalColumns = rehearsals
            .Select(r => new MonthlyColumnDto(null, $"Zkouška {r.Day:d.M.}", r.Day, false,
                r.IsCancelled, r.CancellationReason));

        var eventColumns = events
            .Select(e => new MonthlyColumnDto(e.Id, e.Name, e.DateFrom, true, e.IsCancelled));

        var columns = rehearsalColumns.Concat(eventColumns).OrderBy(c => c.Date).ToList();

        var members = await memberService.GetAll()
            .Where(m => m.IsAttendanceVisible)
            .OrderBy(m => m.Surname).ThenBy(m => m.Name)
            .ToListAsync();

        var memberIds = members.Select(m => m.Id).ToList();
        var attendances = await attendanceService.GetMembersAttendancesAsync(memberIds, from, to.AddTicks(-1));

        var memberRows = members.Select(m =>
        {
            var memberAtts = attendances.Where(a => a.MemberId == m.Id).ToList();
            var cells = columns.Select(col =>
            {
                Dal.Entities.Attendance? att = col.EventId.HasValue
                    ? memberAtts.FirstOrDefault(a => a.EventId == col.EventId)
                    : memberAtts.FirstOrDefault(a => a.EventId == null && a.Date.Date == col.Date.Date);
                return new MemberCellDto(col.Date, col.EventId, att?.Status.ToString().ToLowerInvariant(), att?.Comment);
            }).ToList();
            return new MemberMonthlyRowDto(m.Id, $"{m.Name} {m.Surname}", cells);
        }).ToList();

        return Ok(new MonthlyAttendanceTableDto(columns, memberRows));
    }

    /// <summary>
    /// Dorovná kalendář a databázi po neúspěšném uložení docházky. Synchronizace
    /// běží <b>před</b> uložením, takže když uložení selže, obojí se rozejde —
    /// a to v obou směrech.
    /// </summary>
    /// <param name="createdGoogleEventId">
    /// Událost, kterou tenhle request vytvořil. ID se nemá kam zapsat, takže by
    /// v kalendáři zůstala natrvalo a nešla by smazat ani pozdějším přepnutím na
    /// „nepřijdu“. Ruší se.
    /// </param>
    /// <param name="deletedGoogleEventId">
    /// Událost, kterou tenhle request z kalendáře smazal. V databázi po
    /// zahozeném uložení zůstalo její ID, přesto že událost už neexistuje —
    /// a protože se nová událost zakládá jen při prázdném <c>GoogleEventId</c>,
    /// příští „přijdu“ by mlčky žádnou nevytvořilo. Napořád. ID se proto
    /// nuluje cíleným UPDATE mimo change tracker.
    /// </param>
    private async Task ReconcileCalendarAfterFailedSaveAsync(
        Dal.Entities.Member? member,
        int attendanceId,
        string? createdGoogleEventId,
        string? deletedGoogleEventId = null)
    {
        if (createdGoogleEventId is not null
            && member is not null
            && !string.IsNullOrEmpty(member.GoogleRefreshToken)
            && !string.IsNullOrEmpty(member.GoogleCalendarId))
        {
            try
            {
                var removed = await googleCalendarService.DeleteEventAsync(
                    member.GoogleRefreshToken, member.GoogleCalendarId, createdGoogleEventId);
                if (removed)
                {
                    logger.LogInformation(
                        "Docházka se neuložila, zrušena právě vytvořená GCal událost {GoogleEventId}.",
                        createdGoogleEventId);
                }
                else
                {
                    logger.LogError(
                        "Docházka se neuložila a osiřelou GCal událost {GoogleEventId} se nepodařilo zrušit.",
                        createdGoogleEventId);
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Docházka se neuložila a osiřelou GCal událost {GoogleEventId} se nepodařilo zrušit.",
                    createdGoogleEventId);
            }
        }

        if (deletedGoogleEventId is not null && attendanceId != 0)
        {
            var cleared = await attendanceService.ClearGoogleEventIdAsync(attendanceId);
            if (!cleared.IsSuccess)
            {
                logger.LogError(
                    "Docházka {AttendanceId} si drží ID smazané GCal události {GoogleEventId}: {Error}",
                    attendanceId, deletedGoogleEventId, cleared.Error);
            }
        }
    }

    /// <summary>
    /// Docházku na zkoušku jde vyplnit jen na den, kdy zkouška je. Dřív se
    /// přijalo libovolné datum, klidně úterý nebo pátek s vystoupením.
    /// </summary>
    /// <returns><c>null</c>, když je v ten den zkouška a není zrušená.</returns>
    private async Task<ActionResult?> RejectUnlessRehearsalAsync(DateTime day)
    {
        var rehearsal = await rehearsalService.GetAsync(DateOnly.FromDateTime(day));
        if (rehearsal is null)
            return BadRequest(new { error = "V tento den zkouška není." });
        // 400, ne 409: stejná konvence jako Rejected v ResultHttpExtensions,
        // mobilní klienti text ze serveru umí ukázat jen u 400.
        if (rehearsal.IsCancelled)
            return BadRequest(new { error = "Zkouška je zrušená." });
        return null;
    }

    internal static AttendanceStatus ParseStatus(string? status) => status?.ToLowerInvariant() switch
    {
        "yes" => AttendanceStatus.Yes,
        "maybe" => AttendanceStatus.Maybe,
        _ => AttendanceStatus.No
    };

    internal static AttendanceActivityRole? ParseActivityRole(string? role) => role?.ToLowerInvariant() switch
    {
        "dancer" => AttendanceActivityRole.Dancer,
        "musician" => AttendanceActivityRole.Musician,
        _ => null
    };
}
