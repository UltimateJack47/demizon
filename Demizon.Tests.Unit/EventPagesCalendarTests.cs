using System.Reflection;
using Demizon.Core.Services.GoogleCalendar;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Event;
using Demizon.Mvc.Pages.Admin.Event.Components;
using Demizon.Mvc.ViewModels;
using Demizon.Tests.Unit.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MudBlazor;

namespace Demizon.Tests.Unit;

/// <summary>
/// Úprava, zrušení a smazání akce na webu a Google události akce i zkoušek. Stránky se nevykreslují, dostanou skutečné služby
/// z jednoho scope (jako okruh Blazoru) a dialogy, které se hned potvrdí.
/// </summary>
[Collection("WebHost")]
public class EventPagesCalendarTests : IAsyncLifetime
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly DateTime Friday = new(2026, 6, 12);

    private readonly CalendarApiFactory _factory = new();
    private WebApplicationFactory<Program>? _recordingFactory;
    private IServiceScope _circuit = null!;
    private DateTime _newDay;

    public Task InitializeAsync()
    {
        OpenCircuit(_factory.Services);
        return Task.CompletedTask;
    }

    private void OpenCircuit(IServiceProvider services)
    {
        _circuit = services.CreateScope();
        // Snackbar potřebuje NavigationManager, který jinak inicializuje až okruh.
        ((IHostEnvironmentNavigationManager)_circuit.ServiceProvider.GetRequiredService<NavigationManager>())
            .Initialize("http://localhost/", "http://localhost/");
    }

    /// <summary>Okruh s kalendářem, který selže podle tokenu člena.</summary>
    private EventsApiTests.RecordingCalendar UseRecordingCalendar()
    {
        var calendar = new EventsApiTests.RecordingCalendar();
        _recordingFactory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGoogleCalendarService>();
            services.AddSingleton<IGoogleCalendarService>(calendar);
        }));
        _circuit.Dispose();
        OpenCircuit(_recordingFactory.Services);
        return calendar;
    }

    public Task DisposeAsync()
    {
        _circuit.Dispose();
        _recordingFactory?.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private T CreatePage<T>() where T : ComponentBase, new()
    {
        var page = new T();
        foreach (var property in typeof(T).GetProperties(Any)
                     .Where(p => p.GetCustomAttribute<InjectAttribute>() is not null))
        {
            property.SetValue(page, _circuit.ServiceProvider.GetRequiredService(property.PropertyType));
        }

        var dialogs = DispatchProxy.Create<IDialogService, MovingDialogs>();
        ((MovingDialogs)(object)dialogs).NewDay = () => _newDay;
        typeof(T).GetProperty("DialogService", Any)!.SetValue(page, dialogs);
        return page;
    }

    private Func<Task> EditOn(bool detail)
    {
        if (detail)
        {
            var page = CreatePage<Detail>();
            page.Id = _factory.EventId;
            return () => (Task)typeof(Detail).GetMethod("OpenEditDialog", Any)!.Invoke(page, [])!;
        }

        var list = CreatePage<ListEvents>();
        var row = new EventViewModel { Id = _factory.EventId };
        return () => (Task)typeof(ListEvents).GetMethod("OpenFormDialog", Any)!.Invoke(list, [row])!;
    }

    private async Task<Func<string, object[], Task>> OpenListAsync()
    {
        var list = CreatePage<ListEvents>();
        Task Call(string method, object[] args) => (Task)typeof(ListEvents).GetMethod(method, Any)!.Invoke(list, args)!;
        await Call("OnInitializedAsync", []);
        return Call;
    }

    private int SeedAttendee(string login, string googleToken)
    {
        using var db = _factory.NewContext();
        var attendance = new Attendance
        {
            Member = new Member
            {
                Name = login, Surname = "Test", Login = login, Email = $"{login}@demizon.test",
                PasswordHash = "x", Gender = Gender.Female,
                GoogleRefreshToken = googleToken, GoogleCalendarId = "primary",
            },
            EventId = _factory.EventId,
            Date = new DateTime(2026, 6, 1),
            Status = AttendanceStatus.Yes,
            GoogleEventId = $"gcal-{login}",
        };
        db.Attendances.Add(attendance);
        db.SaveChanges();
        return attendance.MemberId;
    }

    private async Task MoveToFridayWithRehearsalAsync()
    {
        await using var db = _factory.NewContext();
        var ev = db.Events.Single(e => e.Id == _factory.EventId);
        ev.DateFrom = Friday.AddHours(18);
        ev.DateTo = Friday.AddHours(20);
        db.Attendances.Add(new Attendance
        {
            MemberId = _factory.MemberId, Date = Friday, Status = AttendanceStatus.Yes,
        });
        await db.SaveChangesAsync();
    }

    private Event StoredEvent()
    {
        using var db = _factory.NewContext();
        return db.Events.Single(e => e.Id == _factory.EventId);
    }

    /// <summary>
    /// Akci mezi dvěma úpravami v jednom okruhu přesune mobil na pátek. Když ji web z pátku odsune,
    /// zkouška se vrací a s ní i její událost v kalendáři.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Uprava_vychazi_z_terminu_ktery_mezitim_zmenil_nekdo_jiny(bool detail)
    {
        var edit = EditOn(detail);
        _newDay = Friday.AddDays(-3);
        await edit();
        Assert.Equal(_newDay, StoredEvent().DateFrom.Date);

        await MoveToFridayWithRehearsalAsync();

        Assert.Empty(_factory.State.CreatedEvents);
        _newDay = Friday.AddDays(5);
        await edit();

        Assert.Equal(_newDay, StoredEvent().DateFrom.Date);
        Assert.Equal(["gcal-event-1"], _factory.State.CreatedEvents);
    }

    /// <summary>Seznam je načtený dřív, než akci mobil přesune na pátek. Bez ní se páteční zkouška vrací.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Zruseni_a_smazani_vychazi_z_terminu_ktery_mezitim_zmenil_nekdo_jiny(bool remove)
    {
        var call = await OpenListAsync();
        await MoveToFridayWithRehearsalAsync();

        await (remove ? call("RemoveEvent", [_factory.EventId]) : call("CancelEvent", [_factory.EventId, true]));

        await using var db = _factory.NewContext();
        Assert.Equal(!remove, await db.Events.AnyAsync(e => e.Id == _factory.EventId && e.IsCancelled));
        Assert.Equal(["gcal-event-1"], _factory.State.CreatedEvents);
    }

    [Theory]
    [InlineData(true, EventsApiTests.BrokenToken)]
    [InlineData(true, EventsApiTests.RevokedToken)]
    [InlineData(false, EventsApiTests.BrokenToken)]
    [InlineData(false, EventsApiTests.RevokedToken)]
    public async Task Uprava_zmeni_udalost_akce_v_kalendari_i_kdyz_jinemu_clenovi_selze(bool detail, string failingToken)
    {
        var failing = SeedAttendee("prvni", failingToken);
        SeedAttendee("druhy", "ok");
        var calendar = UseRecordingCalendar();
        _newDay = Friday.AddDays(5);

        await EditOn(detail)();

        Assert.Equal(_newDay, StoredEvent().DateFrom.Date);
        Assert.Equal(["gcal-druhy"], calendar.Updated);
        Assert.All(calendar.UpdatedDates, date => Assert.Equal(_newDay.AddHours(18), date));
        AssertDisconnected(failing, failingToken);
    }

    [Theory]
    [InlineData(EventsApiTests.BrokenToken)]
    [InlineData(EventsApiTests.RevokedToken)]
    public async Task Smazani_smaze_dochazku_i_udalost_v_kalendari_i_kdyz_jinemu_clenovi_selze(string failingToken)
    {
        var failing = SeedAttendee("prvni", failingToken);
        SeedAttendee("druhy", "ok");
        var calendar = UseRecordingCalendar();

        await (await OpenListAsync())("RemoveEvent", [_factory.EventId]);

        await using var db = _factory.NewContext();
        Assert.False(await db.Events.AnyAsync(e => e.Id == _factory.EventId));
        // Ani řádek bez akce, tvářil by se jako docházka na zkoušku.
        Assert.False(await db.Attendances.AnyAsync());
        Assert.Equal(["gcal-druhy"], calendar.Deleted);
        AssertDisconnected(failing, failingToken);
    }

    private void AssertDisconnected(int memberId, string token)
    {
        using var db = _factory.NewContext();
        Assert.Equal(token == EventsApiTests.RevokedToken,
            db.Members.Single(m => m.Id == memberId).GoogleRefreshToken is null);
    }

    /// <summary>Místo vykreslení se formulář hned uloží s novým termínem a dotazy se potvrdí.</summary>
    public class MovingDialogs : DispatchProxy
    {
        public Func<DateTime> NewDay { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IDialogService.ShowMessageBoxAsync))
                return Task.FromResult<bool?>(true);

            var dialog = new DialogReference(Guid.NewGuid(), (IDialogService)(object)this);
            if (targetMethod.GetGenericArguments() is [var type] && type == typeof(CancelEventDialog))
            {
                dialog.Dismiss(DialogResult.Ok(false));
                return Task.FromResult<IDialogReference>(dialog);
            }

            var model = (EventViewModel)args!.OfType<DialogParameters>().Single()["EventModel"]!;
            model.Date = new DateRange(NewDay().AddHours(18), NewDay().AddHours(20));
            dialog.Dismiss(DialogResult.Ok(new EventForm.EventFormResult(model, false)));
            return Task.FromResult<IDialogReference>(dialog);
        }
    }
}
