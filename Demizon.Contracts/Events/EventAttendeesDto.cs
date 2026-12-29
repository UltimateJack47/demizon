namespace Demizon.Contracts.Events;

/// <param name="Section"><c>women</c>, <c>men</c> or <c>music</c>.</param>
/// <param name="Status"><c>yes</c>, <c>maybe</c> or <c>no</c>; null = the member has not answered.</param>
public sealed record EventAttendeeDto(int MemberId, string FullName, string Section, string? Status, string? Comment);

/// <param name="Members">Ordered by surname. Counts are up to the client.</param>
public sealed record EventAttendeesDto(List<EventAttendeeDto> Members);
