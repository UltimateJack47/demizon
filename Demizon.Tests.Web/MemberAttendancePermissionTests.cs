using System.Reflection;
using System.Security.Claims;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Attendance;
using Demizon.Mvc.ViewModels;
using Demizon.Tests.Web.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Demizon.Tests.Web;

/// <summary>
/// Kdo smí ve webové docházce změnit čí buňku. Stránka se nevykresluje: přihlášení dostane jako claimy
/// a test volá metodu, kterou volá kliknutí na buňku. Dialog, který by se otevřel, hned vrátí odpověď.
/// </summary>
[Collection("WebHost")]
public class MemberAttendancePermissionTests : IAsyncLifetime
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private const string ActorLogin = "prava-prihlaseny";

    private static readonly DateTime EventDay = new(2026, 6, 13, 18, 0, 0);

    private readonly CalendarApiFactory _factory = new();
    private readonly MemberAttendance _page = new();
    private IServiceScope _circuit = null!;
    private int _actorId;
    private int _otherId;
    private int _hiddenId;
    private int _eventId;
    private int _cancelledEventId;
    private int _openedDialogs;
    private bool _reset;

    public async Task InitializeAsync()
    {
        var actor = NewMember(ActorLogin);
        var other = NewMember("prava-cizi");
        var hidden = NewMember("prava-skryty");
        hidden.IsAttendanceVisible = false;
        var ev = new Event { Name = "Akce", DateFrom = EventDay, DateTo = EventDay.AddHours(2) };
        var cancelled = new Event
        {
            Name = "Zrušená akce", DateFrom = EventDay.AddDays(7), DateTo = EventDay.AddDays(7).AddHours(2), IsCancelled = true,
        };
        await using (var db = _factory.NewContext())
        {
            db.AddRange(actor, other, hidden, ev, cancelled);
            await db.SaveChangesAsync();
        }

        (_actorId, _otherId, _hiddenId) = (actor.Id, other.Id, hidden.Id);
        (_eventId, _cancelledEventId) = (ev.Id, cancelled.Id);

        _circuit = _factory.Services.CreateScope();
        ((IHostEnvironmentNavigationManager)_circuit.ServiceProvider.GetRequiredService<NavigationManager>())
            .Initialize("http://localhost/", "http://localhost/");
        foreach (var property in typeof(MemberAttendance).GetProperties(Any)
                     .Where(p => p.GetCustomAttribute<InjectAttribute>() is not null))
        {
            property.SetValue(_page, _circuit.ServiceProvider.GetRequiredService(property.PropertyType));
        }

        var dialogs = DispatchProxy.Create<IDialogService, MemberAttendanceCalendarTests.AnsweringDialogs>();
        ((MemberAttendanceCalendarTests.AnsweringDialogs)(object)dialogs).Answer = model =>
        {
            _openedDialogs++;
            model.Status = AttendanceStatus.Yes;
            return _reset ? null : model;
        };
        Property("DialogService").SetValue(_page, dialogs);
    }

    public Task DisposeAsync()
    {
        _circuit.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static Member NewMember(string login) => new()
    {
        Name = login,
        Surname = "Testovaci",
        Login = login,
        Email = $"{login}@demizon.test",
        PasswordHash = "x",
        Gender = Gender.Male,
    };

    private static PropertyInfo Property(string name) => typeof(MemberAttendance).GetProperty(name, Any)!;

    private Task CallAsync(string method, params object[] args) =>
        (Task)typeof(MemberAttendance).GetMethod(method, Any)!.Invoke(_page, args)!;

    /// <summary>Otevře stránku v červnu 2026 jako člen se zadanými rolemi.</summary>
    private async Task OpenAsAsync(params UserRole[] roles)
    {
        var claims = roles.Select(r => new Claim(ClaimTypes.Role, r.ToString()))
            .Append(new Claim(ClaimTypes.PrimarySid, _actorId.ToString()));
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        Property("AuthenticationState").SetValue(_page, Task.FromResult(new AuthenticationState(user)));

        await CallAsync("OnInitializedAsync");
        Property("CurrentMonth").SetValue(_page, new DateTime(2026, 6, 1));
        await CallAsync("LoadData");
        await CallAsync("LoadTableData");
    }

    private Task ClickAsync(int memberId, Func<AttendanceViewModel, bool> column)
    {
        var member = ((List<MemberViewModel>)Property("TableMembers").GetValue(_page)!).Single(m => m.Id == memberId);
        var col = ((List<AttendanceViewModel>)Property("Attendances").GetValue(_page)!).First(column);
        return CallAsync("SetAttendanceMember", member, col);
    }

    private Task ClickEventAsync(int memberId) => ClickAsync(memberId, c => c.EventId == _eventId);

    private Task ClickRehearsalAsync(int memberId) => ClickAsync(memberId, c => c.EventId is null);

    private async Task SeedAttendanceAsync(int memberId)
    {
        await using var db = _factory.NewContext();
        db.Attendances.Add(new Attendance
        {
            MemberId = memberId, EventId = _eventId, Date = EventDay, Status = AttendanceStatus.Maybe, Comment = "přijdu později",
        });
        await db.SaveChangesAsync();
    }

    private async Task<List<Attendance>> StoredAsync()
    {
        await using var db = _factory.NewContext();
        return await db.Attendances.AsNoTracking().ToListAsync();
    }

    public static TheoryData<UserRole[]> NonAdmins => new()
    {
        Array.Empty<UserRole>(),
        new[] { UserRole.Leader },
        new[] { UserRole.ContentManager },
        new[] { UserRole.CostumeKeeper },
        new[] { UserRole.Leader, UserRole.ContentManager, UserRole.CostumeKeeper },
    };

    // ------------------------------------------------ AC1, AC2

    [Theory]
    [MemberData(nameof(NonAdmins))]
    public async Task Kdo_neni_admin_cizi_dochazku_nezalozi(UserRole[] roles)
    {
        await OpenAsAsync(roles);

        await ClickEventAsync(_otherId);
        await ClickRehearsalAsync(_otherId);

        Assert.Equal(0, _openedDialogs);
        Assert.Empty(await StoredAsync());
    }

    [Theory]
    [MemberData(nameof(NonAdmins))]
    public async Task Kdo_neni_admin_cizi_dochazku_neupravi_ani_neresetuje(UserRole[] roles)
    {
        await SeedAttendanceAsync(_otherId);
        await OpenAsAsync(roles);

        await ClickEventAsync(_otherId);
        _reset = true;
        await ClickEventAsync(_otherId);

        Assert.Equal(0, _openedDialogs);
        var stored = Assert.Single(await StoredAsync());
        Assert.Equal(AttendanceStatus.Maybe, stored.Status);
        Assert.Equal("přijdu později", stored.Comment);
    }

    // ------------------------------------------------ AC3

    [Fact]
    public async Task Admin_zalozi_upravi_i_resetuje_cizi_dochazku()
    {
        await SeedAttendanceAsync(_otherId);
        await OpenAsAsync(UserRole.Admin);

        await ClickEventAsync(_otherId);
        await ClickRehearsalAsync(_otherId);

        var stored = await StoredAsync();
        Assert.Equal(2, stored.Count);
        Assert.All(stored, a => Assert.Equal((_otherId, AttendanceStatus.Yes), (a.MemberId, a.Status)));

        _reset = true;
        await ClickEventAsync(_otherId);

        Assert.Null(Assert.Single(await StoredAsync()).EventId);
    }

    // ------------------------------------------------ AC4

    [Theory]
    [MemberData(nameof(NonAdmins))]
    public async Task Vlastni_dochazku_zalozi_i_resetuje_kazdy(UserRole[] roles)
    {
        await OpenAsAsync(roles);

        await ClickEventAsync(_actorId);

        var stored = Assert.Single(await StoredAsync());
        Assert.Equal((_actorId, AttendanceStatus.Yes), (stored.MemberId, stored.Status));

        _reset = true;
        await ClickEventAsync(_actorId);

        Assert.Empty(await StoredAsync());
    }

    // ------------------------------------------------ dosavadní pravidla

    [Fact]
    public async Task Zruseny_sloupec_a_skryteho_clena_nezmeni_ani_admin()
    {
        await OpenAsAsync(UserRole.Admin);

        await ClickAsync(_otherId, c => c.EventId == _cancelledEventId);
        await ClickEventAsync(_hiddenId);

        Assert.Equal(0, _openedDialogs);
        Assert.Empty(await StoredAsync());
    }
}
