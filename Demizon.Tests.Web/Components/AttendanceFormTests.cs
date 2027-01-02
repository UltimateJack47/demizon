using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Attendance.Components;
using Demizon.Mvc.ViewModels;
using MudBlazor;

namespace Demizon.Tests.Web.Components;

public class AttendanceFormTests : DialogTestBase
{
    private static AttendanceViewModel Row(int id = 0, int? eventId = 1, bool isMusician = false) => new()
    {
        Id = id, EventId = eventId, Date = new DateTime(2027, 6, 4), Status = AttendanceStatus.No,
        Member = new MemberViewModel { IsDancer = true, IsMusician = isMusician },
    };

    private Task<IDialogReference> OpenAsync(AttendanceViewModel model) =>
        OpenAsync(new DialogParameters<AttendanceForm> { { x => x.Model, model } });

    private Task AnswerAsync(AttendanceStatus status) =>
        ChangeAsync(Component<MudRadioGroup<AttendanceStatus?>>().Instance.ValueChanged, status);

    private bool OffersRole => Has<MudSelect<AttendanceActivityRole?>>(_ => true);

    [Fact]
    public async Task Akce_bez_odpovedi_nejde_potvrdit_dokud_clen_nevybere()
    {
        var dialog = await OpenAsync(Row());
        Assert.Contains("Zatím bez odpovědi", Text);
        Assert.True(Button("Potvrdit").HasAttribute("disabled"));

        await AnswerAsync(AttendanceStatus.Maybe);
        await ClickAsync("Potvrdit");

        Assert.Equal(AttendanceStatus.Maybe, (await ResultAsync<AttendanceViewModel>(dialog)).Status);
    }

    [Fact]
    public async Task Zkouska_bez_odpovedi_je_rovnou_ne()
    {
        var dialog = await OpenAsync(Row(eventId: null));
        Assert.DoesNotContain("Zatím bez odpovědi", Text);

        await ClickAsync("Potvrdit");

        Assert.Equal(AttendanceStatus.No, (await ResultAsync<AttendanceViewModel>(dialog)).Status);
    }

    [Fact]
    public async Task Zruseni_necha_radek_tabulky_beze_zmeny()
    {
        var row = Row(id: 5);
        var dialog = await OpenAsync(row);

        await AnswerAsync(AttendanceStatus.Yes);
        await ClickAsync("Zrušit");

        Assert.True((await dialog.Result)!.Canceled);
        Assert.Equal(AttendanceStatus.No, row.Status);
    }

    [Fact]
    public async Task Role_na_akci_se_pta_jen_toho_kdo_tanci_i_hraje_a_prijde()
    {
        await OpenAsync(Row(isMusician: true));
        Assert.False(OffersRole);

        await AnswerAsync(AttendanceStatus.Yes);
        Assert.True(OffersRole);

        await AnswerAsync(AttendanceStatus.No);
        Assert.False(OffersRole);
    }

    [Fact]
    public async Task Tanecnika_se_na_roli_nepta()
    {
        await OpenAsync(Row());

        await AnswerAsync(AttendanceStatus.Yes);

        Assert.False(OffersRole);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(5, true)]
    public async Task Resetovat_jde_jen_ulozenou_odpoved(int id, bool expected)
    {
        await OpenAsync(Row(id));

        Assert.Equal(expected, HasButton("Resetovat"));
    }
}
