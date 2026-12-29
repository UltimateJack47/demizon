namespace Demizon.Core.Services.Attendance;

public static class AttendanceMemberExtensions
{
    /// <summary>
    /// Od koho se čeká odpověď na docházku: viditelní v docházce, bez externistů.
    /// Společné pro obsazení akce a všechny připomínky.
    /// </summary>
    public static IQueryable<Dal.Entities.Member> WhereAttendanceExpected(this IQueryable<Dal.Entities.Member> members) =>
        members.Where(m => m.IsAttendanceVisible && !m.IsExternal);
}
