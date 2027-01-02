using Demizon.Common.Configuration;

namespace Demizon.Mvc.Extensions;

public static class TimeProviderExtensions
{
    /// <summary>
    /// Current time of the ensemble (<c>GoogleCalendar:TimeZone</c>), the one events and rehearsals are stored in.
    /// The server runs in UTC, so <see cref="DateTime.Today"/> is still yesterday there shortly after midnight.
    /// </summary>
    public static DateTime GetEnsembleNow(this TimeProvider timeProvider, GoogleCalendarSettings settings) =>
        TimeZoneInfo.ConvertTimeFromUtc(timeProvider.GetUtcNow().UtcDateTime,
            TimeZoneInfo.FindSystemTimeZoneById(settings.TimeZone));
}
