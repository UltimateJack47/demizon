using System.Text.Json;
using System.Text.Json.Serialization;
using Demizon.Dal.Entities;

namespace Demizon.Mvc.Services.Notification;

/// <summary>Push subscription as the browser serialises it (<c>demizonPush.getSubscription</c>).</summary>
public sealed record BrowserPushSubscription(
    [property: JsonPropertyName("endpoint")] string Endpoint,
    [property: JsonPropertyName("keys")] BrowserPushSubscription.PushKeys Keys)
{
    public sealed record PushKeys(
        [property: JsonPropertyName("p256dh")] string P256dh,
        [property: JsonPropertyName("auth")] string Auth);

    public static BrowserPushSubscription Parse(string json) =>
        JsonSerializer.Deserialize<BrowserPushSubscription>(json)!;

    public PushSubscription ToEntity(int memberId) => new()
    {
        MemberId = memberId,
        Endpoint = Endpoint,
        P256dh = Keys.P256dh,
        Auth = Keys.Auth,
    };
}

/// <summary>
/// Who turned notifications on in this browser and with which password (<c>PasswordFingerprint</c>), <c>null</c> once
/// the member signed out here. Kept in <c>localStorage</c>, see <c>PushSubscriptionRestore.razor</c>.
/// </summary>
public sealed record PushOwner(int MemberId, string? Fingerprint);
