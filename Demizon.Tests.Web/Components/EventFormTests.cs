using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Event.Components;
using Demizon.Mvc.ViewModels;
using MudBlazor;

namespace Demizon.Tests.Web.Components;

public class EventFormTests : DialogTestBase
{
    private static readonly DateTime Start = new(2027, 6, 5, 18, 0, 0);

    private static EventViewModel Stored(DateTime? meetingAt = null) =>
        new Event { Id = 1, Name = "Hody", DateFrom = Start, DateTo = Start.AddHours(3), MeetingAt = meetingAt }.ToViewModel();

    private Task<IDialogReference> OpenAsync(EventViewModel model, bool isUpdate = true) =>
        OpenAsync(new DialogParameters<EventForm> { { x => x.EventModel, model }, { x => x.IsUpdate, isUpdate } });

    private Task SetDaysAsync(DateTime? from, DateTime? to) =>
        ChangeAsync(Component<MudDateRangePicker>().Instance.DateRangeChanged, new DateRange(from, to));

    private Task SetTimeAsync(string label, TimeSpan? time) =>
        ChangeAsync(Component<MudTimePicker>(p => p.Label == label).Instance.TimeChanged, time);

    [Fact]
    public async Task Ulozeni_beze_zmeny_vrati_stejny_termin_i_sraz()
    {
        var dialog = await OpenAsync(Stored(Start.AddHours(-1)));

        await ClickAsync("Uložit");

        var result = await ResultAsync<EventForm.EventFormResult>(dialog);
        Assert.Equal<(DateTime?, DateTime?)>((Start, Start.AddHours(3)), (result.Event.Date.Start, result.Event.Date.End));
        Assert.Equal(Start.AddHours(-1), result.Event.MeetingAt);
        Assert.False(result.Notify);
    }

    [Fact]
    public async Task Posun_akce_posune_sraz_o_stejny_pocet_dni()
    {
        var dialog = await OpenAsync(Stored(Start.AddDays(-1)));

        // Smazané datum uprostřed výběru nesmí posun ztratit.
        await SetDaysAsync(null, null);
        await SetDaysAsync(Start.Date.AddDays(7), Start.Date.AddDays(7));
        await ClickAsync("Uložit");

        var result = await ResultAsync<EventForm.EventFormResult>(dialog);
        Assert.Equal(Start.AddDays(7), result.Event.Date.Start);
        Assert.Equal(Start.AddDays(6), result.Event.MeetingAt);
    }

    [Fact]
    public async Task Konec_pred_zacatkem_nejde_ulozit_a_po_oprave_ano()
    {
        var dialog = await OpenAsync(Stored());

        await SetTimeAsync("Čas do", new TimeSpan(17, 0, 0));
        await ClickAsync("Uložit");
        Assert.Contains("Konec akce musí být po začátku.", Text);
        AssertStaysOpen(dialog);

        await SetTimeAsync("Čas do", new TimeSpan(19, 0, 0));
        await ClickAsync("Uložit");
        Assert.Equal(Start.AddHours(1), (await ResultAsync<EventForm.EventFormResult>(dialog)).Event.Date.End);
    }

    [Fact]
    public async Task Sraz_chce_datum_i_cas()
    {
        var dialog = await OpenAsync(Stored());

        await SetTimeAsync("Čas srazu", new TimeSpan(17, 0, 0));
        await ClickAsync("Uložit");

        Assert.Contains("U srazu vyplň datum i čas.", Text);
        AssertStaysOpen(dialog);
    }

    [Fact]
    public async Task Akce_bez_casu_ho_nedostane_potichu()
    {
        var dialog = await OpenAsync(new Event { Name = "Hody", DateFrom = Start.Date, DateTo = Start.Date }.ToViewModel());

        await ClickAsync("Uložit");

        Assert.Contains("Čas od je povinný!", Text);
        AssertStaysOpen(dialog);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Upozorneni_clenu_se_nabizi_jen_u_upravy(bool isUpdate)
    {
        await OpenAsync(Stored(), isUpdate);

        Assert.Equal(isUpdate, Text.Contains("Upozornit členy"));
    }
}
