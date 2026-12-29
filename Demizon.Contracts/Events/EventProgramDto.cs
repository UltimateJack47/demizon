namespace Demizon.Contracts.Events;

/// <param name="Version">Send it back in <see cref="UpdateEventProgramRequest"/>; a stale one is refused with 409.</param>
/// <param name="TotalMinutes">Sum of the filled-in minutes, headings excluded.</param>
/// <param name="ItemsWithoutMinutes">Items other than headings that have no minutes, so the total is incomplete.</param>
public sealed record EventProgramDto(
    string Version, int TotalMinutes, int ItemsWithoutMinutes, List<EventProgramItemDto> Items);

/// <param name="Kind"><c>dance</c> | <c>text</c> | <c>heading</c></param>
/// <param name="DanceId">Only for <c>dance</c>.</param>
/// <param name="Title">For <c>dance</c> the current name from the catalogue; ignored when saving.</param>
/// <param name="Minutes">1–600, never for <c>heading</c>.</param>
public sealed record EventProgramItemDto(string Kind, int? DanceId, string Title, string? Note, int? Minutes);
