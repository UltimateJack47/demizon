using System.Text.RegularExpressions;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// Měsíční tabulka docházky: běžný člen upraví jen svůj řádek, admin kterýkoli.
/// Akce i poznámka jsou vlastní testu a po něm se smažou, aplikace je sdílená celou kolekcí.
/// </summary>
public class AttendancePermissionTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    private const string Comment = "E2E přijdu později";

    // Sobota: akce na pátek by v ostatních testech zrušila zkoušku.
    private static readonly DateTime Day = SaturdayThisMonth();

    private readonly string _name = $"E2E práva {Guid.NewGuid():N}"[..20];

    private ILocator Dialog => Page.Locator(".mud-dialog");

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

    /// <summary>Buňka člena ve sloupci akce tohoto testu.</summary>
    private async Task<ILocator> CellAsync(string login)
    {
        var headers = await Page.Locator(".demi-att-table thead th").AllInnerTextsAsync();
        var column = headers.ToList().FindIndex(h => h.Contains(_name));
        Assert.True(column > 0, $"Sloupec akce chybí: {string.Join(" | ", headers)}");
        return Page.Locator(".demi-att-table tbody tr", new() { HasText = $"{login} Testovaci" }).Locator("td").Nth(column);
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
        await Dialog.GetByRole(AriaRole.Button, new() { Name = "Potvrdit" }).ClickAsync();
        await Expect(own.Locator(".mud-icon-root")).ToBeVisibleAsync(new() { Timeout = 10_000 });

        using var db = Fixture.App.NewContext();
        var stored = db.Attendances.Where(a => a.Event!.Name == _name)
            .Select(a => new { a.Member.Login, a.Status }).ToList();
        Assert.Equal(2, stored.Count);
        Assert.Contains(stored, a => a.Login == AppHost.LeaderLogin && a.Status == AttendanceStatus.Maybe);
        Assert.Contains(stored, a => a.Login == AppHost.MemberLogin);
        Assert.Empty(RelevantConsoleErrors);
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
