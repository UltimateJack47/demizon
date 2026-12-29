using System.Globalization;
using System.Text.RegularExpressions;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// Pokyny k akci a obsazení na webu: formulář, detail, práva vůdce a upozornění na změnu.
/// Aplikace je sdílená celou kolekcí, proto si každý test zakládá vlastní akci a po sobě ji smaže.
/// </summary>
public class EventInstructionsTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    /// <summary>Sobota: akce na pátek by v ostatních testech zrušila zkoušku.</summary>
    private static readonly DateTime Day = NextYearSaturday();

    private readonly string _name = $"E2E akce {Guid.NewGuid():N}"[..20];

    private ILocator Dialog => Page.Locator(".mud-dialog").First;
    private ILocator Row => Page.Locator("tr", new() { HasText = _name });
    private ILocator Lineup => Page.Locator(".event-lineup");

    private static DateTime NextYearSaturday()
    {
        var day = new DateTime(DateTime.Today.Year + 1, 6, 1);
        while (day.DayOfWeek != DayOfWeek.Saturday) day = day.AddDays(1);
        return day;
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        using var db = Fixture.App.NewContext();
        var ids = db.Events.Where(e => e.Name.StartsWith(_name)).Select(e => e.Id).ToList();
        db.SentNotifications.RemoveRange(db.SentNotifications.Where(n => n.EventId != null && ids.Contains(n.EventId.Value)));
        db.Attendances.RemoveRange(db.Attendances.Where(a => a.EventId != null && ids.Contains(a.EventId.Value)));
        db.Events.RemoveRange(db.Events.Where(e => ids.Contains(e.Id)));
        db.Members.RemoveRange(db.Members.Where(m => m.Surname == _name));
        db.SaveChanges();
    }

    private int SeedEvent(Action<Event>? change = null)
    {
        var ev = new Event
        {
            Name = _name,
            DateFrom = Day.AddHours(18),
            DateTo = Day.AddHours(20),
            Place = "Kulturní dům",
        };
        change?.Invoke(ev);
        using var db = Fixture.App.NewContext();
        db.Events.Add(ev);
        db.SaveChanges();
        return ev.Id;
    }

    private Event StoredEvent()
    {
        using var db = Fixture.App.NewContext();
        return db.Events.Single(e => e.Name.StartsWith(_name));
    }

    private int ChangeNotifications(int eventId)
    {
        using var db = Fixture.App.NewContext();
        return db.SentNotifications.Count(n => n.EventId == eventId && n.NotificationType == NotificationType.EventChanged);
    }

    private Task LoginAsLeaderAsync() => LoginAsync(AppHost.LeaderLogin, AppHost.LeaderPassword);

    private async Task OpenListAsync()
    {
        await Page.GotoAsync("/Admin/Events", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.Locator(".mud-table-toolbar")).ToBeVisibleAsync(new() { Timeout = 20_000 });
    }

    private async Task OpenDetailAsync(int id)
    {
        await Page.GotoAsync($"/Events/Detail/{id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Lineup).ToBeVisibleAsync(new() { Timeout = 20_000 });
    }

    private async Task OpenEditFromDetailAsync(int id)
    {
        await OpenDetailAsync(id);
        await Page.Locator("button[title='Upravit akci']").ClickAsync();
        await Expect(Dialog).ToBeVisibleAsync(new() { Timeout = 10_000 });
    }

    private ILocator Field(string label) => Dialog.GetByLabel(label, new() { Exact = true });

    private async Task FillAsync(string label, string value)
    {
        await Field(label).FillAsync(value);
        await Field(label).BlurAsync();
    }

    // Okruh v téhle sadě běží v en-US (viz E2EFixture).
    private static string DateText(DateTime day) => day.ToString("MM/dd/yyyy", CultureInfo.InvariantCulture);

    // Napsané datum si pole nechá s nulami, dopočtené je vypíše bez nich.
    private Task ExpectMeetingDayAsync(DateTime day) =>
        Expect(Field("Datum srazu")).ToHaveValueAsync(new Regex($"^0?{day.Month}/0?{day.Day}/{day.Year}$"));

    private Task ClickAsync(string button) =>
        Dialog.GetByRole(AriaRole.Button, new() { Name = button, Exact = true }).ClickAsync();

    private Task ExpectMessageAsync(string text) =>
        Expect(Page.Locator(".mud-snackbar").Filter(new() { HasText = text })).ToBeVisibleAsync(new() { Timeout = 10_000 });

    // ------------------------------------------------------------ AC-B1

    [Fact]
    public async Task Nova_akce_ma_predvyplneny_cas_a_ulozi_pokyny()
    {
        await LoginAsAdminAsync();
        await OpenListAsync();
        await Page.Locator(".mud-table-toolbar").GetByRole(AriaRole.Button, new() { Name = "Vytvořit" }).ClickAsync();

        await Expect(Field("Čas od")).ToHaveValueAsync("18:00");
        await Expect(Field("Čas do")).ToHaveValueAsync("20:00");
        await Expect(Dialog.GetByText("Upozornit členy")).ToHaveCountAsync(0);

        await FillAsync("Název", _name);
        var range = Dialog.GetByLabel(new Regex("^(Start|End) date$"));
        await range.Nth(0).FillAsync(DateText(Day));
        await range.Nth(1).FillAsync(DateText(Day));
        await range.Nth(1).BlurAsync();
        await FillAsync("Čas do", "21:30");
        await FillAsync("Datum srazu", DateText(Day.AddDays(-1)));
        await FillAsync("Čas srazu", "15:45");
        await FillAsync("Místo srazu", "U sokolovny");
        await FillAsync("Kroj", "ženy kopanický, muži bez vesty");
        await CaptureAsync("desktop-event-form");
        await ClickAsync("Vytvořit");

        await ExpectMessageAsync("Událost byla vytvořena.");
        var stored = StoredEvent();
        Assert.Equal(Day.AddHours(18), stored.DateFrom);
        Assert.Equal(Day.AddHours(21.5), stored.DateTo);
        Assert.Equal(Day.AddDays(-1).AddHours(15.75), stored.MeetingAt);
        Assert.Equal("U sokolovny", stored.MeetingPlace);
        Assert.Equal("ženy kopanický, muži bez vesty", stored.CostumeNote);
        Assert.Empty(RelevantConsoleErrors);
    }

    [Theory]
    [InlineData("Čas do", "18:00", "Konec akce musí být po začátku.")]
    [InlineData("Čas do", "17:00", "Konec akce musí být po začátku.")]
    [InlineData("Čas srazu", "18:01", "Sraz nemůže být po začátku akce.")]
    [InlineData("Čas srazu", "", "U srazu vyplň datum i čas.")]
    [InlineData("Datum srazu", "", "U srazu vyplň datum i čas.")]
    public async Task Spatny_cas_dialog_nezavre_a_rekne_proc(string field, string value, string expectedError)
    {
        var id = SeedEvent(e => e.MeetingAt = Day.AddHours(17));
        await LoginAsAdminAsync();
        await OpenEditFromDetailAsync(id);

        await FillAsync(field, value);
        await ClickAsync("Uložit");

        await Expect(Dialog.Locator(".mud-alert")).ToContainTextAsync(expectedError);
        await Expect(Dialog).ToBeVisibleAsync();
        var stored = StoredEvent();
        Assert.Equal(Day.AddHours(20), stored.DateTo);
        Assert.Equal(Day.AddHours(17), stored.MeetingAt);
    }

    [Fact]
    public async Task Na_telefonu_je_duvod_odmitnuti_videt_bez_rolovani()
    {
        var id = SeedEvent();
        await LoginAsAdminAsync();
        await Page.SetViewportSizeAsync(390, 700);
        await OpenEditFromDetailAsync(id);

        await FillAsync("Čas do", "17:00");
        await ClickAsync("Uložit");

        await Expect(Dialog.Locator(".mud-alert")).ToBeInViewportAsync(new() { Ratio = 1 });
        await CaptureAsync("mobile-event-form");
    }

    [Fact]
    public async Task Sraz_presne_na_zacatku_projde_a_vymazane_pokyny_se_smazou()
    {
        var id = SeedEvent(e =>
        {
            e.MeetingAt = Day.AddHours(17);
            e.MeetingPlace = "U sokolovny";
            e.CostumeNote = "bez vesty";
        });
        await LoginAsAdminAsync();
        await OpenEditFromDetailAsync(id);
        await FillAsync("Čas srazu", "18:00");
        await ClickAsync("Uložit");
        await ExpectMessageAsync("Akce byla aktualizována.");
        Assert.Equal(Day.AddHours(18), StoredEvent().MeetingAt);

        await OpenEditFromDetailAsync(id);
        foreach (var label in new[] { "Datum srazu", "Čas srazu", "Místo srazu", "Kroj" })
            await FillAsync(label, "");
        await ClickAsync("Uložit");
        await ExpectMessageAsync("Akce byla aktualizována.");

        var stored = StoredEvent();
        Assert.Null(stored.MeetingAt);
        Assert.Null(stored.MeetingPlace);
        Assert.Null(stored.CostumeNote);
    }

    [Fact]
    public async Task Posun_zacatku_posune_datum_srazu_a_zmena_casu_ne()
    {
        var id = SeedEvent(e => e.MeetingAt = Day.AddDays(-1).AddHours(17));
        await LoginAsAdminAsync();
        await OpenEditFromDetailAsync(id);

        await FillAsync("Čas od", "18:30");
        await ExpectMeetingDayAsync(Day.AddDays(-1));

        var range = Dialog.GetByLabel(new Regex("^(Start|End) date$"));
        await range.Nth(1).FillAsync(DateText(Day.AddDays(7)));
        await range.Nth(1).BlurAsync();
        await ExpectMeetingDayAsync(Day.AddDays(-1));

        await range.Nth(0).FillAsync(DateText(Day.AddDays(7)));
        await range.Nth(0).BlurAsync();
        await ExpectMeetingDayAsync(Day.AddDays(6));
        await Expect(Field("Čas srazu")).ToHaveValueAsync("17:00");

        await ClickAsync("Uložit");
        await ExpectMessageAsync("Akce byla aktualizována.");
        var stored = StoredEvent();
        Assert.Equal(Day.AddDays(7).AddHours(18.5), stored.DateFrom);
        Assert.Equal(Day.AddDays(6).AddHours(17), stored.MeetingAt);
    }

    [Fact]
    public async Task Nova_akce_sraz_vyplneny_pred_zacatkem_necha_a_dalsi_posun_ho_posune()
    {
        await LoginAsAdminAsync();
        await OpenListAsync();
        await Page.Locator(".mud-table-toolbar").GetByRole(AriaRole.Button, new() { Name = "Vytvořit" }).ClickAsync();

        await FillAsync("Datum srazu", DateText(Day.AddDays(-1)));
        var range = Dialog.GetByLabel(new Regex("^(Start|End) date$"));
        await range.Nth(0).FillAsync(DateText(Day));
        await range.Nth(1).FillAsync(DateText(Day.AddDays(3)));
        await range.Nth(1).BlurAsync();
        await ExpectMeetingDayAsync(Day.AddDays(-1));

        await range.Nth(0).FillAsync(DateText(Day.AddDays(2)));
        await range.Nth(0).BlurAsync();
        await ExpectMeetingDayAsync(Day.AddDays(1));
    }

    // ------------------------------------------------------------ změna odjinud

    [Fact]
    public async Task Obnovit_v_seznamu_ukaze_zmenu_odjinud()
    {
        SeedEvent();
        await LoginAsMemberAsync();
        await OpenListAsync();
        await Expect(Row).ToContainTextAsync("Kulturní dům");

        using (var db = Fixture.App.NewContext())
        {
            db.Events.Single(e => e.Name == _name).Place = "Místo z mobilu";
            db.SaveChanges();
        }

        await Page.Locator("button[aria-label='refresh']").ClickAsync();
        await Expect(Row).ToContainTextAsync("Místo z mobilu");
    }

    private async Task ExpectNotFoundAsync()
    {
        await Expect(Page.GetByText("Akce neexistuje.")).ToBeVisibleAsync(new() { Timeout = 20_000 });
        await Expect(Lineup).ToHaveCountAsync(0);
        await Expect(Page.Locator(".mud-main-content .mud-progress-linear")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Neexistujici_akce_to_rekne_a_vrati_na_seznam()
    {
        await LoginAsMemberAsync();
        await Page.GotoAsync("/Events/Detail/999999", new() { WaitUntil = WaitUntilState.NetworkIdle });

        await ExpectNotFoundAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zpět na seznam akcí" }).ClickAsync();
        await Expect(Page.Locator(".mud-table-toolbar")).ToBeVisibleAsync(new() { Timeout = 20_000 });
        Assert.Empty(RelevantConsoleErrors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Detail_akce_smazane_odjinud_rekne_ze_neexistuje(bool edit)
    {
        var id = SeedEvent();
        var deletedId = edit ? id : SeedEvent();
        await LoginAsAdminAsync();
        await OpenDetailAsync(id);

        using (var db = Fixture.App.NewContext())
        {
            db.Events.Remove(db.Events.Single(e => e.Id == deletedId));
            db.SaveChanges();
        }

        if (edit)
            await Page.Locator("button[title='Upravit akci']").ClickAsync();
        else
            await Page.EvaluateAsync($"Blazor.navigateTo('/Events/Detail/{deletedId}')");

        await ExpectNotFoundAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
    }

    // ------------------------------------------------------------ AC-B1, AC-B2: akce bez času

    [Fact]
    public async Task Stara_akce_bez_casu_ukaze_jen_datum_a_pri_uprave_si_cas_vyzada()
    {
        var id = SeedEvent(e =>
        {
            e.DateFrom = Day;
            e.DateTo = Day;
        });
        await LoginAsAdminAsync();
        await OpenDetailAsync(id);
        Assert.DoesNotContain("0:00", await Page.InnerTextAsync("body"));

        await OpenEditFromDetailAsync(id);
        await Expect(Field("Čas od")).ToHaveValueAsync("");
        await Expect(Field("Čas do")).ToHaveValueAsync("");
        await ClickAsync("Uložit");
        await Expect(Dialog.Locator(".mud-alert")).ToContainTextAsync("Čas od je povinný!");

        await FillAsync("Čas od", "9:30");
        await FillAsync("Čas do", "11:00");
        await ClickAsync("Uložit");
        await ExpectMessageAsync("Akce byla aktualizována.");
        await Expect(Page.GetByText("9:30–11:00")).ToBeVisibleAsync();
        Assert.Equal(Day.AddHours(9.5), StoredEvent().DateFrom);
    }

    // ------------------------------------------------------------ AC-B2

    [Fact]
    public async Task Detail_ukaze_cas_a_pokyny()
    {
        var id = SeedEvent(e =>
        {
            e.MeetingAt = Day.AddHours(15.75);
            e.MeetingPlace = "U sokolovny";
            e.CostumeNote = "ženy kopanický";
        });
        await LoginAsMemberAsync();
        await OpenDetailAsync(id);

        var body = Page.Locator(".mud-main-content");
        await Expect(body).ToContainTextAsync("18:00–20:00");
        await Expect(body).ToContainTextAsync("15:45");
        await Expect(body).ToContainTextAsync("U sokolovny");
        await Expect(body).ToContainTextAsync("ženy kopanický");
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Detail_prazdne_pokyny_nezobrazi_a_vicedenni_akce_ma_cas_u_obou_dnu()
    {
        var id = SeedEvent(e => e.DateTo = Day.AddDays(1).AddHours(14));
        await LoginAsMemberAsync();
        await OpenDetailAsync(id);

        await Expect(Page.GetByText("Sraz", new() { Exact = true })).ToHaveCountAsync(0);
        await Expect(Page.GetByText("Kroj", new() { Exact = true })).ToHaveCountAsync(0);
        var body = Page.Locator(".mud-main-content");
        await Expect(body).ToContainTextAsync("18:00 –");
        await Expect(body).ToContainTextAsync("14:00");
    }

    [Fact]
    public async Task Zavreni_formulare_bez_ulozeni_nezmeni_stranku()
    {
        var id = SeedEvent(e => e.CostumeNote = "bez vesty");
        await LoginAsAdminAsync();
        await OpenEditFromDetailAsync(id);
        await FillAsync("Kroj", "neuložený kroj");
        await ClickAsync("Zrušit");
        await Expect(Page.Locator(".mud-dialog")).ToHaveCountAsync(0);
        await Expect(Page.GetByText("bez vesty")).ToBeVisibleAsync();
        await Expect(Page.GetByText("neuložený kroj")).ToHaveCountAsync(0);

        await OpenListAsync();
        await Row.Locator("button[title='Upravit']").ClickAsync();
        await FillAsync("Místo", "neuložené místo");
        await ClickAsync("Zrušit");
        await Expect(Page.Locator(".mud-dialog")).ToHaveCountAsync(0);
        await Expect(Row).ToContainTextAsync("Kulturní dům");
    }

    // ------------------------------------------------------------ AC-B3

    private void SeedAttendance(
        int eventId, string name, Gender gender, AttendanceStatus? status, string? comment = null, bool isMusician = false)
    {
        using var db = Fixture.App.NewContext();
        var login = $"e2e-{Guid.NewGuid():N}"[..16];
        db.Members.Add(new Member
        {
            Name = name, Surname = _name, Login = login, Email = $"{login}@demizon.test",
            PasswordHash = "x", Gender = gender, IsMusician = isMusician, IsAttendanceVisible = true,
            Attendances = status is null
                ? []
                : [new Attendance { EventId = eventId, Date = Day, Status = status.Value, Comment = comment }],
        });
        db.SaveChanges();
    }

    /// <summary>Sloupec obsazení podle nadpisu, který nese i počet.</summary>
    private ILocator Group(string title) => Lineup.Locator(".mud-grid-item", new() { HasText = title });

    [Theory]
    [InlineData(1440, "desktop")]
    [InlineData(390, "mobile")]
    public async Task Detail_ukaze_obsazeni_po_skupinach(int width, string capture)
    {
        var id = SeedEvent(e =>
        {
            e.MeetingAt = Day.AddHours(15.75);
            e.MeetingPlace = "U sokolovny";
            e.CostumeNote = "ženy kopanický, muži bez vesty";
        });
        SeedAttendance(id, "Alena", Gender.Female, AttendanceStatus.Yes, "přijedu až na místo, jedu rovnou z práce");
        SeedAttendance(id, "Bára", Gender.Female, AttendanceStatus.Yes);
        SeedAttendance(id, "Cyril", Gender.Male, AttendanceStatus.Yes);
        SeedAttendance(id, "Dana", Gender.Female, AttendanceStatus.Yes, isMusician: true);
        SeedAttendance(id, "Emil", Gender.Male, AttendanceStatus.Maybe, "podle směny");
        SeedAttendance(id, "Filip", Gender.Male, AttendanceStatus.No, "nemoc");
        SeedAttendance(id, "Gita", Gender.Female, null);

        await Page.SetViewportSizeAsync(width, 844);
        await LoginAsMemberAsync();
        await OpenDetailAsync(id);

        await Expect(Lineup).ToContainTextAsync("ženy 2, muži 1, muzika 1");
        await Expect(Group("Ženy (2)")).ToContainTextAsync("přijedu až na místo, jedu rovnou z práce");
        await Expect(Group("Ženy (2)")).ToContainTextAsync("Bára");
        await Expect(Group("Muži (1)")).ToContainTextAsync("Cyril");
        await Expect(Group("Muzika (1)")).ToContainTextAsync("Dana");
        await Expect(Group("Neví (1)")).ToContainTextAsync("podle směny");
        await Expect(Group("Nepřijde (1)")).ToContainTextAsync("nemoc");
        await Expect(Group("Bez odpovědi")).ToContainTextAsync("Gita");
        await Expect(Group("Bez odpovědi")).ToContainTextAsync(AppHost.MemberLogin);

        var (overflow, culprits) = await MeasureOverflowAsync(Page);
        Assert.True(overflow <= 2, $"Detail přetéká o {overflow} px. Viníci: {string.Join(" | ", culprits)}");
        Assert.Empty(RelevantConsoleErrors);
        await CaptureAsync($"{capture}-event-detail");
    }

    [Fact]
    public async Task Obsazeni_je_videt_i_bez_jedine_odpovedi()
    {
        var id = SeedEvent();
        await LoginAsMemberAsync();
        await OpenDetailAsync(id);

        await Expect(Lineup).ToContainTextAsync("ženy 0, muži 0, muzika 0");
        await Expect(Group("Bez odpovědi")).ToContainTextAsync(AppHost.MemberLogin);
    }

    // ------------------------------------------------------------ AC-B4

    [Fact]
    public async Task Vudce_akci_zalozi_upravi_a_zrusi_ale_nesmaze()
    {
        await LoginAsLeaderAsync();
        await OpenListAsync();
        await Page.Locator(".mud-table-toolbar").GetByRole(AriaRole.Button, new() { Name = "Vytvořit" }).ClickAsync();
        await FillAsync("Název", _name);
        var range = Dialog.GetByLabel(new Regex("^(Start|End) date$"));
        await range.Nth(0).FillAsync(DateText(Day));
        await range.Nth(1).FillAsync(DateText(Day));
        await range.Nth(1).BlurAsync();
        await ClickAsync("Vytvořit");
        await ExpectMessageAsync("Událost byla vytvořena.");

        await Expect(Row).ToBeVisibleAsync();
        await Expect(Page.Locator("button[title='Smazat']")).ToHaveCountAsync(0);

        await Row.Locator("button[title='Upravit']").ClickAsync();
        await FillAsync("Místo", "Nové místo");
        await ClickAsync("Uložit");
        await ExpectMessageAsync("Událost byla upravena.");
        await Expect(Row).ToContainTextAsync("Nové místo");

        await Row.Locator("button[title='Označit jako zrušenou']").ClickAsync();
        await ClickAsync("Zrušit událost");
        await ExpectMessageAsync("Událost byla zrušena.");
        Assert.True(StoredEvent().IsCancelled);

        await OpenDetailAsync(StoredEvent().Id);
        await Expect(Page.Locator("button[title='Upravit akci']")).ToBeVisibleAsync();
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Bezny_clen_akci_nespravuje()
    {
        var id = SeedEvent();
        await LoginAsMemberAsync();
        await OpenListAsync();

        await Expect(Row.Locator("button[title='Detail']")).ToBeVisibleAsync();
        await Expect(Row.GetByRole(AriaRole.Button)).ToHaveCountAsync(1);
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Vytvořit" })).ToHaveCountAsync(0);

        await OpenDetailAsync(id);
        await Expect(Page.Locator("button[title='Upravit akci']")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Admin_tlacitko_smazat_vidi()
    {
        SeedEvent();
        await LoginAsAdminAsync();
        await OpenListAsync();
        await Expect(Row.Locator("button[title='Smazat']")).ToBeVisibleAsync();
    }

    // ------------------------------------------------------------ AC-B5

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Uprava_posle_upozorneni_jen_kdyz_se_zaskrtne(bool fromDetail)
    {
        var id = SeedEvent();
        await LoginAsLeaderAsync();

        async Task OpenEditAsync()
        {
            if (fromDetail)
            {
                await OpenEditFromDetailAsync(id);
                return;
            }

            await OpenListAsync();
            await Row.Locator("button[title='Upravit']").ClickAsync();
        }

        await OpenEditAsync();
        var notify = Dialog.GetByRole(AriaRole.Checkbox, new() { Name = "Upozornit členy" });
        await Expect(notify).Not.ToBeCheckedAsync();
        await FillAsync("Kroj", "bez vesty");
        await ClickAsync("Uložit");
        await ExpectMessageAsync(fromDetail ? "Akce byla aktualizována." : "Událost byla upravena.");
        Assert.Equal("bez vesty", StoredEvent().CostumeNote);
        Assert.Equal(0, ChangeNotifications(id));

        await OpenEditAsync();
        await notify.CheckAsync();
        await FillAsync("Kroj", "s vestou");
        await ClickAsync("Uložit");
        // Nikdo z testovacích členů nemá zařízení, odeslání dokládá záznam v SentNotifications.
        await ExpectMessageAsync("upozornění dostalo 0 členů");
        Assert.Equal("s vestou", StoredEvent().CostumeNote);
        Assert.True(ChangeNotifications(id) > 0);
    }

    // ------------------------------------------------------------ AC-B6

    [Fact]
    public async Task Verejna_stranka_pokyny_neukazuje()
    {
        SeedEvent(e =>
        {
            e.IsPublic = true;
            e.MeetingAt = Day.AddHours(15.75);
            e.MeetingPlace = "U sokolovny";
            e.CostumeNote = "ženy kopanický";
        });
        await Page.GotoAsync("/Events", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.GetByText(_name)).ToBeVisibleAsync(new() { Timeout = 20_000 });

        var html = await Page.ContentAsync();
        Assert.DoesNotContain("U sokolovny", html);
        Assert.DoesNotContain("ženy kopanický", html);
        Assert.DoesNotContain("15:45", html);
    }
}
