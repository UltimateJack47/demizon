namespace Demizon.Contracts.Events;

/// <param name="MeetingAt">Local (Prague) time, same as <paramref name="DateFrom"/>.</param>
public sealed record CreateEventRequest(
    string Name,
    DateTime DateFrom,
    DateTime DateTo,
    string? Place,
    string Recurrence,
    string? Information = null,
    DateTime? MeetingAt = null,
    string? MeetingPlace = null,
    string? CostumeNote = null);
