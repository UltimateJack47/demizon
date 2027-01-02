using CryptoHelper;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// Deník pilotu (docs/features/denik-pilotu) v prohlížeči: co člen dělal a viděl, co se stalo po pádu okruhu
/// a stránka pro admina. Každý test má vlastního člena, takže se do jeho záznamů nic nemíchá.
/// </summary>
public class ActivityJournalTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    private const string Password = "e2e-denik-heslo-1";
    private const string ErrorBar = "#blazor-error-ui";

    private readonly string _surname = $"Deník {Guid.NewGuid():N}"[..16];

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await using var db = Fixture.App.NewContext();
        await db.VideoLinks.Where(v => v.Name == _surname).ExecuteDeleteAsync();
        await db.Announcements.Where(a => a.Title == _surname).ExecuteDeleteAsync();
        db.Members.RemoveRange(db.Members.Where(m => m.Surname == _surname));
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------ pomůcky

    private async Task<int> LoginAsNewMemberAsync(UserRole? role = null)
    {
        var login = $"e2e-{Guid.NewGuid():N}"[..16];
        var member = new Member
        {
            Name = "Jana", Surname = _surname, Login = login, Email = $"{login}@demizon.test",
            PasswordHash = PasswordHasher.HashPassword(Password), Gender = Gender.Female,
            Roles = role is { } r ? [new MemberRole { Role = r }] : [],
        };
        await using (var db = Fixture.App.NewContext())
        {
            db.Members.Add(member);
            await db.SaveChangesAsync();
        }

        await LoginAsync(login, Password);
        return member.Id;
    }

    private async Task<List<ActivityEntry>> ReadAsync(int memberId)
    {
        await using var db = Fixture.App.NewContext();
        return await db.ActivityEntries.Where(a => a.MemberId == memberId && a.Source == ActivitySource.Web)
            .OrderBy(a => a.Id).ToListAsync();
    }

    /// <summary>Zapisuje se na pozadí jednou za vteřinu.</summary>
    private async Task<List<ActivityEntry>> WaitForAsync(int memberId, Func<ActivityEntry, bool> matches)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var entries = await ReadAsync(memberId);
            if (entries.Any(matches))
                return entries;
            Assert.True(DateTime.UtcNow < deadline, "Záznam chybí. V deníku je: " + Describe(entries));
            await Task.Delay(200);
        }
    }

    private static string Describe(IEnumerable<ActivityEntry> entries) =>
        string.Join(" | ", entries.Select(e => $"{e.Kind} {e.Name} {e.Text}".Trim()));

    private Task<string?> CircuitCodeAsync() => Page.Locator($"{ErrorBar} .error-code").TextContentAsync();

    private ILocator MenuLink(string name) => Page.Locator(".mud-nav-link").Filter(new() { HasText = name });

    private ILocator Button(string name) => Page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    // ------------------------------------------------------------ AC-3

    /// <summary>Cestou přes veřejný web se vymění layout. Kliknutí ani hláška se pak nesmí uložit dvakrát.</summary>
    [Fact]
    public async Task Stranky_kliknuti_a_hlaska_se_ulozi_ve_spravnem_poradi()
    {
        var memberId = await LoginAsNewMemberAsync(UserRole.ContentManager);
        await OpenAsync("/Admin/Announcements");
        var code = await CircuitCodeAsync();

        await MenuLink("Úvod - veřejné").ClickAsync();
        await Page.Locator("a[title='Administrace']").ClickAsync();
        await MenuLink("Videa").ClickAsync();
        // Tlačítko „Vytvořit“ má i seznam tanců, ze kterého se odchází.
        await Expect(Page.GetByText("Video odkazy")).ToBeVisibleAsync();
        await Button("Vytvořit").ClickAsync();
        var dialog = Page.Locator(".mud-dialog");
        await dialog.GetByLabel("Název").FillAsync(_surname);
        await dialog.GetByLabel("Rok").FillAsync("2026");
        await dialog.GetByLabel("URL (embed odkaz)").FillAsync("https://tajna.example/video");
        await dialog.GetByLabel("Přiřazený tanec").ClickAsync(new() { Force = true });
        await Page.Locator(".mud-popover-open .mud-list-item").First.ClickAsync();
        await dialog.GetByText("Veřejné").ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Vytvořit" }).ClickAsync();
        await Expect(Page.GetByText("Video odkaz byl vytvořen.")).ToBeVisibleAsync();

        var entries = (await WaitForAsync(memberId, e => e.Kind == ActivityKind.Message))
            .Where(e => e.Session == code).ToList();
        string[] expected =
        [
            "Page /Admin/Announcements",
            "Click Úvod - veřejné", "Page /",
            "Click Administrace", "Page /Admin/Dances",
            "Click Videa", "Page /Admin/Videos",
            "Click Vytvořit", "Click Veřejné", "Click Vytvořit",
            "Message Success Video odkaz byl vytvořen.",
        ];
        Assert.Equal(expected, entries.Select(e => $"{e.Kind} {e.Name} {e.Text}".Trim()));
        Assert.All(entries, e => Assert.Contains("Chrome", e.Client));
        // Tatáž událost má i správné pořadí podle času, podle něj řadí stránka deníku.
        Assert.Equal(entries.Select(e => e.Id), entries.OrderBy(e => e.At).ThenBy(e => e.Id).Select(e => e.Id));
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Obsah_poli_se_neulozi()
    {
        var memberId = await LoginAsNewMemberAsync(UserRole.Admin);
        await OpenAsync("/Admin/Activity");

        await Page.GetByLabel("Kód chyby nebo okruhu").FillAsync("TAJNE1");
        await Page.GetByLabel("Od", new() { Exact = true }).ClickAsync();
        await Page.Locator(".mud-picker-calendar-day:visible", new() { HasTextRegex = new("^15$") }).First.ClickAsync();
        await Expect(Page.Locator(".mud-picker-container:visible")).ToHaveCountAsync(0);
        await Page.GetByText("Jen chyby").ClickAsync();
        await Page.Locator("a[title='Zpět na web']").ClickAsync();

        var entries = await WaitForAsync(memberId, e => e.Kind == ActivityKind.Click && e.Name == "Zpět na web");
        // Přepínač jednou, i když prohlížeč po klepnutí na popisek pošle událost dvakrát.
        Assert.Single(entries, e => e is { Kind: ActivityKind.Click, Name: "Jen chyby" });
        Assert.DoesNotContain(entries, e => e.Name.Contains("TAJNE1") || e.Name == "15");
    }

    /// <summary>Popisek odkazu v oznámení je celá adresa a v ní bývá heslo ke schůzce.</summary>
    [Fact]
    public async Task Z_odkazu_v_oznameni_se_ulozi_jen_server()
    {
        var memberId = await LoginAsNewMemberAsync();
        int id;
        await using (var db = Fixture.App.NewContext())
        {
            var announcement = new Announcement
            {
                Title = _surname, Body = "Schůzka: https://schuzka.example/j/123?pwd=TajneHeslo", CreatedAt = DateTime.UtcNow,
            };
            db.Announcements.Add(announcement);
            await db.SaveChangesAsync();
            id = announcement.Id;
        }

        await Context.RouteAsync("https://schuzka.example/**", route => route.FulfillAsync(new() { Body = "schůzka" }));
        await OpenAsync($"/Admin/Announcements/{id}");
        await Page.Locator(".announcement-body a").ClickAsync();

        var entries = await WaitForAsync(memberId, e => e.Kind == ActivityKind.Click && e.Name.Contains("schuzka"));
        Assert.Contains(entries, e => e is { Kind: ActivityKind.Click, Name: "https://schuzka.example" });
        Assert.DoesNotContain(entries, e => e.Name.Contains("TajneHeslo"));
    }

    // ------------------------------------------------------------ AC-4

    [Fact]
    public async Task Neprihlaseny_navstevnik_na_webu_nezanecha_zaznam()
    {
        await OpenAsync("/");
        var code = await CircuitCodeAsync();
        await MenuLink("Tance").Or(MenuLink("Dances")).First.ClickAsync();
        await Page.WaitForURLAsync("**/Dances");

        // Značka přihlášeného, která vznikla později, už v databázi je. Návštěvníkův záznam by tam byl taky.
        await using var other = await Fixture.NewContextAsync();
        var page = await other.NewPageAsync();
        await LoginAsync(page, AppHost.MemberLogin, AppHost.MemberPassword);
        var later = await page.Locator($"{ErrorBar} .error-code").TextContentAsync();
        await using var db = Fixture.App.NewContext();
        for (var i = 0; i < 100 && !await db.ActivityEntries.AnyAsync(a => a.Session == later); i++)
            await Task.Delay(200);

        Assert.True(await db.ActivityEntries.AnyAsync(a => a.Session == later));
        Assert.False(await db.ActivityEntries.AnyAsync(a => a.Session == code || a.ErrorCode == code));
    }

    // ------------------------------------------------------------ AC-5

    [Fact]
    public async Task Po_padu_okruhu_ukaze_lista_kod_pod_kterym_je_chyba_v_deniku()
    {
        var memberId = await LoginAsNewMemberAsync(UserRole.ContentManager);
        await OpenAsync("/Admin/Videos");
        await Expect(Page.Locator(ErrorBar)).ToBeHiddenAsync();

        await using var db = Fixture.App.NewContext();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE VideoLinks RENAME TO VideoLinksAway");
        try
        {
            await Page.GetByLabel("refresh").ClickAsync();
            await Expect(Page.Locator(ErrorBar)).ToBeVisibleAsync();
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE VideoLinksAway RENAME TO VideoLinks");
        }

        await Expect(Page.Locator(ErrorBar)).ToContainTextAsync("Něco se pokazilo");
        // Menu leží vlevo přes celou výšku a lištu dřív překrývalo.
        Assert.True(await Page.EvaluateAsync<bool>(
            "() => { const bar = document.getElementById('blazor-error-ui'), box = bar.getBoundingClientRect(); return bar.contains(document.elementFromPoint(box.left + 30, box.top + box.height / 2)); }"));
        var code = await CircuitCodeAsync();
        Assert.Matches("^[A-Z2-9]{6}$", code);
        await CaptureAsync("error-bar");

        var entries = await WaitForAsync(memberId, e => e.Details?.Contains("Unhandled exception in circuit") == true);
        var error = entries.Last(e => e.Kind == ActivityKind.Error);
        Assert.Equal("SqliteException", error.Name);
        Assert.Contains("no such table: VideoLinks", error.Text);
        Assert.Contains("ListVideoLinks.RefreshTable", error.Details);
        Assert.Equal((code, code), (error.ErrorCode, error.Session));
        // Podle kódu jde najít i to, co chybě předcházelo.
        Assert.Contains(entries, e => e.Session == code && e is { Kind: ActivityKind.Click, Name: "refresh" });

        // Mrtvý okruh kliknutí nepřijme a stránka o tom mlčí. Křížek lišty nemá obsluhu z Blazoru, chyba by byla naše.
        await Page.EvaluateAsync("() => { window.__rejected = []; addEventListener('unhandledrejection', e => __rejected.push(String(e.reason))); }");
        await Page.Locator($"{ErrorBar} .dismiss").ClickAsync();
        await Task.Delay(500);
        Assert.Empty(await Page.EvaluateAsync<string[]>("() => window.__rejected"));
    }

    // ------------------------------------------------------------ AC-8

    [Fact]
    public async Task Denik_vidi_jen_admin()
    {
        await LoginAsNewMemberAsync(UserRole.Leader);
        await Expect(MenuLink("Deník")).ToHaveCountAsync(0);

        await OpenAsync("/Admin/Activity");

        await Expect(Page.GetByText("Na tuhle stránku nemáš oprávnění")).ToBeVisibleAsync();
        await Expect(Page.Locator(".mud-table")).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Admin_najde_chybu_podle_kodu_a_clena_a_rozbali_ji()
    {
        var adminId = await LoginAsNewMemberAsync(UserRole.Admin);
        var code = $"T{Guid.NewGuid():N}"[..6].ToUpperInvariant();
        await using (var db = Fixture.App.NewContext())
        {
            db.ActivityEntries.AddRange(
                // 23:30 UTC je v Praze už další den.
                new ActivityEntry
                {
                    At = new DateTime(2027, 1, 9, 23, 30, 5, DateTimeKind.Utc), MemberId = adminId, Kind = ActivityKind.Error,
                    Name = "TestovaciException", Text = "Zpráva výjimky", ErrorCode = code, Details = "   at Zasobnik.Radek()",
                },
                new ActivityEntry
                {
                    At = new DateTime(2027, 1, 9, 12, 0, 0, DateTimeKind.Utc), MemberId = adminId, Kind = ActivityKind.Page,
                    Name = "/Admin/Stranka", Session = code,
                });
            await db.SaveChangesAsync();
        }

        await MenuLink("Deník").ClickAsync();
        var rows = Page.Locator(".mud-table-body .mud-table-row");
        await Page.GetByLabel("Kód chyby nebo okruhu").FillAsync(code.ToLowerInvariant());
        await Page.Keyboard.PressAsync("Tab");
        await Expect(rows).ToHaveCountAsync(2);
        await Expect(rows.First).ToContainTextAsync("TestovaciException");
        await Expect(rows.First).ToContainTextAsync("10. 1. 2027 0:30:05");
        await Expect(rows.First).ToContainTextAsync($"Jana {_surname}");

        await rows.First.GetByText("Výpis chyby").ClickAsync();
        await Expect(rows.First.GetByText("at Zasobnik.Radek()")).ToBeVisibleAsync();

        await Page.GetByText("Jen chyby").ClickAsync();
        await Expect(rows).ToHaveCountAsync(1);

        await Page.GetByLabel("Člen", new() { Exact = true }).FillAsync(_surname);
        await Page.Locator(".mud-popover-open .mud-list-item").First.ClickAsync();
        await Expect(rows).ToHaveCountAsync(1);
        await CaptureAsync("activity-filtered");
    }
}
