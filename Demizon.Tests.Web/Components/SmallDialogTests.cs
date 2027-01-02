using Demizon.Core.Services.Costume;
using Demizon.Core.Services.Event;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Attendance.Components;
using Demizon.Mvc.Pages.Admin.Costume.Components;
using Demizon.Mvc.Pages.Admin.Event.Components;
using MudBlazor;

namespace Demizon.Tests.Web.Components;

public class EventProgramItemDialogTests : DialogTestBase
{
    private static readonly EventProgramItemDialog.DanceOption[] Dances = [new(1, "Čardáš"), new(2, "Verbuňk")];

    private Task<IDialogReference> OpenAsync(EventProgramItemKind kind, EventProgramEntry? item = null) =>
        OpenAsync(new DialogParameters<EventProgramItemDialog>
        {
            { x => x.Kind, kind }, { x => x.Item, item }, { x => x.Dances, Dances },
        });

    [Theory]
    [InlineData("cardas", "Čardáš")]
    [InlineData(" VERBUNK ", "Verbuňk")]
    [InlineData("polka", "")]
    [InlineData("", "Čardáš,Verbuňk")]
    public async Task Tanec_najde_i_bez_hacku_a_carek(string typed, string expected)
    {
        await OpenAsync(EventProgramItemKind.Dance);

        var found = await Component<MudAutocomplete<EventProgramItemDialog.DanceOption>>().Instance
            .SearchFunc!(typed, CancellationToken.None);

        Assert.Equal(expected, string.Join(',', found.Select(d => d.Name)));
    }

    [Fact]
    public async Task Tanec_bez_vyberu_z_katalogu_nejde_pouzit()
    {
        var dialog = await OpenAsync(EventProgramItemKind.Dance);

        await ClickAsync("Použít");

        Assert.Contains("Vyber tanec z katalogu.", Text);
        AssertStaysOpen(dialog);
    }

    [Theory]
    [InlineData(EventProgramItemKind.Heading, false)]
    [InlineData(EventProgramItemKind.Text, true)]
    [InlineData(EventProgramItemKind.Dance, true)]
    public async Task Minuty_ma_vse_krome_nadpisu(EventProgramItemKind kind, bool expected)
    {
        await OpenAsync(kind);

        Assert.Equal(expected, Has<MudNumericField<int?>>(f => f.Label == "Minuty"));
    }

    [Fact]
    public async Task Uprava_vrati_orezany_text_a_prazdnou_poznamku_jako_null()
    {
        var dialog = await OpenAsync(EventProgramItemKind.Text,
            new EventProgramEntry(EventProgramItemKind.Text, null, " Proslov ", "  ", 5));

        await ClickAsync("Použít");

        Assert.Equal(new EventProgramEntry(EventProgramItemKind.Text, null, "Proslov", null, 5),
            await ResultAsync<EventProgramEntry>(dialog));
    }
}

public class CancelRehearsalDialogTests : DialogTestBase
{
    private Task<IDialogReference> OpenAsync(DateTime? day) =>
        OpenAsync(new DialogParameters<CancelRehearsalDialog> { { x => x.Day, day } });

    [Fact]
    public async Task Den_z_tabulky_dochazky_je_predvyplneny()
    {
        var dialog = await OpenAsync(new DateTime(2027, 6, 4, 19, 0, 0));

        await ClickAsync("Zrušit zkoušky");

        var day = new DateOnly(2027, 6, 4);
        Assert.Equal(new CancelRehearsalDialog.CancelRehearsalInput(day, day, null, false),
            await ResultAsync<CancelRehearsalDialog.CancelRehearsalInput>(dialog));
    }

    [Fact]
    public async Task Bez_terminu_nejde_nic_zrusit()
    {
        var dialog = await OpenAsync(null);

        await ClickAsync("Zrušit zkoušky");

        Assert.Contains("Termín je povinný!", Text);
        AssertStaysOpen(dialog);
    }
}

public class CostumeItemFormTests : DialogTestBase
{
    private Task<IDialogReference> OpenAsync(CostumeTrackingMode mode, CostumeItem? item = null) =>
        OpenAsync(new DialogParameters<CostumeItemForm>
        {
            { x => x.Part, new CostumePart { Id = 7, Name = "Vesta", TrackingMode = mode } },
            { x => x.Initial, item }, { x => x.IsUpdate, item is not null },
        });

    [Theory]
    [InlineData(CostumeTrackingMode.Individual, false)]
    [InlineData(CostumeTrackingMode.Bulk, true)]
    public async Task Pocet_kusu_ma_jen_sarze(CostumeTrackingMode mode, bool expected)
    {
        await OpenAsync(mode);

        Assert.Equal(expected, Has<MudNumericField<int>>(f => f.Label == "Počet kusů"));
    }

    [Fact]
    public async Task Uprava_vrati_vsechna_ulozena_pole()
    {
        var dialog = await OpenAsync(CostumeTrackingMode.Bulk, new CostumeItem
        {
            Code = "S0001", Size = "106", Color = "červená", Note = "nová", ValueCzk = 300, Quantity = 12,
        });

        await ClickAsync("Uložit");

        Assert.Equal(new CostumeItemInput(7, "S0001", "106", "červená", "nová", 300, 12),
            await ResultAsync<CostumeItemInput>(dialog));
    }
}
