using Demizon.Core.Services.Storage;
using Demizon.Dal.Entities;
using Demizon.Mvc.Services.Notification;
using Demizon.Tests.Unit.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Unit;

/// <summary>
/// Kdy odcházejí automatické notifikace. Čas se předává jako UTC, pravidla jsou v pražském:
/// 17:00 je 15:00 UTC v létě a 16:00 UTC v zimě. Pátky: 16. 1. a 12. 6. 2026.
/// </summary>
[Collection("WebHost")]
public class NotificationScheduleTests : IDisposable
{
    private static readonly DateTime SummerFriday = new(2026, 6, 12);
    private static readonly DateTime WinterFriday = new(2026, 1, 16);

    private readonly CalendarApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static DateTime Utc(int month, int day, int hour, int minute = 0) =>
        new(2026, month, day, hour, minute, 0, DateTimeKind.Utc);

    private Task RunAsync(DateTime utcNow) =>
        new UnifiedNotificationService(
                _factory.Services.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<UnifiedNotificationService>.Instance)
            .RunCheckAsync(utcNow, CancellationToken.None);

    private async Task<List<SentNotification>> SentAsync()
    {
        await using var db = _factory.NewContext();
        return await db.SentNotifications.AsNoTracking().ToListAsync();
    }

    private async Task AddSentAsync(NotificationType type, DateTime rehearsal)
    {
        await using var db = _factory.NewContext();
        db.SentNotifications.Add(new SentNotification
        {
            MemberId = _factory.MemberId,
            RehearsalDate = rehearsal,
            NotificationType = type,
            SentAt = Utc(6, 1, 8),
        });
        await db.SaveChangesAsync();
    }

    private async Task<int> AddEventAsync(DateTime from, DateTime createdAtUtc)
    {
        await using var db = _factory.NewContext();
        var ev = new Event { Name = "Slavnosti", DateFrom = from, DateTo = from.AddHours(3), CreatedAt = createdAtUtc };
        db.Events.Add(ev);
        await db.SaveChangesAsync();
        return ev.Id;
    }

    // ------------------------------------------------ zkoušky

    [Fact]
    public async Task Pripominka_zkousky_ceka_na_17_hodin_v_lete()
    {
        await RunAsync(Utc(6, 7, 14, 59));
        Assert.Empty(await SentAsync());

        await RunAsync(Utc(6, 7, 15));
        var sent = Assert.Single(await SentAsync());
        Assert.Equal(NotificationType.RehearsalReminder5Days, sent.NotificationType);
        Assert.Equal(SummerFriday, sent.RehearsalDate);

        await RunAsync(Utc(6, 7, 16));
        Assert.Single(await SentAsync());
    }

    [Fact]
    public async Task Pripominka_zkousky_ceka_na_17_hodin_v_zime()
    {
        await RunAsync(Utc(1, 11, 15, 59));
        Assert.Empty(await SentAsync());

        await RunAsync(Utc(1, 11, 16));
        Assert.Equal(WinterFriday, Assert.Single(await SentAsync()).RehearsalDate);
    }

    [Theory]
    [InlineData(7, 21, NotificationType.RehearsalReminder5Days)] // týž večer ve 23:00
    [InlineData(8, 15, NotificationType.RehearsalReminder5Days)] // další den v 17:00
    [InlineData(12, 15, NotificationType.RehearsalReminder1Day)] // v pátek ještě před zkouškou
    public async Task Zmeskany_beh_se_dozene(int day, int utcHour, NotificationType expected)
    {
        await RunAsync(Utc(6, day, utcHour));

        var sent = Assert.Single(await SentAsync(), n => n.RehearsalDate == SummerFriday);
        Assert.Equal(expected, sent.NotificationType);
    }

    [Fact]
    public async Task Po_zacatku_zkousky_uz_pripominka_neodejde()
    {
        await RunAsync(Utc(6, 12, 17, 30));

        Assert.DoesNotContain(await SentAsync(), n => n.RehearsalDate == SummerFriday);
    }

    [Fact]
    public async Task Rucni_pripominka_zkousky_potlaci_automaticke_milniky()
    {
        await AddSentAsync(NotificationType.EventManualReminder, SummerFriday);

        await RunAsync(Utc(6, 7, 15));
        await RunAsync(Utc(6, 9, 15));
        await RunAsync(Utc(6, 11, 15));

        Assert.Equal(NotificationType.EventManualReminder, Assert.Single(await SentAsync()).NotificationType);
    }

    [Fact]
    public async Task Rucni_pripominka_jine_zkousky_automatickou_nepotlaci()
    {
        await AddSentAsync(NotificationType.EventManualReminder, SummerFriday.AddDays(-7));

        await RunAsync(Utc(6, 7, 15));

        Assert.Single(await SentAsync(), n => n.NotificationType == NotificationType.RehearsalReminder5Days);
    }

    // ------------------------------------------------ akce

    [Fact]
    public async Task Milnik_akce_ceka_na_17_hodin()
    {
        var eventId = await AddEventAsync(new DateTime(2026, 7, 15, 18, 0, 0), Utc(1, 5, 8));

        await RunAsync(Utc(6, 15, 14, 59));
        Assert.DoesNotContain(await SentAsync(), n => n.NotificationType == NotificationType.EventReminder30Days);

        await RunAsync(Utc(6, 15, 15));
        await RunAsync(Utc(6, 15, 16));
        var sent = Assert.Single(await SentAsync(), n => n.NotificationType == NotificationType.EventReminder30Days);
        Assert.Equal(eventId, sent.EventId);
    }

    [Theory]
    [InlineData(45, new[] { NotificationType.EventReminder30Days, NotificationType.EventReminder14Days })]
    [InlineData(20, new[] { NotificationType.EventReminder14Days })]
    [InlineData(60, new[] { NotificationType.EventReminder30Days, NotificationType.EventReminder14Days })]
    [InlineData(61, new[]
    {
        NotificationType.EventReminder60Days, NotificationType.EventReminder30Days, NotificationType.EventReminder14Days
    })]
    public async Task Milnik_ktery_pri_zalozeni_uz_minul_se_preskoci(int daysAhead, NotificationType[] expected)
    {
        var created = Utc(6, 1, 8);
        var eventId = await AddEventAsync(created.Date.AddDays(daysAhead).AddHours(18), created);

        for (var day = 0; day < daysAhead; day++)
            await RunAsync(created.Date.AddDays(day).AddHours(15));

        var milestones = (await SentAsync())
            .Where(n => n.EventId == eventId && n.NotificationType != NotificationType.NewEvent)
            .OrderBy(n => n.SentAt)
            .Select(n => n.NotificationType);
        Assert.Equal(expected, milestones);
    }

    [Fact]
    public async Task Den_zalozeni_akce_se_pocita_v_prazskem_case()
    {
        // Založená 31. 5. v 0:30 pražského času, tedy přesně 30 dní předem: milník 30 dní už pokryla „Nová akce“.
        var eventId = await AddEventAsync(new DateTime(2026, 6, 30, 18, 0, 0), Utc(5, 30, 22, 30));

        await RunAsync(Utc(5, 31, 15));

        var sent = Assert.Single(await SentAsync(), n => n.EventId == eventId);
        Assert.Equal(NotificationType.NewEvent, sent.NotificationType);
    }

    [Fact]
    public async Task Nova_akce_na_17_hodin_neceka()
    {
        var eventId = await AddEventAsync(new DateTime(2026, 12, 20, 18, 0, 0), Utc(6, 1, 6));

        await RunAsync(Utc(6, 1, 7));

        var sent = Assert.Single(await SentAsync());
        Assert.Equal(NotificationType.NewEvent, sent.NotificationType);
        Assert.Equal(eventId, sent.EventId);
    }

    /// <summary>Akce začíná v 18:00 pražského času, tedy v 16:00 UTC.</summary>
    [Theory]
    [InlineData(15, 59, true)]
    [InlineData(16, 0, false)]
    public async Task Nova_akce_po_zacatku_akce_uz_neodejde(int utcHour, int utcMinute, bool sent)
    {
        var eventId = await AddEventAsync(new DateTime(2026, 6, 10, 18, 0, 0), Utc(6, 10, 14, 30));

        await RunAsync(Utc(6, 10, utcHour, utcMinute));

        Assert.Equal(sent, (await SentAsync()).Any(n =>
            n.EventId == eventId && n.NotificationType == NotificationType.NewEvent));
    }

    [Fact]
    public async Task Nova_akce_se_po_uklidu_starych_zaznamu_neposle_znovu()
    {
        var created = DateTime.UtcNow.AddDays(-200);
        await AddEventAsync(DateTime.UtcNow.AddDays(100), created);
        await RunAsync(created.AddHours(2));
        Assert.Single(await SentAsync(), n => n.NotificationType == NotificationType.NewEvent);

        using (var scope = _factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IDiskMaintenanceService>().RunCycleAsync();
        await RunAsync(DateTime.UtcNow);

        var sent = Assert.Single(await SentAsync(), n => n.NotificationType == NotificationType.NewEvent);
        Assert.Equal(created.AddHours(2), sent.SentAt, TimeSpan.FromSeconds(1));
    }
}
