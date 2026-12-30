using CryptoHelper;
using Demizon.Core.Services.Announcement;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// Oznámení na webu: seznam, počet v menu, odkazy v textu, práva a formulář. Oznámení i členové patří jednomu testu
/// a po něm se smažou. Počet v menu se srovnává s databází, ne s pevným číslem.
/// </summary>
public class AnnouncementsTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    private const string Password = "e2e-oznameni-heslo-1";
    private const string ListUrl = "/Admin/Announcements";

    private readonly string _name = $"E2E zpráva {Guid.NewGuid():N}"[..20];

    private ILocator Items => Page.Locator(".announcement-item").Filter(new() { HasText = _name });
    private ILocator Body => Page.Locator(".announcement-body");
    private ILocator Readers => Page.Locator(".announcement-readers");
    private ILocator Dialog => Page.Locator(".mud-dialog").Last;
    private ILocator MenuCount => Page.Locator(".mud-nav-link .announcement-count");

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await using var db = Fixture.App.NewContext();
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS e2e_block_reads");
        await db.Announcements.Where(a => a.Title.Contains(_name)).ExecuteDeleteAsync();
        db.Members.RemoveRange(db.Members.Where(m => m.Surname == _name));
        await db.SaveChangesAsync();
    }

    // ------------------------------------------------------------ pomůcky

    private int Seed(string suffix = "", string body = "Text oznámení.", bool pinned = false, DateTime? createdAt = null,
        int? authorId = null)
    {
        using var db = Fixture.App.NewContext();
        var announcement = new Announcement
        {
            Title = _name + suffix, Body = body, IsPinned = pinned, CreatedById = authorId,
            CreatedAt = createdAt ?? DateTime.UtcNow,
        };
        db.Announcements.Add(announcement);
        db.SaveChanges();
        return announcement.Id;
    }

    /// <summary>Vlastní člen testu, čtení ostatních se do něj nemíchá.</summary>
    private (int Id, string Login) SeedMember(UserRole? role = null, string? pushEndpoint = null)
    {
        var login = $"e2e-{Guid.NewGuid():N}"[..16];
        var member = new Member
        {
            Name = "Jana", Surname = _name, Login = login, Email = $"{login}@demizon.test",
            PasswordHash = PasswordHasher.HashPassword(Password), Gender = Gender.Female,
            Roles = role is { } r ? [new MemberRole { Role = r }] : [],
        };
        if (pushEndpoint is not null)
            member.PushSubscriptions.Add(new PushSubscription { Endpoint = pushEndpoint, P256dh = "x", Auth = "x" });
        using var db = Fixture.App.NewContext();
        db.Members.Add(member);
        db.SaveChanges();
        return (member.Id, login);
    }

    private async Task<T> QueryAsync<T>(Func<AnnouncementService, Task<T>> query)
    {
        await using var db = Fixture.App.NewContext();
        return await query(new AnnouncementService(db, NullLogger<AnnouncementService>.Instance));
    }

    private Task<bool> IsReadAsync(int id, int memberId) =>
        QueryAsync(async s => (await s.GetAsync(id, memberId))!.IsRead);

    private async Task<List<Announcement>> StoredAsync()
    {
        await using var db = Fixture.App.NewContext();
        return await db.Announcements.AsNoTracking().Include(a => a.Reads)
            .Where(a => a.Title.Contains(_name)).ToListAsync();
    }

    private async Task ExpectMenuCountAsync(int memberId)
    {
        var unread = await QueryAsync(s => s.CountUnreadAsync(memberId));
        if (unread == 0)
            await Expect(MenuCount).ToHaveCountAsync(0, new() { Timeout = 10_000 });
        else
            await Expect(MenuCount).ToHaveTextAsync($"{unread}", new() { Timeout = 10_000 });
    }

    private ILocator Button(string name) => Page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    private ILocator DialogButton(string name) => Dialog.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    private ILocator Title => Dialog.GetByLabel("Nadpis");
    private ILocator Text => Dialog.GetByLabel("Text", new() { Exact = true });
    private ILocator Notify => Dialog.GetByRole(AriaRole.Switch, new() { Name = "Poslat upozornění" });
    private ILocator Pin => Dialog.GetByRole(AriaRole.Switch, new() { Name = "Připnout nahoru" });

    private Task ExpectNoDialogAsync() => Expect(Page.Locator(".mud-dialog")).ToHaveCountAsync(0);

    private Task ExpectMessageAsync(string text) =>
        Expect(Page.Locator(".mud-snackbar").Filter(new() { HasText = text })).ToBeVisibleAsync(new() { Timeout = 10_000 });

    private Task ExpectErrorAsync(ILocator parent, string text) =>
        Expect(parent.Locator(".mud-alert")).ToContainTextAsync(text, new() { Timeout = 10_000 });

    private Task OpenListAsync() => Page.GotoAsync(ListUrl, new() { WaitUntil = WaitUntilState.NetworkIdle });

    private async Task OpenAsync(int id)
    {
        await Page.GotoAsync($"{ListUrl}/{id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.Locator("h5")).ToContainTextAsync(_name, new() { Timeout = 20_000 });
    }

    /// <summary>Přechod uvnitř okruhu, bez nového načtení stránky.</summary>
    private Task NavigateInCircuitAsync(string url) => Page.EvaluateAsync("url => Blazor.navigateTo(url)", url);

    private async Task AssertNoOverflowAsync()
    {
        var (overflow, culprits) = await MeasureOverflowAsync(Page);
        Assert.True(overflow <= 2, $"Stránka přetéká o {overflow} px. Viníci: {string.Join(" | ", culprits)}");
    }

    private void RemoveRoles(int memberId)
    {
        using var db = Fixture.App.NewContext();
        db.MemberRoles.RemoveRange(db.MemberRoles.Where(r => r.MemberId == memberId));
        db.SaveChanges();
    }

    // ------------------------------------------------------------ AC-B1 seznam, přečtení a počet v menu, AC-B5

    [Fact]
    public async Task Seznam_odlisuje_neprectena_a_pripnuta_a_otevreni_srovna_pocet_v_menu()
    {
        var (memberId, login) = SeedMember();
        var pinned = Seed(" připnuté", pinned: true, createdAt: DateTime.UtcNow.AddDays(-3));
        var older = Seed(" starší", createdAt: DateTime.UtcNow.AddDays(-2));
        var newest = Seed(" nové");
        await QueryAsync(s => s.MarkReadAsync(older, memberId));
        await LoginAsync(login, Password);
        await Page.GetByRole(AriaRole.Link, new() { Name = "Oznámení" }).ClickAsync();

        await Expect(Items.Locator(".announcement-title > span")).ToHaveTextAsync(
            [$"{_name} připnuté", $"{_name} nové", $"{_name} starší"], new() { Timeout = 10_000 });
        await Expect(Items.GetByText("Nepřečtené")).ToHaveCountAsync(2);
        await Expect(Items.Nth(2).GetByText("Nepřečtené")).ToHaveCountAsync(0);
        await Expect(Items.Filter(new() { Has = Page.Locator("svg title", new() { HasText = "Připnuté" }) })).ToHaveCountAsync(1);
        await Expect(Page.GetByText("Vedení souboru vidí, kdo oznámení otevřel.")).ToBeVisibleAsync();
        await ExpectMenuCountAsync(memberId);

        // Samotný seznam nic neoznačí.
        Assert.False(await IsReadAsync(newest, memberId));
        var before = int.Parse(await MenuCount.InnerTextAsync());

        await Items.Nth(1).ClickAsync();
        await Expect(Body).ToHaveTextAsync("Text oznámení.");
        await Expect(MenuCount).ToHaveTextAsync($"{before - 1}");
        Assert.True(await IsReadAsync(newest, memberId));
        Assert.False(await IsReadAsync(pinned, memberId));
        await Expect(Page.GetByText("Vedení souboru vidí, kdo oznámení otevřel.")).ToBeVisibleAsync();

        await Page.GetByTitle("Zpět na oznámení").ClickAsync();
        await Expect(Items.GetByText("Nepřečtené")).ToHaveCountAsync(1);
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Oznacit_vse_schova_pocet_v_menu_a_plati_jen_pro_prihlaseneho()
    {
        var (memberId, login) = SeedMember();
        var (otherId, _) = SeedMember();
        Seed(" A");
        var id = Seed(" B");
        await LoginAsync(login, Password);
        await OpenListAsync();
        await ExpectMenuCountAsync(memberId);

        await Button("Označit vše jako přečtené").ClickAsync();

        await Expect(MenuCount).ToHaveCountAsync(0, new() { Timeout = 10_000 });
        await Expect(Items).ToHaveCountAsync(2);
        await Expect(Page.GetByText("Nepřečtené", new() { Exact = true })).ToHaveCountAsync(0);
        await Expect(Button("Označit vše jako přečtené")).ToHaveCountAsync(0);
        Assert.Equal(0, await QueryAsync(s => s.CountUnreadAsync(memberId)));
        Assert.False(await IsReadAsync(id, otherId));
    }

    [Fact]
    public async Task Predbezne_vykresleni_na_serveru_oznameni_neoznaci()
    {
        var (memberId, login) = SeedMember();
        var id = Seed(body: "Text ze serveru");
        await LoginAsync(login, Password);

        var response = await Context.APIRequest.GetAsync($"{Fixture.App.BaseUrl}{ListUrl}/{id}");

        Assert.Contains("Text ze serveru", System.Net.WebUtility.HtmlDecode(await response.TextAsync()));
        Assert.False(await IsReadAsync(id, memberId));
    }

    [Fact]
    public async Task Prechod_na_jine_oznameni_nacte_a_oznaci_i_to()
    {
        var (memberId, login) = SeedMember();
        var first = Seed(" první", body: "První text");
        var second = Seed(" druhé", body: "Druhý text");
        await LoginAsync(login, Password);
        await OpenAsync(first);
        await Expect(Body).ToHaveTextAsync("První text");
        await ExpectMenuCountAsync(memberId);

        await NavigateInCircuitAsync($"{ListUrl}/{second}");

        await Expect(Body).ToHaveTextAsync("Druhý text", new() { Timeout = 10_000 });
        for (var i = 0; i < 100 && !await IsReadAsync(second, memberId); i++)
            await Task.Delay(50);
        Assert.True(await IsReadAsync(second, memberId));
        await ExpectMenuCountAsync(memberId);
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Neuspesne_oznaceni_nezakryje_text()
    {
        var (memberId, login) = SeedMember();
        var id = Seed(body: "Text zůstává");
        await using (var db = Fixture.App.NewContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER e2e_block_reads BEFORE INSERT ON AnnouncementReads BEGIN SELECT RAISE(ABORT, 'e2e'); END");
        }

        await LoginAsync(login, Password);
        await OpenAsync(id);

        await ExpectMessageAsync("Oznámení se nepodařilo označit jako přečtené.");
        await Expect(Body).ToHaveTextAsync("Text zůstává");
        await ExpectMenuCountAsync(memberId);
    }

    [Fact]
    public async Task Cas_je_prazsky()
    {
        var (_, login) = SeedMember();
        var id = Seed(createdAt: new DateTime(2026, 7, 1, 22, 30, 0, DateTimeKind.Utc));
        await LoginAsync(login, Password);

        await OpenListAsync();
        await Expect(Items).ToContainTextAsync("2. 7. 2026 0:30");
        await OpenAsync(id);
        await Expect(Page.GetByText("2. 7. 2026 0:30")).ToBeVisibleAsync();
    }

    // ------------------------------------------------------------ AC-B2 text a odkazy

    [Fact]
    public async Task Text_drzi_odstavce_odkazy_jsou_jen_http_a_HTML_je_text()
    {
        const string text = "První odstavec.\n\n"
                            + "Přihláška (https://example.org/a?b=1&c=2), dotazy http://example.org/x.\n"
                            + "<b>tučně</b> <img src=x onerror=\"window.pwned=1\"><script>window.pwned=2</script>\n"
                            + "javascript:alert(1) ftp://example.org mailto:a@example.org";
        var id = Seed(body: text);
        await LoginAsMemberAsync();
        await OpenAsync(id);

        Assert.Equal(text, await Body.EvaluateAsync<string>("el => el.textContent"));
        Assert.Equal(text, await Body.InnerTextAsync());
        var links = Body.Locator("a");
        await Expect(links).ToHaveTextAsync(["https://example.org/a?b=1&c=2", "http://example.org/x"]);
        await Expect(links.First).ToHaveAttributeAsync("href", "https://example.org/a?b=1&c=2");
        foreach (var link in await links.AllAsync())
        {
            await Expect(link).ToHaveAttributeAsync("target", "_blank");
            await Expect(link).ToHaveAttributeAsync("rel", "noopener noreferrer");
        }

        await Expect(Body.Locator(":not(a)")).ToHaveCountAsync(0);
        Assert.True(await Page.EvaluateAsync<bool>("() => window.pwned === undefined"));
    }

    // ------------------------------------------------------------ AC-B3 práva

    [Theory]
    [InlineData(AppHost.MemberLogin, AppHost.MemberPassword, false)]
    [InlineData(AppHost.ContentManagerLogin, AppHost.ContentManagerPassword, false)]
    [InlineData(AppHost.KeeperLogin, AppHost.KeeperPassword, false)]
    [InlineData(AppHost.LeaderLogin, AppHost.LeaderPassword, true)]
    [InlineData(AppHost.AdminLogin, AppHost.AdminPassword, true)]
    public async Task Spravu_a_kdo_necetl_vidi_jen_admin_a_vudce(string login, string password, bool manages)
    {
        SeedMember();
        var id = Seed();
        var count = manages ? 1 : 0;
        await LoginAsync(login, password);

        await OpenListAsync();
        await Expect(Items).ToHaveCountAsync(1);
        await Expect(Button("Nové oznámení")).ToHaveCountAsync(count);

        await OpenAsync(id);
        await Expect(Button("Upravit")).ToHaveCountAsync(count);
        await Expect(Button("Smazat")).ToHaveCountAsync(count);
        await Expect(Readers).ToHaveCountAsync(count);
        if (manages)
        {
            // Kdo se dívá, už mezi nečtenáři není.
            var readers = (await QueryAsync(s => s.GetReadersAsync(id)))!;
            await Expect(Readers).ToContainTextAsync("Otevřelo: 1");
            await Expect(Readers).ToContainTextAsync($"Neotevřelo: {readers.Unread.Count}");
            await Expect(Readers.Locator("li")).ToHaveTextAsync(readers.Unread.Select(m => m.FullName).ToArray());
            await Expect(Readers).ToContainTextAsync($"Jana {_name}");
        }

        Assert.Empty(RelevantConsoleErrors);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("create")]
    [InlineData("edit")]
    [InlineData("delete")]
    [InlineData("readers")]
    public async Task Odebrana_role_plati_hned_i_na_otevrene_strance(string action)
    {
        var (memberId, login) = SeedMember(UserRole.Leader);
        var id = Seed();
        await LoginAsync(login, Password);
        if (action is "edit" or "delete")
        {
            await OpenAsync(id);
            await Expect(Readers).ToContainTextAsync("Otevřelo: 1");
        }
        else
        {
            await OpenListAsync();
        }

        if (action is "create" or "edit")
        {
            await Button(action == "create" ? "Nové oznámení" : "Upravit").ClickAsync();
            await Title.FillAsync($"{_name} bez práva");
            await Text.FillAsync("Bez práva");
        }

        RemoveRoles(memberId);

        switch (action)
        {
            case "create" or "edit":
                await DialogButton(action == "create" ? "Zveřejnit" : "Uložit").ClickAsync();
                await ExpectErrorAsync(Dialog, "nemáš oprávnění");
                await Expect(Text).ToHaveValueAsync("Bez práva");
                break;
            case "open":
                await Button("Nové oznámení").ClickAsync();
                await ExpectErrorAsync(Page.Locator(".mud-main-content"), "nemáš oprávnění");
                await ExpectNoDialogAsync();
                break;
            case "delete":
                await Button("Smazat").ClickAsync();
                await DialogButton("Smazat").ClickAsync();
                await ExpectErrorAsync(Page.Locator(".mud-main-content"), "nemáš oprávnění");
                break;
            default:
                await Items.ClickAsync();
                await ExpectErrorAsync(Readers, "nemáš oprávnění");
                await Expect(Readers.Locator("li")).ToHaveCountAsync(0);
                break;
        }

        var stored = Assert.Single(await StoredAsync());
        Assert.Equal((_name, "Text oznámení."), (stored.Title, stored.Body));
    }

    // ------------------------------------------------------------ AC-B3 formulář

    [Fact]
    public async Task Dvojklik_zalozi_jedno_oznameni_a_autor_ho_ma_prectene()
    {
        var (memberId, login) = SeedMember(UserRole.Leader);
        Seed(" cizí");
        await LoginAsync(login, Password);
        await OpenListAsync();
        await ExpectMenuCountAsync(memberId);

        // Přibylo mezitím odjinud, po založení se má v menu objevit taky.
        Seed(" mezitím");
        await Button("Nové oznámení").ClickAsync();
        await Title.FillAsync($"  {_name} sraz ");
        await Text.FillAsync("První řádek\n\nDruhý");
        await Pin.ClickAsync();
        await DialogButton("Zveřejnit").DblClickAsync();

        await ExpectMessageAsync("Oznámení zveřejněno.");
        await ExpectNoDialogAsync();
        await Expect(Items).ToHaveCountAsync(3);
        await Expect(Items.First).ToContainTextAsync($"{_name} sraz");
        await Expect(Items.First).ToContainTextAsync($"Jana {_name}");
        var stored = Assert.Single(await StoredAsync(), a => a.Title == $"{_name} sraz");
        Assert.Equal(("První řádek\n\nDruhý", true, (int?)memberId), (stored.Body, stored.IsPinned, stored.CreatedById));
        Assert.Equal([memberId], stored.Reads.Select(r => r.MemberId));
        await ExpectMenuCountAsync(memberId);
        Assert.Empty(RelevantConsoleErrors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Upozorneni_je_predem_zapnute_a_jde_vypnout(bool notify)
    {
        // Odeslání na vymyšlenou adresu selže a do výstupu hosta se zapíše, komu mělo jít.
        var endpoint = $"https://push.invalid/{Guid.NewGuid():N}";
        SeedMember(pushEndpoint: endpoint);
        await LoginAsync(AppHost.LeaderLogin, AppHost.LeaderPassword);
        await OpenListAsync();
        await Button("Nové oznámení").ClickAsync();
        await Expect(Notify).ToBeCheckedAsync();
        if (!notify)
            await Notify.ClickAsync();
        await Title.FillAsync(_name);
        await Text.FillAsync("Text");
        await DialogButton("Zveřejnit").ClickAsync();
        await ExpectMessageAsync("Oznámení zveřejněno.");

        var isSent = false;
        for (var i = 0; i < (notify ? 200 : 40) && !isSent; i++)
        {
            isSent = Fixture.App.Output().Contains(endpoint);
            await Task.Delay(50);
        }

        Assert.Equal(notify, isSent);
    }

    [Fact]
    public async Task Formular_nepusti_prazdny_ani_dlouhy_text_a_sam_se_nezavre()
    {
        await LoginAsync(AppHost.LeaderLogin, AppHost.LeaderPassword);
        await OpenListAsync();
        await Button("Nové oznámení").ClickAsync();
        await Title.FillAsync("   ");
        await DialogButton("Zveřejnit").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Vyplň nadpis.");
        await Expect(Dialog).ToContainTextAsync("Vyplň text.");

        await Title.FillAsync(_name.PadRight(101, 'x'));
        await Text.FillAsync(new string('y', 4001));
        await DialogButton("Zveřejnit").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Nejvýš 100 znaků");
        await Expect(Dialog).ToContainTextAsync("Nejvýš 4000 znaků");

        await Page.Keyboard.PressAsync("Escape");
        await Page.Mouse.ClickAsync(5, 5);
        await Page.WaitForTimeoutAsync(500);
        await Expect(Title).ToHaveValueAsync(_name.PadRight(101, 'x'));
        Assert.Empty(await StoredAsync());

        // Hranice projde.
        await Title.FillAsync(_name.PadRight(100, 'x'));
        await Text.FillAsync(new string('y', 4000));
        await DialogButton("Zveřejnit").ClickAsync();
        await ExpectMessageAsync("Oznámení zveřejněno.");
        Assert.Equal((100, 4000), (Assert.Single(await StoredAsync()).Title.Length, (await StoredAsync())[0].Body.Length));
    }

    [Fact]
    public async Task Tlacitko_zpet_v_prohlizeci_se_na_rozepsany_text_zepta()
    {
        await LoginAsync(AppHost.LeaderLogin, AppHost.LeaderPassword);
        await Page.GotoAsync("/Admin/Profile", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Page.GetByRole(AriaRole.Link, new() { Name = "Oznámení" }).ClickAsync();
        await Button("Nové oznámení").ClickAsync();
        await Text.FillAsync("Rozepsaný text");

        await Page.EvaluateAsync("() => history.back()");
        await DialogButton("Zpět k úpravám").ClickAsync();
        await Expect(Page.Locator(".mud-dialog")).ToHaveCountAsync(1);
        await Expect(Text).ToHaveValueAsync("Rozepsaný text");

        await Page.EvaluateAsync("() => history.back()");
        await DialogButton("Zahodit").ClickAsync();
        await Page.WaitForURLAsync("**/Admin/Profile");
        await ExpectNoDialogAsync();
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Zpet_ve_formulari_se_na_rozepsany_text_zepta()
    {
        await LoginAsync(AppHost.LeaderLogin, AppHost.LeaderPassword);
        await Page.GotoAsync("/Admin/Announcements", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Button("Nové oznámení").ClickAsync();
        await DialogButton("Zpět").ClickAsync();
        await ExpectNoDialogAsync();

        await Button("Nové oznámení").ClickAsync();
        await Text.FillAsync("Rozepsaný text");
        await DialogButton("Zpět").ClickAsync();
        await DialogButton("Zpět k úpravám").ClickAsync();
        await Expect(Text).ToHaveValueAsync("Rozepsaný text");

        await DialogButton("Zpět").ClickAsync();
        await DialogButton("Zahodit").ClickAsync();
        await ExpectNoDialogAsync();
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Uprava_ukaze_upraveno_a_precteni_necha()
    {
        var (memberId, _) = SeedMember();
        var id = Seed();
        await QueryAsync(s => s.MarkReadAsync(id, memberId));
        await LoginAsAdminAsync();
        await OpenAsync(id);
        await Expect(Page.GetByText("upraveno")).ToHaveCountAsync(0);

        await Button("Upravit").ClickAsync();
        await Expect(Title).ToHaveValueAsync(_name);
        await Expect(Text).ToHaveValueAsync("Text oznámení.");
        await Expect(Notify).ToHaveCountAsync(0);
        await Text.FillAsync("Opravený text");
        await Pin.ClickAsync();
        await DialogButton("Uložit").ClickAsync();

        await ExpectMessageAsync("Oznámení uloženo.");
        await Expect(Body).ToHaveTextAsync("Opravený text");
        await Expect(Page.GetByText("upraveno")).ToBeVisibleAsync();
        await Expect(Page.GetByText("Připnuté")).ToBeVisibleAsync();
        Assert.True(await IsReadAsync(id, memberId));
        Assert.True(Assert.Single(await StoredAsync()).IsPinned);
    }

    // ------------------------------------------------------------ smazání a smazané oznámení

    [Fact]
    public async Task Smazani_se_zepta_a_srovna_pocet_v_menu()
    {
        var (memberId, login) = SeedMember(UserRole.Leader);
        var id = Seed();
        Seed(" druhé");
        await LoginAsync(login, Password);
        await OpenAsync(id);

        await Button("Smazat").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Zmizí všem členům a nejde obnovit.");
        await DialogButton("Zrušit").ClickAsync();
        await ExpectNoDialogAsync();
        Assert.Equal(2, (await StoredAsync()).Count);

        Seed(" mezitím");
        await Button("Smazat").ClickAsync();
        await DialogButton("Smazat").ClickAsync();

        await ExpectMessageAsync("Oznámení smazáno.");
        await Expect(Items).ToHaveCountAsync(2);
        Assert.DoesNotContain(await StoredAsync(), a => a.Id == id);
        await ExpectMenuCountAsync(memberId);
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Smazane_oznameni_ma_srozumitelnou_hlasku_a_rozepsany_text_zustane()
    {
        var id = Seed();
        await LoginAsAdminAsync();
        await OpenAsync(id);
        await Button("Upravit").ClickAsync();
        await Text.FillAsync("Rozepsaná oprava");
        await QueryAsync(s => s.DeleteAsync(id));

        await DialogButton("Uložit").ClickAsync();
        await ExpectErrorAsync(Dialog, "Oznámení mezitím někdo smazal");
        await Expect(Text).ToHaveValueAsync("Rozepsaná oprava");
        await DialogButton("Zpět").ClickAsync();
        await DialogButton("Zahodit").ClickAsync();
        await ExpectNoDialogAsync();
        await Expect(Page.GetByText("Oznámení už neexistuje.")).ToBeVisibleAsync();

        await Page.GotoAsync($"{ListUrl}/{id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.GetByText("Oznámení už neexistuje.")).ToBeVisibleAsync();
        await Expect(Button("Upravit")).ToHaveCountAsync(0);
        Assert.Empty(RelevantConsoleErrors);
    }

    // ------------------------------------------------------------ AC-B4 čerstvá data

    [Fact]
    public async Task Okruh_ukaze_co_mezitim_zmenil_nekdo_jiny()
    {
        var (memberId, login) = SeedMember(UserRole.Leader);
        var id = Seed();
        await LoginAsync(login, Password);
        await OpenAsync(id);
        await Expect(Body).ToHaveTextAsync("Text oznámení.");
        await ExpectMenuCountAsync(memberId);

        await QueryAsync(s => s.UpdateAsync(id, new AnnouncementInput($"{_name} jinak", "Změněný text", true)));
        Seed(" další");

        // Formulář nesmí nabídnout starý text, uložením by cizí úpravu přepsal.
        await Button("Upravit").ClickAsync();
        await Expect(Text).ToHaveValueAsync("Změněný text");
        await DialogButton("Zpět").ClickAsync();
        await Expect(Body).ToHaveTextAsync("Změněný text");

        await Page.GetByTitle("Zpět na oznámení").ClickAsync();
        await Expect(Items.Locator(".announcement-title > span")).ToHaveTextAsync([$"{_name} jinak", $"{_name} další"]);
        await ExpectMenuCountAsync(memberId);
    }

    // ------------------------------------------------------------ AC-B6 veřejný web a telefon

    [Fact]
    public async Task Neprihlaseny_oznameni_neuvidi_na_webu_ani_na_jeho_adrese()
    {
        var id = Seed(body: "Tajný text", pinned: true);

        foreach (var url in new[] { "/", "/Events", ListUrl, $"{ListUrl}/{id}" })
        {
            var response = await Page.GotoAsync(url, new() { WaitUntil = WaitUntilState.NetworkIdle });
            var html = System.Net.WebUtility.HtmlDecode(await response!.TextAsync());
            await Page.WaitForFunctionAsync("() => window.Blazor !== undefined");
            foreach (var content in new[] { html, await Page.ContentAsync() })
            {
                Assert.DoesNotContain(_name, content);
                Assert.DoesNotContain("Tajný text", content);
                Assert.DoesNotContain("Admin/Announcements\"", content);
            }
        }
    }

    [Theory]
    [InlineData(1440, "desktop")]
    [InlineData(390, "mobile")]
    public async Task Seznam_detail_a_formular_nepretekaji(int width, string capture)
    {
        var (_, login) = SeedMember(UserRole.Leader);
        int authorId;
        await using (var db = Fixture.App.NewContext())
            authorId = db.Members.Single(m => m.Login == AppHost.AdminLogin).Id;
        var url = "https://example.org/" + new string('a', 120);
        Seed(" " + new string('W', 75), "Dlouhé slovo " + new string('x', 150), authorId: authorId);
        var id = Seed(" sraz na hody", $"Ahoj,\n\nsraz je v sobotu v 9:00 u kulturního domu.\nPřihláška: {url}.\n\nVezměte si kroje.",
            pinned: true, authorId: authorId);
        await QueryAsync(s => s.UpdateAsync(id, new AnnouncementInput($"{_name} sraz na hody",
            $"Ahoj,\n\nsraz je v sobotu v 9:30 u kulturního domu.\nPřihláška: {url}.\n\nVezměte si kroje.", true)));
        await Page.SetViewportSizeAsync(width, 844);
        await LoginAsync(login, Password);

        await OpenListAsync();
        await Expect(Items).ToHaveCountAsync(2);
        await AssertNoOverflowAsync();
        await CaptureAsync($"{capture}-announcements");

        await Button("Nové oznámení").ClickAsync();
        await Expect(Title).ToBeVisibleAsync();
        await Page.WaitForTimeoutAsync(500);
        await Expect(Dialog.GetByText("Vyplň nadpis.")).ToHaveCountAsync(0);
        await AssertNoOverflowAsync();
        await CaptureAsync($"{capture}-announcement-form");
        await DialogButton("Zpět").ClickAsync();
        await ExpectNoDialogAsync();

        await Items.First.ClickAsync();
        await Expect(Readers).ToContainTextAsync("Neotevřelo:", new() { Timeout = 10_000 });
        await AssertNoOverflowAsync();
        await CaptureAsync($"{capture}-announcement");
    }
}
