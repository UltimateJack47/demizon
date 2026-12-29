namespace Demizon.Contracts.Events;

public sealed record CreateEventRequest(
    string Name,
    DateTime DateFrom,
    DateTime DateTo,
    string? Place,
    string Recurrence,
    string? Information = null);
