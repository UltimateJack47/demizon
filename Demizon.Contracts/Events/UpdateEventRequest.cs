namespace Demizon.Contracts.Events;

/// <param name="Information">
/// Null (or missing, from a client that does not know the field) keeps the stored text; an empty string clears it.
/// </param>
public sealed record UpdateEventRequest(
    string Name,
    DateTime DateFrom,
    DateTime DateTo,
    string? Place,
    string Recurrence,
    bool IsPublic,
    bool IsCancelled,
    string? Information = null);
