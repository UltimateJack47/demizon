using System.Net.Http.Headers;
using System.Net.Http.Json;
using Demizon.Common.Configuration;
using Demizon.Contracts.Notifications;
using Demizon.Dal.Entities;
using Demizon.Mvc.Services.Notification;
using Demizon.Tests.Web.Fakes;
using Demizon.Tests.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Web;

/// <summary>
/// Připomínka docházky jde jen tomu, od koho se odpověď čeká: ne externistovi ani členovi skrytému
/// v docházce. Všichni mají odběr, takže by jim push jinak opravdu odešel.
/// </summary>
[Collection("WebHost")]
public class AttendanceReminderRecipientsTests : IAsyncLifetime
{
    private readonly CalendarApiFactory _factory = new();
    private int _memberId;
    private int _externalId;
    private int _hiddenId;

    public async Task InitializeAsync()
    {
        var member = NewMember("prip-clen");
        var external = NewMember("prip-externista");
        external.IsExternal = true;
        var hidden = NewMember("prip-skryty");
        hidden.IsAttendanceVisible = false;

        await using var db = _factory.NewContext();
        db.Members.AddRange(member, external, hidden);
        await db.SaveChangesAsync();
        (_memberId, _externalId, _hiddenId) = (member.Id, external.Id, hidden.Id);
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    /// <summary>Klíče odběru jsou neplatné, takže odeslání skončí lokálně a nikam se nevolá.</summary>
    private static Member NewMember(string login) => new()
    {
        Name = login,
        Surname = "Testovaci",
        Login = login,
        Email = $"{login}@demizon.test",
        PasswordHash = "x",
        PushSubscriptions = [new PushSubscription { Endpoint = $"https://push.invalid/{login}", P256dh = "x", Auth = "x" }],
    };

    private async Task<int> AddEventAsync(DateTime from, DateTime createdAtUtc)
    {
        await using var db = _factory.NewContext();
        var ev = new Event { Name = "Slavnosti", DateFrom = from, DateTo = from.AddHours(3), CreatedAt = createdAtUtc };
        db.Events.Add(ev);
        await db.SaveChangesAsync();
        return ev.Id;
    }

    private async Task AnswerAsync(int? eventId, DateTime date, params int[] memberIds)
    {
        await using var db = _factory.NewContext();
        db.Attendances.AddRange(memberIds.Select(id => new Attendance
        {
            MemberId = id, EventId = eventId, Date = date, Status = AttendanceStatus.Yes,
        }));
        await db.SaveChangesAsync();
    }

    private async Task<NotifyMissingAttendanceResponse> NotifyAsync(
        string url, WebApplicationFactory<Program>? factory = null)
    {
        using var client = (factory ?? _factory).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _factory.MemberToken());
        var response = await client.PostAsync(url, null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<NotifyMissingAttendanceResponse>())!;
    }

    private Task RunScheduleAsync(DateTime utcNow) =>
        new UnifiedNotificationService(
                _factory.Services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<UnifiedNotificationService>.Instance)
            .RunCheckAsync(utcNow, CancellationToken.None);

    private async Task<List<int?>> RemindedAsync(NotificationType type)
    {
        await using var db = _factory.NewContext();
        return await db.SentNotifications.Where(n => n.NotificationType == type)
            .Select(n => n.MemberId).Distinct().OrderBy(id => id).ToListAsync();
    }

    private static DateTime FutureFriday()
    {
        var day = DateTime.Today.AddDays(14);
        while (day.DayOfWeek != DayOfWeek.Friday)
            day = day.AddDays(1);
        return day;
    }

    // ------------------------------------------------ ruční

    [Fact]
    public async Task Rucni_pripominka_akce()
    {
        var eventId = await AddEventAsync(DateTime.Today.AddDays(20).AddHours(18), DateTime.UtcNow);

        var response = await NotifyAsync($"/api/events/{eventId}/notify-missing-attendance");

        Assert.Equal([_factory.MemberId, _memberId], await RemindedAsync(NotificationType.EventManualReminder));
        // Člen z továrny nemá zařízení a druhému odeslání selže, vynechaní se nepočítají nikam.
        Assert.Equal(new NotifyMissingAttendanceResponse(0, 0, 2), response);
    }

    [Fact]
    public async Task Rucni_pripominka_zkousky()
    {
        var friday = FutureFriday();

        var response = await NotifyAsync($"/api/events/rehearsals/notify-missing-attendance?date={friday:yyyy-MM-dd}");

        Assert.Equal([_factory.MemberId, _memberId], await RemindedAsync(NotificationType.EventManualReminder));
        Assert.Equal(new NotifyMissingAttendanceResponse(0, 0, 2), response);
    }

    [Fact]
    public async Task Vynechany_clen_s_vyplnenou_dochazkou_se_pocita_mezi_vyplnene()
    {
        var from = DateTime.Today.AddDays(20).AddHours(18);
        var eventId = await AddEventAsync(from, DateTime.UtcNow);
        await AnswerAsync(eventId, from, _externalId, _hiddenId);

        var response = await NotifyAsync($"/api/events/{eventId}/notify-missing-attendance");

        Assert.Equal(new NotifyMissingAttendanceResponse(0, 2, 2), response);
    }

    /// <summary>
    /// Záznam o odeslání vznikne i členovi, kterému odeslání selhalo: plánovač by mu jinak poslal další připomínku.
    /// </summary>
    [Fact]
    public async Task Pocet_upozornenych_nezahrnuje_clena_kteremu_odeslani_selhalo()
    {
        await using var browser = await LocalPushReceiver.StartAsync();
        var keys = WebPush.VapidHelper.GenerateVapidKeys();
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.PostConfigure<VapidSettings>(o => (o.PublicKey, o.PrivateKey) = (keys.PublicKey, keys.PrivateKey))));
        var reached = NewMember("prip-dosazeny");
        // Jeden funkční odběr stačí, nezáleží na pořadí.
        reached.PushSubscriptions.Insert(0, browser.NewSubscription("prvni"));
        await using (var db = _factory.NewContext())
        {
            db.Members.Add(reached);
            await db.SaveChangesAsync();
        }
        var eventId = await AddEventAsync(DateTime.Today.AddDays(20).AddHours(18), DateTime.UtcNow);

        var response = await NotifyAsync($"/api/events/{eventId}/notify-missing-attendance", factory);

        Assert.Equal(new NotifyMissingAttendanceResponse(1, 0, 2), response);
        Assert.Single(browser.Payloads);
        Assert.Equal([_factory.MemberId, _memberId, reached.Id], await RemindedAsync(NotificationType.EventManualReminder));
    }

    // ------------------------------------------------ automatické

    [Fact]
    public async Task Automaticka_pripominka_akce()
    {
        await AddEventAsync(new DateTime(2026, 7, 15, 18, 0, 0), new DateTime(2026, 1, 5, 8, 0, 0, DateTimeKind.Utc));

        await RunScheduleAsync(new DateTime(2026, 6, 15, 15, 0, 0, DateTimeKind.Utc));

        Assert.Equal([_factory.MemberId, _memberId], await RemindedAsync(NotificationType.EventReminder30Days));
    }

    [Fact]
    public async Task Automaticka_pripominka_zkousky()
    {
        await RunScheduleAsync(new DateTime(2026, 6, 7, 15, 0, 0, DateTimeKind.Utc));

        Assert.Equal([_factory.MemberId, _memberId], await RemindedAsync(NotificationType.RehearsalReminder5Days));
    }
}
