using Demizon.Common;

namespace Demizon.Core.Services.Event;

/// <summary>Pravidla akce společná pro API i webový formulář.</summary>
public static class EventRules
{
    /// <summary>Sraz smí být nejpozději na začátku akce. Oba časy jsou místní, bez srazu je vše v pořádku.</summary>
    public static Result ValidateMeeting(DateTime dateFrom, DateTime? meetingAt) =>
        meetingAt > dateFrom
            ? Result.Rejected("Sraz nemůže být po začátku akce.")
            : Result.Ok();
}
