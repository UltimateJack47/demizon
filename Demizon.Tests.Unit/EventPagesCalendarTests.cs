using System.Reflection;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Event;
using Demizon.Mvc.Pages.Admin.Event.Components;
using Demizon.Mvc.ViewModels;
using Demizon.Tests.Unit.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Demizon.Tests.Unit;

/// <summary>
/// Úprava akce na webu a Google události zkoušek. Stránky se nevykreslují, dostanou skutečné služby
/// z jednoho scope (jako okruh Blazoru) a formulář, který hned vrátí nový termín.
/// </summary>
[Collection("WebHost")]
public class EventPagesCalendarTests : IAsyncLifetime
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly DateTime Friday = new(2026, 6, 12);

    private readonly CalendarApiFactory _factory = new();
    private IServiceScope _circuit = null!;
    private DateTime _newDay;

    public Task InitializeAsync()
    {
        _circuit = _factory.Services.CreateScope();
        // Snackbar potřebuje NavigationManager, který jinak inicializuje až okruh.
        ((IHostEnvironmentNavigationManager)_circuit.ServiceProvider.GetRequiredService<NavigationManager>())
            .Initialize("http://localhost/", "http://localhost/");
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _circuit.Dispose();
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

        await using (var db = _factory.NewContext())
        {
            var ev = db.Events.Single(e => e.Id == _factory.EventId);
            ev.DateFrom = Friday.AddHours(18);
            ev.DateTo = Friday.AddHours(20);
            db.Attendances.Add(new Attendance
            {
                MemberId = _factory.MemberId, Date = Friday, Status = AttendanceStatus.Yes,
            });
            await db.SaveChangesAsync();
        }

        Assert.Empty(_factory.State.CreatedEvents);
        _newDay = Friday.AddDays(5);
        await edit();

        Assert.Equal(_newDay, StoredEvent().DateFrom.Date);
        Assert.Equal(["gcal-event-1"], _factory.State.CreatedEvents);
    }

    /// <summary>Místo vykreslení formuláře ho hned uloží s novým termínem.</summary>
    public class MovingDialogs : DispatchProxy
    {
        public Func<DateTime> NewDay { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var model = (EventViewModel)args!.OfType<DialogParameters>().Single()["EventModel"]!;
            model.Date = new DateRange(NewDay().AddHours(18), NewDay().AddHours(20));
            var dialog = new DialogReference(Guid.NewGuid(), (IDialogService)(object)this);
            dialog.Dismiss(DialogResult.Ok(new EventForm.EventFormResult(model, false)));
            return Task.FromResult<IDialogReference>(dialog);
        }
    }
}
