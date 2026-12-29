namespace Demizon.Contracts.Events;

/// <param name="Information">
/// Null (or missing, from a client that does not know the field) keeps the stored text; an empty string clears it.
/// </param>
/// <param name="MeetingAt">Local (Prague) time. Unlike <paramref name="Information"/>, null clears the stored value.</param>
/// <param name="MeetingPlace">Null clears the stored value.</param>
/// <param name="CostumeNote">Null clears the stored value.</param>
public sealed record UpdateEventRequest(
    string Name,
    DateTime DateFrom,
    DateTime DateTo,
    string? Place,
    string Recurrence,
    bool IsPublic,
    bool IsCancelled,
    string? Information = null,
    DateTime? MeetingAt = null,
    string? MeetingPlace = null,
    string? CostumeNote = null);
