using System.Text;
using System.Text.RegularExpressions;
using CryptoHelper;
using Demizon.Core.Services.Event;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// Program vystoupení na webu: práva, úpravy, konflikt, odchod bez uložení, kopie, upozornění a tisk.
/// Akce, tance i členové patří jednomu testu a po něm se smažou, aplikace je sdílená celou kolekcí.
/// </summary>
public class EventProgramTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    /// <summary>Sobota: akce na pátek by v ostatních testech zrušila zkoušku.</summary>
    private static readonly DateTime Day = NextYearSaturday();

    private readonly string _name = $"E2E program {Guid.NewGuid():N}"[..20];

    private ILocator Items => Page.Locator(".event-program-list li");
    private ILocator Dialog => Page.Locator(".mud-dialog").Last;
    private ILocator Bar => Page.Locator(".event-program-bar");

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
        db.EventProgramItems.RemoveRange(db.EventProgramItems.Where(i => ids.Contains(i.EventId)));
        db.Events.RemoveRange(db.Events.Where(e => ids.Contains(e.Id)));
        db.Dances.RemoveRange(db.Dances.Where(d => d.Name.Contains(_name)));
        db.Members.RemoveRange(db.Members.Where(m => m.Surname == _name));
        db.SaveChanges();
    }

    // ------------------------------------------------------------ pomůcky

    private static EventProgramEntry Text(string title, string? note = null, int? minutes = null) =>
        new(EventProgramItemKind.Text, null, title, note, minutes);

    private static EventProgramEntry Heading(string title) =>
        new(EventProgramItemKind.Heading, null, title, null, null);

    private int SeedEvent(string suffix = "", DateTime? from = null, bool isPublic = false)
    {
        var start = from ?? Day.AddHours(18);
        var ev = new Event
        {
            Name = _name + suffix, DateFrom = start, DateTo = start.AddHours(2), Place = "Kulturní dům", IsPublic = isPublic,
        };
        using var db = Fixture.App.NewContext();
        db.Events.Add(ev);
        db.SaveChanges();
        return ev.Id;
    }

    private int SeedDance(string prefix, bool isVisible = true)
    {
        var dance = new Dance { Name = $"{prefix} {_name}", IsVisible = isVisible };
        using var db = Fixture.App.NewContext();
        db.Dances.Add(dance);
        db.SaveChanges();
        return dance.Id;
    }

    /// <summary>Uloží program mimo otevřenou stránku, jako by to udělal někdo jiný.</summary>
    private async Task StoreAsync(int eventId, params EventProgramEntry[] items)
    {
        await using var db = Fixture.App.NewContext();
        var programs = new EventProgramService(db, NullLogger<EventProgramService>.Instance);
        var saved = await programs.SaveAsync(eventId, (await programs.GetAsync(eventId))!.Version, items);
        Assert.True(saved.IsSuccess, saved.Error);
    }

    private async Task<IReadOnlyList<EventProgramEntry>> StoredAsync(int eventId)
    {
        await using var db = Fixture.App.NewContext();
        return (await new EventProgramService(db, NullLogger<EventProgramService>.Instance).GetAsync(eventId))!.Items;
    }

    private async Task<string[]> StoredTitlesAsync(int eventId) =>
        (await StoredAsync(eventId)).Select(i => i.Title).ToArray();

    private Task LoginAsLeaderAsync() => LoginAsync(AppHost.LeaderLogin, AppHost.LeaderPassword);

    private ILocator Button(string name) => Page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    private Task ClickInDialogAsync(string name) =>
        Dialog.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync();

    private async Task OpenAsync(int eventId)
    {
        await Page.GotoAsync($"/Events/Detail/{eventId}/Program", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.Locator("h5")).ToContainTextAsync(_name, new() { Timeout = 20_000 });
    }

    private async Task OpenEditorAsync(int eventId)
    {
        await OpenAsync(eventId);
        await Button("Upravit").ClickAsync();
        await Expect(Button("Uložit program")).ToBeVisibleAsync(new() { Timeout = 10_000 });
    }

    private async Task AddTextAsync(string title, string kind = "Text", string? note = null, int? minutes = null)
    {
        await Button(kind).ClickAsync();
        await Dialog.GetByLabel(kind, new() { Exact = true }).FillAsync(title);
        if (note is not null)
            await Dialog.GetByLabel("Poznámka").FillAsync(note);
        if (minutes is not null)
            await Dialog.GetByLabel("Minuty").FillAsync($"{minutes}");
        await ClickInDialogAsync("Použít");
        await ExpectNoDialogAsync();
    }

    private Task ExpectNoDialogAsync() => Expect(Page.Locator(".mud-dialog")).ToHaveCountAsync(0);

    private Task ExpectMessageAsync(string text) =>
        Expect(Page.Locator(".mud-snackbar").Filter(new() { HasText = text })).ToBeVisibleAsync(new() { Timeout = 10_000 });

    private async Task SaveAsync()
    {
        await Button("Uložit program").ClickAsync();
        await ExpectMessageAsync("Program byl uložen.");
    }

    // ------------------------------------------------------------ AC-B1 práva

    [Theory]
    [InlineData(AppHost.MemberLogin, AppHost.MemberPassword, false)]
    [InlineData(AppHost.ContentManagerLogin, AppHost.ContentManagerPassword, false)]
    [InlineData(AppHost.LeaderLogin, AppHost.LeaderPassword, true)]
    [InlineData(AppHost.AdminLogin, AppHost.AdminPassword, true)]
    public async Task Program_vidi_kazdy_prihlaseny_a_upravuje_jen_admin_a_vudce(string login, string password, bool manages)
    {
        var id = SeedEvent();
        await StoreAsync(id, Text("Příchod", "od kostela", 3), Text("Slovo"));
        await LoginAsync(login, password);
        await OpenAsync(id);

        await Expect(Items).ToHaveCountAsync(2);
        await Expect(Items.First).ToContainTextAsync("od kostela");
        await Expect(Page.GetByText("Celkem 3 min, bez minut: 1")).ToBeVisibleAsync();
        await Expect(Button("Tisknout")).ToBeVisibleAsync();
        foreach (var name in new[] { "Upravit", "Zkopírovat z akce", "Upozornit členy" })
            await Expect(Button(name)).ToHaveCountAsync(manages ? 1 : 0);
        Assert.Empty(RelevantConsoleErrors);
    }

    [Theory]
    [InlineData("save")]
    [InlineData("copy")]
    [InlineData("notify")]
    public async Task Odebrana_role_plati_hned_i_na_otevrene_strance(string action)
    {
        const string password = "e2e-docasny-vudce-1";
        var login = $"e2e-{Guid.NewGuid():N}"[..16];
        using (var db = Fixture.App.NewContext())
        {
            db.Members.Add(new Member
            {
                Name = "Vůdce", Surname = _name, Login = login, Email = $"{login}@demizon.test",
                PasswordHash = PasswordHasher.HashPassword(password), Gender = Gender.Male,
                Roles = [new MemberRole { Role = UserRole.Leader }],
            });
            db.SaveChanges();
        }

        var id = SeedEvent();
        await StoreAsync(id, Text("Příchod"));
        await LoginAsync(login, password);
        await OpenAsync(id);
        if (action == "save")
        {
            await Button("Upravit").ClickAsync();
            await AddTextAsync("Bez práva");
        }

        using (var db = Fixture.App.NewContext())
        {
            db.MemberRoles.RemoveRange(db.MemberRoles.Where(r => r.Member.Login == login));
            db.SaveChanges();
        }

        await Button(action switch
        {
            "save" => "Uložit program",
            "copy" => "Zkopírovat z akce",
            _ => "Upozornit členy",
        }).ClickAsync();
        if (action == "notify")
            await ClickInDialogAsync("Upozornit");

        await Expect(Bar).ToContainTextAsync("nemáš oprávnění", new() { Timeout = 10_000 });
        await ExpectNoDialogAsync();
        Assert.Equal(["Příchod"], await StoredTitlesAsync(id));
        Assert.Equal(0, Notifications(id));
        if (action == "save")
            await Expect(Items).ToHaveCountAsync(2);
    }

    // ------------------------------------------------------------ AC-B2 úpravy, AC-B4 číslování

    [Theory]
    [InlineData(1440, "desktop")]
    [InlineData(390, "mobile")]
    public async Task Polozky_jde_pridat_upravit_posunout_a_smazat(int width, string capture)
    {
        var danceId = SeedDance("Čardáš", isVisible: false);
        var id = SeedEvent();
        await Page.SetViewportSizeAsync(width, 844);
        await LoginAsLeaderAsync();
        await OpenEditorAsync(id);

        await AddTextAsync("Příchod", note: "od kostela", minutes: 3);
        await AddTextAsync("Omyl");
        await AddTextAsync("Náměstí", kind: "Nadpis");

        // Skrytý tanec, hledá se bez diakritiky.
        await Button("Tanec").ClickAsync();
        await ClickInDialogAsync("Použít");
        await Expect(Dialog).ToContainTextAsync("Vyber tanec z katalogu.");
        await Dialog.GetByLabel("Tanec").FillAsync($"cardas {_name}");
        // Nejdřív počkat na výsledek hledání: opožděný by seznam po výběru znovu otevřel.
        await Expect(Page.Locator(".mud-popover-open .mud-list-item")).ToHaveTextAsync([$"Čardáš {_name}"]);
        await Page.Locator(".mud-popover-open .mud-list-item").ClickAsync();
        await Expect(Page.Locator(".mud-popover-open")).ToHaveCountAsync(0);
        await Expect(Dialog.GetByLabel("Tanec")).ToHaveValueAsync($"Čardáš {_name}");
        await Dialog.GetByLabel("Minuty").FillAsync("5");
        await ClickInDialogAsync("Použít");
        await ExpectNoDialogAsync();

        await Items.Nth(1).GetByTitle("Smazat položku").ClickAsync();
        await Expect(Items).ToHaveCountAsync(3);
        await Items.Nth(1).GetByTitle("Posunout nahoru").ClickAsync();
        await Expect(Items.Nth(0)).ToContainTextAsync("Náměstí");
        await Items.Nth(1).GetByTitle("Posunout dolů").ClickAsync();
        await Expect(Items.Nth(2)).ToContainTextAsync("Příchod");
        await Expect(Items.Nth(0).GetByTitle("Posunout nahoru")).ToBeDisabledAsync();
        await Expect(Items.Nth(2).GetByTitle("Posunout dolů")).ToBeDisabledAsync();

        await Items.Nth(2).GetByTitle("Upravit položku").ClickAsync();
        await Expect(Dialog.GetByLabel("Poznámka")).ToHaveValueAsync("od kostela");
        await Dialog.GetByLabel("Text", new() { Exact = true }).FillAsync("Odchod");
        await ClickInDialogAsync("Použít");
        await Expect(Items.Nth(2)).ToContainTextAsync("Odchod");

        // Neuložený součet se neukazuje.
        await Expect(Page.GetByText("Celkem")).ToHaveCountAsync(0);
        var (overflow, culprits) = await MeasureOverflowAsync(Page);
        Assert.True(overflow <= 2, $"Editor přetéká o {overflow} px. Viníci: {string.Join(" | ", culprits)}");
        await CaptureAsync($"{capture}-event-program-edit");

        await SaveAsync();
        await Expect(Page.GetByText("Celkem 8 min")).ToBeVisibleAsync();
        Assert.Equal(
            [
                Heading("Náměstí"),
                new(EventProgramItemKind.Dance, danceId, $"Čardáš {_name}", null, 5),
                Text("Odchod", "od kostela", 3),
            ],
            await StoredAsync(id));
        await CaptureAsync($"{capture}-event-program");
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Na_telefonu_je_ulozeni_i_chyba_videt_bez_rolovani_i_u_dlouheho_programu()
    {
        var id = SeedEvent();
        await StoreAsync(id, [.. Enumerable.Range(1, 40).Select(i => Text($"Položka {i}"))]);
        await Page.SetViewportSizeAsync(390, 700);
        await LoginAsLeaderAsync();
        await OpenEditorAsync(id);
        await Items.First.GetByTitle("Smazat položku").ClickAsync();
        await Expect(Items).ToHaveCountAsync(39);
        await StoreAsync(id, Text("Uložil někdo jiný"));

        await Expect(Button("Uložit program")).ToBeInViewportAsync(new() { Ratio = 1 });
        await Button("Uložit program").ClickAsync();
        await Expect(Button("Načíst nový program")).ToBeInViewportAsync(new() { Ratio = 1 });
        Assert.Equal(0, await Page.EvaluateAsync<int>("() => Math.round(window.scrollY)"));
    }

    [Theory]
    [InlineData("Text")]
    [InlineData("Nadpis")]
    public async Task Polozka_bez_nazvu_se_neprida(string kind)
    {
        await LoginAsLeaderAsync();
        await OpenEditorAsync(SeedEvent());

        await Button(kind).ClickAsync();
        await Dialog.GetByLabel(kind, new() { Exact = true }).FillAsync("   ");
        await ClickInDialogAsync("Použít");

        await Expect(Dialog).ToContainTextAsync("Vyplň název.");
        await Expect(Items).ToHaveCountAsync(0);
    }

    [Fact]
    public async Task Cisluje_se_od_jedne_pod_kazdym_nadpisem_stejne_na_strance_i_v_detailu()
    {
        var id = SeedEvent();
        await StoreAsync(id, Text("Příchod"), Heading("Sobota"), Text("Slovo"), Text("Verbuňk"), Heading("Neděle"), Text("Mše"));
        string[] expected = ["1.", "1.", "2.", "1."];
        await LoginAsMemberAsync();

        await OpenAsync(id);
        await Expect(Page.Locator(".event-program-number")).ToHaveTextAsync(expected);
        await Expect(Items.Filter(new() { HasText = "Sobota" }).Locator(".event-program-number")).ToHaveCountAsync(0);

        await Page.GotoAsync($"/Events/Detail/{id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.Locator(".event-program-card .event-program-number")).ToHaveTextAsync(expected);
    }

    [Fact]
    public async Task Text_programu_se_nevykresli_jako_html()
    {
        const string html = "<img src=x onerror=\"window.hacked=1\">";
        var id = SeedEvent();
        await StoreAsync(id, Text(html, html));
        await LoginAsLeaderAsync();
        await OpenEditorAsync(id);
        await AddTextAsync(html, note: html);

        await Expect(Items.Nth(1)).ToContainTextAsync(html);
        await Expect(Items.Locator("img")).ToHaveCountAsync(0);
        Assert.False(await Page.EvaluateAsync<bool>("() => 'hacked' in window"));
    }

    // ------------------------------------------------------------ karta v detailu akce

    [Fact]
    public async Task Karta_v_detailu_vede_na_program_a_po_prechodu_ukaze_program_druhe_akce()
    {
        var first = SeedEvent(" A");
        var second = SeedEvent(" B");
        var empty = SeedEvent(" C");
        await StoreAsync(first, Text("Program první"));
        await StoreAsync(second, Text("Program druhé"));
        var card = Page.Locator(".event-program-card");
        await LoginAsMemberAsync();

        await Page.GotoAsync($"/Events/Detail/{first}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(card).ToContainTextAsync("Program první", new() { Timeout = 20_000 });
        await Page.EvaluateAsync($"Blazor.navigateTo('/Events/Detail/{second}')");
        await Expect(card).ToContainTextAsync("Program druhé");
        await Expect(card).Not.ToContainTextAsync("Program první");
        await Page.EvaluateAsync($"Blazor.navigateTo('/Events/Detail/{empty}')");
        await Expect(card).ToContainTextAsync("Program zatím není.");

        await Page.EvaluateAsync($"Blazor.navigateTo('/Events/Detail/{second}')");
        await Expect(card).ToContainTextAsync("Program druhé");
        await card.GetByText("Otevřít program").ClickAsync();
        await Page.WaitForURLAsync($"**/Events/Detail/{second}/Program");
        await Expect(Items).ToHaveTextAsync([new Regex("Program druhé")]);

        await Page.EvaluateAsync($"Blazor.navigateTo('/Events/Detail/{first}/Program')");
        await Expect(Items).ToHaveTextAsync([new Regex("Program první")]);
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Program_neexistujici_akce_to_rekne()
    {
        await LoginAsMemberAsync();
        await Page.GotoAsync("/Events/Detail/999999/Program", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.GetByText("Akce neexistuje.")).ToBeVisibleAsync(new() { Timeout = 20_000 });
    }

    // ------------------------------------------------------------ AC-B3 konflikt a neuložené změny

    [Fact]
    public async Task Konflikt_necha_rozepsane_zmeny_a_nabidne_novy_program()
    {
        var id = SeedEvent();
        await StoreAsync(id, Text("Původní"));
        await LoginAsLeaderAsync();
        await OpenEditorAsync(id);
        await AddTextAsync("Moje změna");
        await StoreAsync(id, Text("Uložil někdo jiný"));

        await Button("Uložit program").ClickAsync();
        await Expect(Bar).ToContainTextAsync("mezitím změnil někdo jiný", new() { Timeout = 10_000 });
        await Expect(Items).ToHaveTextAsync([new Regex("Původní"), new Regex("Moje změna")]);
        await CaptureAsync("desktop-event-program-conflict");

        // Opakované uložení cizí program pořád nepřepíše.
        await Button("Uložit program").ClickAsync();
        await Expect(Button("Uložit program")).ToBeEnabledAsync();
        Assert.Equal(["Uložil někdo jiný"], await StoredTitlesAsync(id));

        await Button("Načíst nový program").ClickAsync();
        await Expect(Items).ToHaveTextAsync([new Regex("Uložil někdo jiný")]);
        await Expect(Page.GetByText("mezitím změnil někdo jiný")).ToHaveCountAsync(0);
        await AddTextAsync("Moje změna");
        await SaveAsync();
        Assert.Equal(["Uložil někdo jiný", "Moje změna"], await StoredTitlesAsync(id));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Zruseni_uprav_po_konfliktu_stary_program_neukaze(bool loads)
    {
        var id = SeedEvent();
        await StoreAsync(id, Text("Původní"));
        await LoginAsLeaderAsync();
        await OpenEditorAsync(id);
        await AddTextAsync("Moje změna");
        await StoreAsync(id, Text("Uložil někdo jiný"));
        await Button("Uložit program").ClickAsync();
        await Expect(Bar).ToContainTextAsync("mezitím změnil někdo jiný", new() { Timeout = 10_000 });

        using var db = Fixture.App.NewContext();
        if (!loads)
            db.Database.ExecuteSqlRaw("ALTER TABLE EventProgramItems RENAME TO EventProgramItemsHidden");
        try
        {
            await Button("Zrušit úpravy").ClickAsync();
            await ClickInDialogAsync("Zahodit");
            if (!loads)
            {
                await Expect(Page.GetByText("Program se nepodařilo načíst.")).ToBeVisibleAsync(new() { Timeout = 10_000 });
                await Expect(Items).ToHaveCountAsync(0);
                await Expect(Button("Tisknout")).ToHaveCountAsync(0);
            }
        }
        finally
        {
            // Databáze je sdílená s ostatními testy.
            if (!loads)
                db.Database.ExecuteSqlRaw("ALTER TABLE EventProgramItemsHidden RENAME TO EventProgramItems");
        }

        if (!loads)
            await Button("Zkusit znovu").ClickAsync();
        await Expect(Items).ToHaveTextAsync([new Regex("Uložil někdo jiný")]);
        await Expect(Button("Tisknout")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Jina_chyba_ulozeni_rozepsane_zmeny_nezahodi()
    {
        var danceId = SeedDance("Verbuňk");
        var id = SeedEvent();
        await StoreAsync(id, new EventProgramEntry(EventProgramItemKind.Dance, danceId, "", null, null));
        await LoginAsLeaderAsync();
        await OpenEditorAsync(id);
        await AddTextAsync("Moje změna");
        using (var db = Fixture.App.NewContext())
        {
            // Akci smazal někdo jiný.
            db.Events.Remove(db.Events.Single(e => e.Id == id));
            db.SaveChanges();
        }

        await Button("Uložit program").ClickAsync();

        await Expect(Bar).ToContainTextAsync("Akce nebyla nalezena.", new() { Timeout = 10_000 });
        await Expect(Items).ToHaveCountAsync(2);
        await Expect(Button("Uložit program")).ToBeEnabledAsync();
    }

    [Fact]
    public async Task Odchod_v_aplikaci_s_neulozenymi_zmenami_se_zepta()
    {
        var id = SeedEvent();
        await LoginAsLeaderAsync();
        await OpenEditorAsync(id);
        await AddTextAsync("Příchod");
        var back = Page.GetByTitle("Zpět na akci");

        await back.ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Zahodit neuložené změny?");
        await ClickInDialogAsync("Zpět k úpravám");
        await ExpectNoDialogAsync();
        await Expect(Items).ToHaveCountAsync(1);
        Assert.EndsWith("/Program", Page.Url);

        await Button("Zrušit úpravy").ClickAsync();
        await ClickInDialogAsync("Zpět k úpravám");
        await Expect(Items).ToHaveCountAsync(1);

        await back.ClickAsync();
        await ClickInDialogAsync("Zahodit");
        await Expect(Page.Locator(".event-program-card")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        Assert.Empty(await StoredAsync(id));
    }

    [Theory]
    [InlineData("vedle")]
    [InlineData("Escape")]
    public async Task Klepnuti_vedle_dialogu_ani_Escape_rozepsanou_polozku_nezahodi(string how)
    {
        await LoginAsLeaderAsync();
        await OpenEditorAsync(SeedEvent());
        await Button("Text").ClickAsync();
        var title = Dialog.GetByLabel("Text", new() { Exact = true });
        await title.FillAsync("Rozepsáno");

        if (how == "Escape")
            await title.PressAsync("Escape");
        else
            await Page.Mouse.ClickAsync(5, 5);

        // Zpracování v okruhu trvá, zavřený dialog by se poznal až po chvíli.
        await Page.WaitForTimeoutAsync(1000);
        await Expect(title).ToHaveValueAsync("Rozepsáno");
        await ClickInDialogAsync("Použít");
        await Expect(Items).ToHaveTextAsync([new Regex("Rozepsáno")]);
    }

    [Fact]
    public async Task Rozepsana_polozka_v_dialogu_se_taky_pocita_jako_neulozena()
    {
        var id = SeedEvent();
        await LoginAsLeaderAsync();
        await OpenAsync(id);
        await Page.GetByTitle("Zpět na akci").ClickAsync();
        await Expect(Page.Locator(".event-program-card")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await Page.GetByText("Otevřít program").ClickAsync();
        await Button("Upravit").ClickAsync();
        await Button("Text").ClickAsync();
        await Dialog.GetByLabel("Text", new() { Exact = true }).FillAsync("Rozepsáno");

        // Na telefonu se dialog často „zavírá“ tlačítkem Zpět.
        await Page.EvaluateAsync("history.back()");
        await Expect(Dialog).ToContainTextAsync("Zahodit neuložené změny?");
        await ClickInDialogAsync("Zpět k úpravám");
        await Expect(Dialog.GetByLabel("Text", new() { Exact = true })).ToHaveValueAsync("Rozepsáno");
        Assert.EndsWith("/Program", Page.Url);
    }

    [Fact]
    public async Task Po_zahozeni_zmen_se_pri_odhlaseni_nepta_i_prohlizec()
    {
        var dialogs = new List<string>();
        Page.Dialog += (_, dialog) =>
        {
            dialogs.Add(dialog.Type);
            _ = dialog.AcceptAsync();
        };
        await LoginAsLeaderAsync();
        await OpenEditorAsync(SeedEvent());
        await AddTextAsync("Příchod");

        await Page.GetByTitle("Odhlásit").ClickAsync();
        await ClickInDialogAsync("Zahodit");

        await Page.WaitForURLAsync($"{Fixture.App.BaseUrl}/");
        Assert.Empty(dialogs);
    }

    [Fact]
    public async Task Zavreni_a_obnoveni_zalozky_se_zepta_jen_s_neulozenymi_zmenami()
    {
        await LoginAsLeaderAsync();
        await OpenEditorAsync(SeedEvent());
        await AddTextAsync("Příchod");

        var asked = new TaskCompletionSource<string>();
        void Dismiss(object? _, IDialog dialog)
        {
            asked.TrySetResult(dialog.Type);
            _ = dialog.DismissAsync();
        }

        Page.Dialog += Dismiss;
        await Page.CloseAsync(new() { RunBeforeUnload = true });
        Assert.Equal("beforeunload", await asked.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(Page.IsClosed);
        await Expect(Items).ToHaveCountAsync(1);
        Page.Dialog -= Dismiss;

        await SaveAsync();
        var askedAgain = false;
        Page.Dialog += (_, dialog) =>
        {
            askedAgain = true;
            _ = dialog.AcceptAsync();
        };
        // Obnovení, ne druhé zavření: to by Playwright na stejné stránce už neudělal.
        await Page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Items).ToHaveCountAsync(1);
        Assert.False(askedAgain);
    }

    [Fact]
    public async Task Po_ulozeni_a_bez_zmen_se_odchod_nepta()
    {
        var id = SeedEvent();
        await LoginAsLeaderAsync();
        await OpenEditorAsync(id);
        await AddTextAsync("Příchod");
        await SaveAsync();
        await Page.GetByTitle("Zpět na akci").ClickAsync();
        await Expect(Page.Locator(".event-program-card")).ToContainTextAsync("Příchod", new() { Timeout = 10_000 });

        await OpenEditorAsync(id);
        await Page.GetByTitle("Zpět na akci").ClickAsync();
        await Expect(Page.Locator(".event-program-card")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await ExpectNoDialogAsync();
    }

    // ------------------------------------------------------------ AC-B5 kopie

    [Fact]
    public async Task Kopie_je_samostatna_bere_aktualni_nazvy_a_ulozi_se_az_tlacitkem()
    {
        var danceId = SeedDance("Starý název");
        var older = SeedEvent(" starší", Day.AddYears(-3));
        var newer = SeedEvent(" novější", Day.AddYears(-2));
        SeedEvent(" bez programu", Day.AddYears(-1));
        var target = SeedEvent();
        await StoreAsync(older, new(EventProgramItemKind.Dance, danceId, "", "sólo", 4), Heading("Neděle"));
        await StoreAsync(newer, Text("Jiný program"));
        using (var db = Fixture.App.NewContext())
        {
            db.Dances.Single(d => d.Id == danceId).Name = $"Nový název {_name}";
            db.SaveChanges();
        }

        await LoginAsLeaderAsync();
        await OpenAsync(target);
        await Button("Zkopírovat z akce").ClickAsync();
        await Expect(Dialog.Locator(".mud-list-item", new() { HasText = _name }))
            .ToHaveTextAsync([new Regex("novější"), new Regex("starší")]);

        await Dialog.Locator(".mud-list-item", new() { HasText = " starší" }).Filter(new() { HasText = _name }).ClickAsync();
        // Prázdný program není co nahrazovat, na nic se neptá.
        await Expect(Items).ToHaveTextAsync([new Regex($"Nový název {_name}.*sólo.*4 min", RegexOptions.Singleline), new Regex("Neděle")]);
        await ExpectNoDialogAsync();
        Assert.Empty(await StoredAsync(target));

        await AddTextAsync("Jen tady");
        await SaveAsync();
        Assert.Equal([$"Nový název {_name}", "Neděle", "Jen tady"], await StoredTitlesAsync(target));
        Assert.Equal([$"Nový název {_name}", "Neděle"], await StoredTitlesAsync(older));
    }

    [Fact]
    public async Task Existujici_program_kopie_nahradi_az_po_potvrzeni()
    {
        var source = SeedEvent(" zdroj");
        var target = SeedEvent();
        await StoreAsync(source, Text("Zkopírovaná"));
        await StoreAsync(target, Text("Dosavadní"));
        await LoginAsLeaderAsync();
        await OpenAsync(target);

        async Task PickAsync()
        {
            await Button("Zkopírovat z akce").ClickAsync();
            await Dialog.Locator(".mud-list-item", new() { HasText = $"{_name} zdroj" }).ClickAsync();
            await Expect(Dialog).ToContainTextAsync("Nahradit program?");
        }

        await PickAsync();
        await ClickInDialogAsync("Zpět");
        await ExpectNoDialogAsync();
        await Expect(Items).ToHaveTextAsync([new Regex("Dosavadní")]);
        await Expect(Button("Upravit")).ToBeVisibleAsync();

        await PickAsync();
        await ClickInDialogAsync("Nahradit");
        await Expect(Items).ToHaveTextAsync([new Regex("Zkopírovaná")]);
        Assert.Equal(["Dosavadní"], await StoredTitlesAsync(target));
        await SaveAsync();
        Assert.Equal(["Zkopírovaná"], await StoredTitlesAsync(target));
    }

    // ------------------------------------------------------------ upozornění

    private int Notifications(int eventId)
    {
        using var db = Fixture.App.NewContext();
        return db.SentNotifications.Count(n => n.EventId == eventId);
    }

    [Fact]
    public async Task Upozorneni_se_posle_az_po_potvrzeni()
    {
        var id = SeedEvent();
        await StoreAsync(id, Text("Příchod"));
        await LoginAsLeaderAsync();
        await OpenAsync(id);

        await Button("Upozornit členy").ClickAsync();
        await ClickInDialogAsync("Zpět");
        await ExpectNoDialogAsync();
        Assert.Equal(0, Notifications(id));

        await Button("Upozornit členy").ClickAsync();
        await ClickInDialogAsync("Upozornit");
        // Nikdo z testovacích členů nemá zařízení, odeslání dokládá záznam v SentNotifications.
        await ExpectMessageAsync("Upozornění dostalo 0 členů.");
        Assert.True(Notifications(id) > 0);
    }

    [Fact]
    public async Task Upozorneni_na_probehlou_akci_rekne_proc_nejde()
    {
        var id = SeedEvent(from: Day.AddYears(-3));
        await StoreAsync(id, Text("Příchod"));
        await LoginAsLeaderAsync();
        await OpenAsync(id);
        await Button("Upozornit členy").ClickAsync();
        await ClickInDialogAsync("Upozornit");
        await Expect(Bar).ToContainTextAsync("Akce už proběhla.", new() { Timeout = 10_000 });
        Assert.Equal(0, Notifications(id));
    }

    // ------------------------------------------------------------ AC-B6 tisk

    [Fact]
    public async Task Tisk_je_na_A4_na_vysku_bez_ovladani_a_polozku_nerozdeli()
    {
        // Každá položka zabere víc než půl stránky. Kdyby se směly dělit, vešly by se čtyři na tři stránky.
        var tall = string.Join('\n', Enumerable.Range(1, 18).Select(i => $"řádek {i}"));
        var id = SeedEvent();
        await StoreAsync(id, [.. Enumerable.Range(1, 4)
            .SelectMany(i => new[] { Heading($"Blok {i}"), Text($"Vysoká položka {i}", tall, 5) })]);
        await LoginAsLeaderAsync();
        await OpenAsync(id);
        Assert.Equal(4, CountPages(await PdfAsync("event-program-tall")));

        var items = new List<EventProgramEntry>();
        for (var block = 1; block <= 3; block++)
        {
            items.Add(Heading($"Blok {block}, náměstí"));
            items.AddRange(Enumerable.Range(1, 12).Select(i =>
                Text($"Položka {block}.{i}", i % 3 == 0 ? "nástup zleva, muzika hraje předtančení" : null, 4)));
        }

        await StoreAsync(id, [.. items]);
        await OpenAsync(id);
        await Page.EvaluateAsync("() => { window.print = () => window.printed = true; }");
        await Button("Tisknout").ClickAsync();
        await Page.WaitForFunctionAsync("() => window.printed === true");

        // Tiskne se i hned po uložení, kdy je ještě vidět hláška.
        await OpenEditorAsync(id);
        await AddTextAsync("Závěr");
        await SaveAsync();
        var pdf = await PdfAsync("event-program");
        Assert.InRange(CountPages(pdf), 2, 6);
        var boxes = Regex.Matches(pdf, @"/MediaBox \[0 0 ([\d.]+) ([\d.]+)\]");
        Assert.NotEmpty(boxes);
        Assert.All(boxes, box =>
        {
            Assert.InRange(double.Parse(box.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 594, 597);
            Assert.InRange(double.Parse(box.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), 841, 843);
        });

        await Page.EmulateMediaAsync(new() { Media = Media.Print });
        await Expect(Page.Locator("h5")).ToBeVisibleAsync();
        await Expect(Page.GetByText("Kulturní dům")).ToBeVisibleAsync();
        await Expect(Page.Locator(".event-program-number").First).ToBeVisibleAsync();
        await Expect(Page.Locator(".event-program-note").First).ToBeVisibleAsync();
        var controls = await Page.EvaluateAsync<string[]>("""
            () => Array.from(document.querySelectorAll('button, a, .mud-appbar, .mud-drawer, .mud-snackbar'))
                .filter(el => el.checkVisibility({ checkVisibilityCSS: true }))
                .map(el => `${el.tagName} ${el.className} ${el.textContent}`)
            """);
        Assert.Empty(controls);
    }

    /// <summary>PDF zůstane mezi artefakty k prohlédnutí. Slovníky stránek v něm Chromium nekomprimuje.</summary>
    private async Task<string> PdfAsync(string name) =>
        Encoding.Latin1.GetString(await Page.PdfAsync(new()
        {
            Path = Path.Combine(Fixture.ArtifactDirectory, $"{name}.pdf"),
            PreferCSSPageSize = true,
        }));

    private static int CountPages(string pdf) => Regex.Count(pdf, @"/Type /Page\b");

    // ------------------------------------------------------------ AC-B7 veřejný web

    [Fact]
    public async Task Neprihlaseny_program_neuvidi_na_verejnem_webu_ani_na_jeho_adrese()
    {
        const string secret = "Tajná položka programu";
        var id = SeedEvent(isPublic: true);
        await StoreAsync(id, Text(secret));

        foreach (var url in new[] { $"/Events/Detail/{id}/Program", $"/Events/Detail/{id}", "/", "/Events" })
        {
            var response = await Page.GotoAsync(url, new() { WaitUntil = WaitUntilState.NetworkIdle });
            Assert.DoesNotContain(secret, await response!.TextAsync());
            await Page.WaitForFunctionAsync("() => window.Blazor !== undefined");
            Assert.DoesNotContain(secret, await Page.ContentAsync());
            await Expect(Page.Locator(".event-program-list")).ToHaveCountAsync(0);
        }

        await Expect(Page.GetByText(_name)).ToBeVisibleAsync(new() { Timeout = 20_000 });
        await Expect(Page.Locator("a[href*='/Program']")).ToHaveCountAsync(0);
    }
}
