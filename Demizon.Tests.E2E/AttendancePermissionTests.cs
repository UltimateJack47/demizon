using System.Text.RegularExpressions;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// Měsíční tabulka docházky: běžný člen upraví jen svůj řádek, admin kterýkoli.
/// Kdo na akci neodpověděl, nemá v dialogu předvybrané nic; u zkoušky platí „ne“.
/// Akce i poznámka jsou vlastní testu a po něm se smažou, aplikace je sdílená celou kolekcí.
/// </summary>
public class AttendancePermissionTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    private const string Comment = "E2E přijdu později";

    // Sobota: akce na pátek by v ostatních testech zrušila zkoušku.
    private static readonly DateTime Day = SaturdayThisMonth();

    private readonly string _name = $"E2E práva {Guid.NewGuid():N}"[..20];

    private ILocator Dialog => Page.Locator(".mud-dialog");

    private ILocator Confirm => Dialog.GetByRole(AriaRole.Button, new() { Name = "Potvrdit" });

    private ILocator Answer(string label) => Dialog.GetByRole(AriaRole.Radio, new() { Name = label, Exact = true });

    private static DateTime SaturdayThisMonth()
    {
        var day = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
        while (day.DayOfWeek != DayOfWeek.Saturday) day = day.AddDays(1);
        return day;
    }

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        using var db = Fixture.App.NewContext();
        db.Attendances.Add(new Attendance
        {
            MemberId = db.Members.Single(m => m.Login == AppHost.LeaderLogin).Id,
            Event = new Event { Name = _name, DateFrom = Day.AddHours(18), DateTo = Day.AddHours(20) },
            Date = Day.AddHours(18),
            Status = AttendanceStatus.Maybe,
            Comment = Comment,
        });
        db.SaveChanges();
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        using var db = Fixture.App.NewContext();
        var ids = db.Events.Where(e => e.Name == _name).Select(e => e.Id).ToList();
        db.Attendances.RemoveRange(db.Attendances.Where(a => a.EventId != null && ids.Contains(a.EventId.Value)));
        db.Events.RemoveRange(db.Events.Where(e => ids.Contains(e.Id)));
        db.SaveChanges();
    }

    private AttendanceStatus? StoredAnswer(string login)
    {
        using var db = Fixture.App.NewContext();
        return db.Attendances.Where(a => a.Event!.Name == _name && a.Member.Login == login)
            .Select(a => (AttendanceStatus?)a.Status).SingleOrDefault();
    }

    private ILocator RowOf(string login) =>
        Page.Locator(".demi-att-table tbody tr", new() { HasText = $"{login} Testovaci" });

    /// <summary>Buňka člena ve sloupci akce tohoto testu.</summary>
    private async Task<ILocator> CellAsync(string login)
    {
        var headers = await Page.Locator(".demi-att-table thead th").AllInnerTextsAsync();
        var column = headers.ToList().FindIndex(h => h.Contains(_name));
        Assert.True(column > 0, $"Sloupec akce chybí: {string.Join(" | ", headers)}");
        return RowOf(login).Locator("td").Nth(column);
    }

    private async Task OpenAsync()
    {
        await Page.GotoAsync("/Admin/MemberAttendance/", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.Locator(".demi-att-table th", new() { HasText = _name })).ToBeVisibleAsync(new() { Timeout = 20_000 });
    }

    [Fact]
    public async Task Clen_otevre_jen_svou_bunku_a_cizi_poznamku_si_precte()
    {
        await LoginAsMemberAsync();
        await OpenAsync();
        var foreign = await CellAsync(AppHost.LeaderLogin);
        var own = await CellAsync(AppHost.MemberLogin);

        await Expect(foreign).ToHaveCSSAsync("cursor", "default");
        await Expect(own).ToHaveCSSAsync("cursor", "pointer");
        await foreign.Locator(".mud-icon-root").First.HoverAsync();
        await Expect(Page.Locator(".mud-tooltip", new() { HasText = Comment })).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await CaptureAsync("desktop-attendance-member");

        await foreign.ClickAsync();
        // Kliknutí zpracovává okruh popořadě: dialog vlastní buňky dokazuje, že to první už doběhlo.
        await own.ClickAsync();

        await Expect(Dialog).ToHaveCountAsync(1, new() { Timeout = 10_000 });
        await Answer("Nezúčastním se").CheckAsync();
        await Confirm.ClickAsync();
        await Expect(own.Locator(".mud-icon-root")).ToBeVisibleAsync(new() { Timeout = 10_000 });

        using var db = Fixture.App.NewContext();
        var stored = db.Attendances.Where(a => a.Event!.Name == _name)
            .Select(a => new { a.Member.Login, a.Status }).ToList();
        Assert.Equal(2, stored.Count);
        Assert.Contains(stored, a => a.Login == AppHost.LeaderLogin && a.Status == AttendanceStatus.Maybe);
        Assert.Contains(stored, a => a.Login == AppHost.MemberLogin && a.Status == AttendanceStatus.No);
        Assert.Empty(RelevantConsoleErrors);
    }

    [Theory]
    [InlineData(AppHost.MemberLogin, AppHost.MemberPassword)]
    [InlineData(AppHost.AdminLogin, AppHost.AdminPassword)]
    public async Task Bez_odpovedi_na_akci_neni_nic_vybrane_a_ulozi_se_az_vybrana(string login, string password)
    {
        await LoginAsync(login, password);
        await OpenAsync();
        // Pro admina je to cizí docházka.
        var cell = await CellAsync(AppHost.MemberLogin);

        await cell.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Zatím bez odpovědi.", new() { Timeout = 10_000 });
        await Expect(Dialog.GetByRole(AriaRole.Radio)).ToHaveCountAsync(3);
        await Expect(Dialog.GetByRole(AriaRole.Radio, new() { Checked = true })).ToHaveCountAsync(0);
        await Expect(Confirm).ToBeDisabledAsync();
        await CaptureAsync($"desktop-attendance-no-answer-{login}");

        await Answer("Zúčastním se").CheckAsync();
        await Expect(Confirm).ToBeEnabledAsync();
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Zrušit" }).ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);
        await Expect(cell.Locator(".mud-icon-root")).ToHaveCountAsync(0);
        Assert.Null(StoredAnswer(AppHost.MemberLogin));

        await cell.ClickAsync();
        await Expect(Confirm).ToBeDisabledAsync(new() { Timeout = 10_000 });
        await Answer("Zúčastním se").CheckAsync();
        await Expect(Dialog).Not.ToContainTextAsync("Zatím bez odpovědi.");
        await Confirm.ClickAsync();

        await Expect(cell.Locator(".mud-success-text")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        Assert.Equal(AttendanceStatus.Yes, StoredAnswer(AppHost.MemberLogin));
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Zavreni_dialogu_bez_ulozeni_necha_existujici_odpoved()
    {
        await LoginAsAdminAsync();
        await OpenAsync();
        var cell = await CellAsync(AppHost.LeaderLogin);

        await cell.ClickAsync();
        await Expect(Answer("Nevím")).ToBeCheckedAsync(new() { Timeout = 10_000 });
        await Answer("Zúčastním se").CheckAsync();
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Zrušit" }).ClickAsync();
        await Expect(Dialog).ToHaveCountAsync(0);

        // Tabulka se po zavření překreslí, takže přepsaný řádek by se tu ukázal.
        await cell.ClickAsync();
        await Expect(Answer("Nevím")).ToBeCheckedAsync(new() { Timeout = 10_000 });
        await Expect(cell.Locator(".mud-warning-text")).ToBeVisibleAsync();
        Assert.Equal(AttendanceStatus.Maybe, StoredAnswer(AppHost.LeaderLogin));
    }

    [Fact]
    public async Task Zkouska_bez_odpovedi_ma_dal_predvybrane_ne()
    {
        await LoginAsMemberAsync();
        await OpenAsync();
        var column = await Page.Locator(".demi-att-table thead th").EvaluateAllAsync<int>("""
            headers => headers.findIndex(h => h.matches('.demi-att-col-header:not(.demi-att-col-cancelled)')
                && !h.querySelector('.demi-att-event-label'))
            """);
        Assert.True(column > 0, "V měsíci není žádná zkouška.");

        await RowOf(AppHost.MemberLogin).Locator("td").Nth(column).ClickAsync();

        await Expect(Dialog).ToContainTextAsync("Zkouška", new() { Timeout = 10_000 });
        await Expect(Answer("Nezúčastním se")).ToBeCheckedAsync();
        await Expect(Confirm).ToBeEnabledAsync();
    }

    [Fact]
    public async Task Admin_otevre_cizi_bunku()
    {
        await LoginAsAdminAsync();
        await OpenAsync();
        var foreign = await CellAsync(AppHost.LeaderLogin);

        await Expect(foreign).ToHaveCSSAsync("cursor", "pointer");
        await foreign.ClickAsync();

        await Expect(Dialog.GetByLabel("Poznámka")).ToHaveValueAsync(new Regex(Comment), new() { Timeout = 10_000 });
        Assert.Empty(RelevantConsoleErrors);
    }
}
