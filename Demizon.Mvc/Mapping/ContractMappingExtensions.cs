using Demizon.Contracts.Attendances;
using Demizon.Contracts.Dances;
using Demizon.Contracts.Events;
using Demizon.Contracts.Members;
using Demizon.Core.Services.Event;

namespace Demizon.Mvc.Mapping;

public static class ContractMappingExtensions
{
    public static EventDto ToDto(this Dal.Entities.Event e, AttendanceDto? myAttendance = null) =>
        new(e.Id, e.Name, e.DateFrom, e.DateTo, e.Place, e.IsCancelled,
            e.Recurrence.ToString(), myAttendance,
            IsPublic: e.IsPublic, NotifyBeforeDays: e.NotifyBeforeDays, Information: e.Information,
            MeetingAt: e.MeetingAt, MeetingPlace: e.MeetingPlace, CostumeNote: e.CostumeNote);

    public static EventAttendeeDto ToDto(this EventLineupMember m) =>
        new(m.MemberId, m.FullName, m.Section.ToString().ToLowerInvariant(),
            m.Status?.ToString().ToLowerInvariant(), m.Comment);

    public static EventProgramDto ToDto(this EventProgram p) =>
        new(p.Version, p.TotalMinutes, p.ItemsWithoutMinutes,
            p.Items.Select(i => new EventProgramItemDto(
                i.Kind.ToString().ToLowerInvariant(), i.DanceId, i.Title, i.Note, i.Minutes)).ToList());

    public static MemberProfileDto ToProfileDto(this Dal.Entities.Member m) =>
        new(m.Id, m.Name, m.Surname, m.Login, m.Email, m.ToRoleNames(), m.Gender.ToString());

    public static IReadOnlyList<string> ToRoleNames(this Dal.Entities.Member m) =>
        m.Roles.Select(r => r.Role.ToString()).Order(StringComparer.Ordinal).ToList();

    public static AttendanceDto ToDto(this Dal.Entities.Attendance a) =>
        new(a.Id, a.Status.ToString().ToLowerInvariant(), a.Comment, a.ActivityRole?.ToString(), a.LastUpdated);

    /// <remarks>For members only: includes videos hidden from the public web, same as <c>/api/videos</c>.</remarks>
    public static DanceDto ToDto(this Dal.Entities.Dance d) =>
        new(d.Id, d.Name, d.Region, d.Description, d.InternalDescription, d.Lyrics,
            d.Videos.Select(v => v.ToDto()).ToList(), d.Notation);

    public static DanceDocumentDto ToDocumentDto(this Dal.Entities.File f) =>
        new(f.Id, System.IO.Path.GetFileName(f.Path), f.ContentType, f.FileSize);

    public static VideoLinkDto ToDto(this Dal.Entities.VideoLink v) =>
        new(v.Id, v.Name, v.Url, v.Year, v.IsVisible, v.IsInternal);
}
