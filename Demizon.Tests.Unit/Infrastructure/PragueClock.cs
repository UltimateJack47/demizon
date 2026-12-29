namespace Demizon.Tests.Unit.Infrastructure;

/// <summary>Místní čas souboru, ve kterém jsou začátky akcí a zkoušek. Nezávisí na pásmu stroje.</summary>
internal static class PragueClock
{
    public static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(
        DateTime.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague"));
}
