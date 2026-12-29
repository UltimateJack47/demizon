using System.Reflection;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Attendance;
using Demizon.Mvc.ViewModels;
using Demizon.Tests.Unit.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Demizon.Tests.Unit;

/// <summary>
/// Google část webové docházky. Komponenta se nevykresluje: dostane skutečné služby
/// z hostu a volá se jen její synchronizace, která běží po uložení docházky.
/// </summary>
[Collection("WebHost")]
public class MemberAttendanceCalendarTests : IDisposable
{
    private readonly CalendarApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private async Task<int> SeedAttendanceAsync()
    {
        await using var db = _factory.NewContext();
        var attendance = new Attendance
        {
            MemberId = _factory.MemberId,
            EventId = _factory.EventId,
            Date = new DateTime(2026, 6, 1, 18, 0, 0),
            Status = AttendanceStatus.No,
            GoogleEventId = "gcal-event-1",
        };
        db.Attendances.Add(attendance);
        await db.SaveChangesAsync();
        return attendance.Id;
    }

    private async Task SyncDeclinedAsync(int attendanceId)
    {
        using var scope = _factory.Services.CreateScope();
        // Snackbar potřebuje NavigationManager, který jinak inicializuje až okruh.
        ((IHostEnvironmentNavigationManager)scope.ServiceProvider.GetRequiredService<NavigationManager>())
            .Initialize("http://localhost/", "http://localhost/");

        var page = new MemberAttendance();
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        foreach (var property in typeof(MemberAttendance).GetProperties(instance)
                     .Where(p => p.GetCustomAttribute<InjectAttribute>() is not null))
        {
            property.SetValue(page, scope.ServiceProvider.GetRequiredService(property.PropertyType));
        }

        typeof(MemberAttendance).GetProperty("LoggedUser", instance)!
            .SetValue(page, new MemberViewModel { Id = _factory.MemberId });

        await page.SyncGoogleCalendarAsync(
            new AttendanceViewModel { Id = attendanceId, GoogleEventId = "gcal-event-1" },
            AttendanceStatus.No, "gcal-event-1");
    }

    private async Task<string?> StoredGoogleEventIdAsync()
    {
        await using var db = _factory.NewContext();
        return (await db.Attendances.AsNoTracking().SingleAsync()).GoogleEventId;
    }

    [Fact]
    public async Task Neuspesne_smazani_udalosti_necha_ID_v_dochazce()
    {
        var id = await SeedAttendanceAsync();
        _factory.State.FailCalendarDelete = true;

        await SyncDeclinedAsync(id);

        Assert.Equal("gcal-event-1", await StoredGoogleEventIdAsync());
    }

    [Fact]
    public async Task Uspesne_smazani_udalosti_ID_vynuluje()
    {
        var id = await SeedAttendanceAsync();

        await SyncDeclinedAsync(id);

        Assert.Equal(["gcal-event-1"], _factory.State.DeletedEvents);
        Assert.Null(await StoredGoogleEventIdAsync());
    }

    [Fact]
    public async Task Odvolany_token_odpoji_kalendar_a_ID_necha()
    {
        var id = await SeedAttendanceAsync();
        _factory.State.ThrowTokenRevoked = true;

        await SyncDeclinedAsync(id);

        Assert.Equal("gcal-event-1", await StoredGoogleEventIdAsync());
        await using var db = _factory.NewContext();
        Assert.Null((await db.Members.AsNoTracking().SingleAsync(m => m.Id == _factory.MemberId)).GoogleRefreshToken);
    }
}
