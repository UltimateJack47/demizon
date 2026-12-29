using System.Reflection;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Attendance;
using Demizon.Mvc.ViewModels;
using Demizon.Tests.Unit.Fakes;
using Demizon.Tests.Unit.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor;

namespace Demizon.Tests.Unit;

/// <summary>
/// Webová docházka: Google část a akce změněná odjinud. Komponenta se nevykresluje: dostane skutečné služby
/// z jednoho scope (jako okruh Blazoru) a dialog, který hned vrátí zadanou odpověď.
/// Úpravy jdou stejnou cestou jako kliknutí na buňku, bez obnovení stránky mezi nimi.
/// </summary>
[Collection("WebHost")]
public class MemberAttendanceCalendarTests : IAsyncLifetime
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private readonly CalendarApiFactory _factory = new();
    private readonly RecordingLogger<MemberAttendance> _log = new();
    private readonly MemberAttendance _page = new();
    private IServiceScope _circuit = null!;
    private Func<AttendanceViewModel, AttendanceViewModel?> _answer = null!;

    public async Task InitializeAsync()
    {
        _circuit = _factory.Services.CreateScope();
        // Snackbar potřebuje NavigationManager, který jinak inicializuje až okruh.
        ((IHostEnvironmentNavigationManager)_circuit.ServiceProvider.GetRequiredService<NavigationManager>())
            .Initialize("http://localhost/", "http://localhost/");

        foreach (var property in typeof(MemberAttendance).GetProperties(Any)
                     .Where(p => p.GetCustomAttribute<InjectAttribute>() is not null))
        {
            property.SetValue(_page, _circuit.ServiceProvider.GetRequiredService(property.PropertyType));
        }

        var dialogs = DispatchProxy.Create<IDialogService, AnsweringDialogs>();
        ((AnsweringDialogs)(object)dialogs).Answer = model => _answer(model);
        Property("DialogService").SetValue(_page, dialogs);
        Property("Logger").SetValue(_page, _log);
        Property("LoggedUser").SetValue(_page, new MemberViewModel { Id = _factory.MemberId });
        Property("CurrentMonth").SetValue(_page, new DateTime(2026, 6, 1));

        await CallAsync("LoadData");
        await CallAsync("LoadTableData");
    }

    public Task DisposeAsync()
    {
        _circuit.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static PropertyInfo Property(string name) => typeof(MemberAttendance).GetProperty(name, Any)!;

    private Task CallAsync(string method, params object[] args) =>
        (Task)typeof(MemberAttendance).GetMethod(method, Any)!.Invoke(_page, args)!;

    private List<AttendanceViewModel> Columns() => (List<AttendanceViewModel>)Property("Attendances").GetValue(_page)!;

    private Task ClickOwnCellAsync()
    {
        var self = ((List<MemberViewModel>)Property("TableMembers").GetValue(_page)!)
            .Single(m => m.Id == _factory.MemberId);
        var column = Columns().Single(a => a.EventId == _factory.EventId);
        return CallAsync("SetAttendanceMember", self, column);
    }

    private Task SetStatusAsync(AttendanceStatus status)
    {
        _answer = model =>
        {
            model.Status = status;
            return model;
        };
        return ClickOwnCellAsync();
    }

    private Task ResetAsync()
    {
        _answer = _ => null;
        return ClickOwnCellAsync();
    }

    private async Task<Attendance?> StoredAsync()
    {
        await using var db = _factory.NewContext();
        return await db.Attendances.AsNoTracking().SingleOrDefaultAsync();
    }

    private IEnumerable<string?> Messages() =>
        _circuit.ServiceProvider.GetRequiredService<ISnackbar>().ShownSnackbars.Select(s => s.Message);

    // ------------------------------------------------ dvě úpravy za sebou

    [Fact]
    public async Task Druha_uprava_nove_dochazky_udalost_smaze()
    {
        await SetStatusAsync(AttendanceStatus.Yes);
        Assert.Equal("gcal-event-1", (await StoredAsync())!.GoogleEventId);

        await SetStatusAsync(AttendanceStatus.No);

        Assert.Equal(["gcal-event-1"], _factory.State.DeletedEvents);
        Assert.Null((await StoredAsync())!.GoogleEventId);
    }

    [Fact]
    public async Task Druhe_ulozeni_ano_necha_ID_a_nevytvori_dalsi_udalost()
    {
        await SetStatusAsync(AttendanceStatus.Yes);

        await SetStatusAsync(AttendanceStatus.Yes);

        Assert.Equal(["gcal-event-1"], _factory.State.CreatedEvents);
        Assert.Equal("gcal-event-1", (await StoredAsync())!.GoogleEventId);
    }

    [Fact]
    public async Task Ano_po_smazani_vytvori_novou_udalost()
    {
        await SetStatusAsync(AttendanceStatus.Yes);
        await SetStatusAsync(AttendanceStatus.No);
        _factory.State.CreatedEventId = "gcal-event-2";

        await SetStatusAsync(AttendanceStatus.Yes);

        Assert.Equal(["gcal-event-1", "gcal-event-2"], _factory.State.CreatedEvents);
        Assert.Equal("gcal-event-2", (await StoredAsync())!.GoogleEventId);
    }

    [Fact]
    public async Task Reset_nove_dochazky_udalost_smaze()
    {
        await SetStatusAsync(AttendanceStatus.Yes);

        await ResetAsync();

        Assert.Equal(["gcal-event-1"], _factory.State.DeletedEvents);
        Assert.Null(await StoredAsync());
    }

    [Fact]
    public async Task Neuspesne_smazani_necha_ID_a_dalsi_uprava_ho_zkusi_znovu()
    {
        await SetStatusAsync(AttendanceStatus.Yes);
        _factory.State.FailCalendarDelete = true;
        await SetStatusAsync(AttendanceStatus.No);
        Assert.Equal("gcal-event-1", (await StoredAsync())!.GoogleEventId);

        _factory.State.FailCalendarDelete = false;
        await SetStatusAsync(AttendanceStatus.No);

        Assert.Equal(["gcal-event-1"], _factory.State.DeletedEvents);
        Assert.Null((await StoredAsync())!.GoogleEventId);
    }

    [Fact]
    public async Task Odvolany_token_odpoji_kalendar_a_ID_necha_i_po_dalsi_uprave()
    {
        await SetStatusAsync(AttendanceStatus.Yes);
        _factory.State.ThrowTokenRevoked = true;

        await SetStatusAsync(AttendanceStatus.No);

        await using (var db = _factory.NewContext())
            Assert.Null((await db.Members.AsNoTracking().SingleAsync(m => m.Id == _factory.MemberId)).GoogleRefreshToken);
        Assert.Contains(Messages(), m => m!.Contains("vypršelo"));

        await SetStatusAsync(AttendanceStatus.Maybe);
        var stored = await StoredAsync();
        Assert.Equal(AttendanceStatus.Maybe, stored!.Status);
        Assert.Equal("gcal-event-1", stored.GoogleEventId);
    }

    // ------------------------------------------------ akce změněná odjinud

    [Fact]
    public async Task Presunuta_akce_ukaze_dochazku_v_novem_mesici_a_uprava_nezalozi_druhy_radek()
    {
        await SetStatusAsync(AttendanceStatus.Maybe);
        await using (var db = _factory.NewContext())
        {
            var ev = await db.Events.SingleAsync(e => e.Id == _factory.EventId);
            ev.Name = "Přesunutá akce";
            ev.DateFrom = ev.DateFrom.AddMonths(1);
            ev.DateTo = ev.DateTo.AddMonths(1);
            await db.SaveChangesAsync();
        }

        await CallAsync("NextMonth");

        var column = Columns().Single(a => a.EventId == _factory.EventId);
        Assert.Equal("Přesunutá akce", column.Event!.Name);
        Assert.Equal(AttendanceStatus.Maybe, column.Status);

        await SetStatusAsync(AttendanceStatus.No);
        // StoredAsync spadne, když jsou řádky dva.
        Assert.Equal(AttendanceStatus.No, (await StoredAsync())!.Status);

        await CallAsync("PreviousMonth");
        Assert.DoesNotContain(Columns(), a => a.EventId == _factory.EventId);
    }

    // ------------------------------------------------ hlášení a log

    [Theory]
    [InlineData(false, "byla proto zrušena")]
    [InlineData(true, "ani zrušit")]
    public async Task Nepropojena_udalost_se_hlasi_podle_toho_jestli_se_opravdu_zrusila(bool deleteFails, string expected)
    {
        // Založení docházky projde, dopsání ID události už ne.
        await using (var db = _factory.NewContext())
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_link BEFORE UPDATE ON Attendances BEGIN SELECT RAISE(ABORT, 'test'); END;");
        _factory.State.FailCalendarDelete = deleteFails;

        await SetStatusAsync(AttendanceStatus.Yes);

        Assert.Contains(Messages(), m => m!.Contains(expected));
    }

    [Fact]
    public async Task Chyba_synchronizace_se_zaloguje_a_dochazka_zustane()
    {
        _factory.State.ThrowUnexpected = true;

        await SetStatusAsync(AttendanceStatus.Yes);

        Assert.IsType<InvalidOperationException>(Assert.Single(_log.Exceptions));
        Assert.Equal(AttendanceStatus.Yes, (await StoredAsync())!.Status);
    }

    [Fact]
    public async Task Chyba_pri_ukladani_se_zaloguje()
    {
        _answer = model =>
        {
            _circuit.ServiceProvider.GetRequiredService<DemizonContext>().Dispose();
            return model;
        };

        await ClickOwnCellAsync();

        Assert.IsType<ObjectDisposedException>(Assert.Single(_log.Exceptions));
    }

    /// <summary>Místo vykreslení dialogu ho hned zavře s odpovědí testu.</summary>
    public class AnsweringDialogs : DispatchProxy
    {
        public Func<AttendanceViewModel, AttendanceViewModel?> Answer { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var parameters = args!.OfType<DialogParameters>().Single();
            var dialog = new DialogReference(Guid.NewGuid(), (IDialogService)(object)this);
            dialog.Dismiss(DialogResult.Ok(Answer((AttendanceViewModel)parameters["Model"]!)));
            return Task.FromResult<IDialogReference>(dialog);
        }
    }
}
