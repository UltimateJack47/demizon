namespace Demizon.Contracts.Events;

/// <summary>Replaces the whole program.</summary>
/// <param name="Version"><see cref="EventProgramDto.Version"/> the edit started from.</param>
public sealed record UpdateEventProgramRequest(string Version, List<EventProgramItemDto> Items);
