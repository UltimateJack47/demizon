using System.Globalization;
using Demizon.Core.Services.Attendance;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Microsoft.EntityFrameworkCore;

namespace Demizon.Core.Services.Event;

public enum EventSection
{
    Women,
    Men,
    Music,
}

/// <param name="Status"><c>null</c> = člen ještě neodpověděl.</param>
public sealed record EventLineupMember(
    int MemberId, string FullName, EventSection Section, AttendanceStatus? Status, string? Comment);

/// <summary>Obsazení akce: kdo přijde, neví, nepřijde a kdo ještě neodpověděl. Společné pro web i API.</summary>
public class EventLineupService(DemizonContext db)
{
    // Výslovně česky: požadavek z mobilu běží v en-US a „Ch“ by se zařadilo pod „C“.
    private static readonly StringComparer CzechOrder =
        StringComparer.Create(CultureInfo.GetCultureInfo("cs-CZ"), ignoreCase: true);

    /// <summary>
    /// Členové s vyplněnou docházkou a k nim ti, od kterých se odpověď čeká
    /// (viditelní v docházce, bez externistů). Seřazeno podle příjmení.
    /// </summary>
    /// <returns><c>null</c> = akce neexistuje.</returns>
    public async Task<List<EventLineupMember>?> GetAsync(int eventId, CancellationToken ct = default)
    {
        if (!await db.Events.AnyAsync(e => e.Id == eventId, ct))
            return null;

        var expected = db.Members.WhereAttendanceExpected().Select(m => m.Id);
        var members = await db.Members
            .Where(m => m.Attendances.Any(a => a.EventId == eventId) || expected.Contains(m.Id))
            .Select(m => new
            {
                m.Id,
                m.Name,
                m.Surname,
                m.Gender,
                m.IsMusician,
                Attendance = m.Attendances
                    .Where(a => a.EventId == eventId)
                    .Select(a => new { a.Status, a.Comment, a.ActivityRole })
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        return members
            .OrderBy(m => m.Surname, CzechOrder)
            .ThenBy(m => m.Name, CzechOrder)
            .Select(m => new EventLineupMember(
                m.Id,
                $"{m.Name} {m.Surname}",
                SectionOf(m.Attendance?.ActivityRole, m.IsMusician, m.Gender),
                m.Attendance?.Status,
                m.Attendance?.Comment))
            .ToList();
    }

    /// <summary>Hraje člen, nebo tančí? Role u docházky má přednost před tím, jestli je označený jako muzikant.</summary>
    public static bool Plays(AttendanceActivityRole? role, bool isMusician) =>
        role is null ? isMusician : role == AttendanceActivityRole.Musician;

    private static EventSection SectionOf(AttendanceActivityRole? role, bool isMusician, Gender gender)
    {
        if (Plays(role, isMusician))
            return EventSection.Music;

        return gender == Gender.Female ? EventSection.Women : EventSection.Men;
    }
}
