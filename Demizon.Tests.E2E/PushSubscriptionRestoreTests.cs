using CryptoHelper;
using Demizon.Core.Services.Authentication;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// A password change deletes the push subscriptions on the server, signing out deletes the one of the browser. The
/// browser gets it back after the same member signs in, but not when the member removed it on purpose. Headless Chromium has no push service, so
/// the subscription itself is faked; everything that decides about it is the real code.
/// </summary>
public class PushSubscriptionRestoreTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    private const string OldPassword = "e2e-stare-heslo";
    private const string NewPassword = "e2e-nove-heslo-1";
    private const string OwnerKey = "demizonPushOwner";

    /// <summary>
    /// The browser keeps its subscription over reloads and sign-ins, hence localStorage. <c>pushReads</c> counts how
    /// often the page asked for it: the restore asks first, the profile only after the restore has finished.
    /// </summary>
    private const string FakePush = """
        (() => {
            const key = 'e2ePushEndpoint';
            window.pushReads = 0;
            window.permissionRequests = 0;
            const subscription = endpoint => ({
                toJSON: () => ({ endpoint, keys: { p256dh: 'e2e-p256dh', auth: 'e2e-auth' } }),
                unsubscribe: async () => { localStorage.removeItem(key); return true; },
            });
            const registration = {
                pushManager: {
                    getSubscription: async () => {
                        window.pushReads++;
                        if (localStorage.getItem('e2ePushBroken')) throw new Error('E2E push failure');
                        if (window.pushHangs) return new Promise(() => {});
                        const endpoint = localStorage.getItem(key);
                        return endpoint ? subscription(endpoint) : null;
                    },
                    subscribe: async () => {
                        localStorage.setItem(key, `https://push.test/${crypto.randomUUID()}`);
                        return subscription(localStorage.getItem(key));
                    },
                },
            };
            Object.defineProperty(navigator, 'serviceWorker', { value: {
                ready: Promise.resolve(registration),
                register: async () => registration,
                getRegistration: async () => registration,
            } });
            Object.defineProperty(Notification, 'permission', { get: () => 'granted' });
            Notification.requestPermission = async () => { window.permissionRequests++; return 'granted'; };
        })();
        """;

    /// <summary>The application is shared by the whole collection, others count who a notification reached.</summary>
    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        using var db = Fixture.App.NewContext();
        db.PushSubscriptions.RemoveRange(db.PushSubscriptions.Where(s => s.Endpoint.StartsWith("https://push.test/")));
        db.SaveChanges();
    }

    private ILocator Toggle => Page.Locator(".mud-switch input");

    private (string Login, int Id) SeedMember(params UserRole[] roles)
    {
        var login = $"e2e-{Guid.NewGuid():N}"[..16];
        using var db = Fixture.App.NewContext();
        var member = new Member
        {
            Name = login, Surname = "Test", Login = login, Email = $"{login}@demizon.test",
            PasswordHash = PasswordHasher.HashPassword(OldPassword), Gender = Gender.Male,
            Roles = roles.Select(r => new MemberRole { Role = r }).ToList(),
        };
        db.Members.Add(member);
        db.SaveChanges();
        return (login, member.Id);
    }

    private string Fingerprint(int memberId)
    {
        using var db = Fixture.App.NewContext();
        return PasswordFingerprint.Compute(db.Members.Single(m => m.Id == memberId).PasswordHash);
    }

    private List<string> StoredEndpoints(int memberId)
    {
        using var db = Fixture.App.NewContext();
        return db.PushSubscriptions.Where(s => s.MemberId == memberId).Select(s => s.Endpoint).ToList();
    }

    private void ForgetOnServer(int memberId)
    {
        using var db = Fixture.App.NewContext();
        db.PushSubscriptions.RemoveRange(db.PushSubscriptions.Where(s => s.MemberId == memberId));
        db.SaveChanges();
    }

    private Task<string?> OwnerAsync() => Page.EvaluateAsync<string?>($"localStorage.getItem('{OwnerKey}')");

    private Task SetOwnerAsync(int memberId, string fingerprint) =>
        Page.EvaluateAsync($"demizonPush.setOwner({memberId}, '{fingerprint}')");

    private static string Owner(int memberId, string fingerprint) =>
        $$"""{"memberId":{{memberId}},"fingerprint":"{{fingerprint}}"}""";

    /// <summary>Opens the profile and waits until the restore has finished and the switch shows its result.</summary>
    private async Task OpenProfileAsync()
    {
        await Page.GotoAsync("/Admin/Profile", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await WaitForRestoreAsync();
    }

    private async Task WaitForRestoreAsync()
    {
        await Page.WaitForFunctionAsync("window.pushReads >= 2");
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
    }

    private async Task<string> TurnOnAsync(int memberId)
    {
        await OpenProfileAsync();
        await Toggle.CheckAsync();
        await Expect(Page.GetByText("Notifikace zapnuty.")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        return Assert.Single(StoredEndpoints(memberId));
    }

    private async Task ExpectToggleAsync(bool on)
    {
        await Expect(Toggle).ToBeCheckedAsync(new() { Checked = on });
        await Expect(Page.GetByText(on ? "Notifikace zapnuty" : "Notifikace vypnuty", new() { Exact = true }))
            .ToBeVisibleAsync();
        await Expect(Page.GetByText(on ? "Aktivní na 1" : "Žádné aktivní zařízení.")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task Po_zmene_hesla_se_odber_tohoto_prohlizece_obnovi()
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        var endpoint = await TurnOnAsync(id);
        await ExpectToggleAsync(true);
        var oldFingerprint = Fingerprint(id);
        Assert.Equal(Owner(id, oldFingerprint), await OwnerAsync());

        var password = Page.GetByLabel("Nové heslo (ponech prázdné pro zachování)");
        await password.FillAsync(NewPassword);
        await password.BlurAsync();
        var confirm = Page.GetByLabel("Nové heslo znovu");
        await Expect(confirm).ToBeEnabledAsync();
        await confirm.FillAsync(NewPassword);
        await confirm.BlurAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Uložit změny" }).ClickAsync();
        await Page.WaitForURLAsync("**/Admin/Profile?passwordChanged=true");
        await WaitForRestoreAsync();

        await ExpectToggleAsync(true);
        Assert.Equal(endpoint, Assert.Single(StoredEndpoints(id)));
        Assert.NotEqual(oldFingerprint, Fingerprint(id));
        Assert.Equal(Owner(id, Fingerprint(id)), await OwnerAsync());
        Assert.Equal(0, await Page.EvaluateAsync<int>("window.permissionRequests"));
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Odber_zruseny_z_jineho_zarizeni_se_nevrati()
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        await TurnOnAsync(id);
        ForgetOnServer(id);

        await OpenProfileAsync();

        await ExpectToggleAsync(false);
        Assert.Empty(StoredEndpoints(id));
        Assert.Equal(Owner(id, Fingerprint(id)), await OwnerAsync());
    }

    [Fact]
    public async Task Jiny_clen_ve_stejnem_prohlizeci_odber_nedostane()
    {
        await Context.AddInitScriptAsync(FakePush);
        var first = SeedMember();
        var second = SeedMember();
        await LoginAsync(first.Login, OldPassword);
        await TurnOnAsync(first.Id);
        await Page.GotoAsync("/Logout");
        await LoginAsync(second.Login, OldPassword);

        await OpenProfileAsync();

        await ExpectToggleAsync(false);
        Assert.Empty(StoredEndpoints(second.Id));
        Assert.Single(StoredEndpoints(first.Id));
        Assert.Equal(Owner(first.Id, Fingerprint(first.Id)), await OwnerAsync());
    }

    private const string AppBarSignOut = "a[title='Odhlásit']";

    private async Task SignOutAsync(string link = AppBarSignOut)
    {
        await Page.Locator(link).ClickAsync();
        await Expect(Page.Locator("a[title='Přihlásit']")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        Assert.DoesNotContain(await Context.CookiesAsync(), c => c.Name.Contains("Cookies"));
    }

    [Theory]
    [InlineData("/Admin/Profile", AppBarSignOut)]
    [InlineData("/", AppBarSignOut)]
    [InlineData("/Login", "a[href='/SignOut']")]
    public async Task Odhlaseni_smaze_odber_a_prihlaseni_stejneho_clena_ho_vrati(string page, string link)
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        var endpoint = await TurnOnAsync(id);
        await Page.GotoAsync(page, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        await SignOutAsync(link);

        Assert.Empty(StoredEndpoints(id));
        Assert.Equal($$"""{"memberId":{{id}},"fingerprint":null}""", await OwnerAsync());

        await LoginAsync(login, OldPassword);
        await OpenProfileAsync();

        await ExpectToggleAsync(true);
        Assert.Equal(endpoint, Assert.Single(StoredEndpoints(id)));
        Assert.Equal(Owner(id, Fingerprint(id)), await OwnerAsync());
        Assert.Equal(0, await Page.EvaluateAsync<int>("window.permissionRequests"));
        Assert.Empty(RelevantConsoleErrors);
    }

    /// <summary>Loaded as a whole page: that is what a click does before the circuit connects.</summary>
    [Fact]
    public async Task Prime_otevreni_stranky_odhlaseni_odber_smaze_a_neprihlaseneho_jen_presmeruje()
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        await TurnOnAsync(id);

        for (var i = 0; i < 2; i++)
        {
            await Page.GotoAsync("/SignOut", new PageGotoOptions { WaitUntil = WaitUntilState.Commit });
            await Page.WaitForURLAsync($"{Fixture.App.BaseUrl}/");
            await Expect(Page.Locator("a[title='Přihlásit']")).ToBeVisibleAsync();
        }

        Assert.Empty(StoredEndpoints(id));
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Navrat_k_neulozenym_zmenam_misto_odhlaseni_odber_necha()
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember(UserRole.Leader);
        var ev = new Event { Name = login, DateFrom = DateTime.Today.AddDays(30), DateTo = DateTime.Today.AddDays(30).AddHours(2) };
        using (var db = Fixture.App.NewContext())
        {
            db.Events.Add(ev);
            db.SaveChanges();
        }

        try
        {
            await LoginAsync(login, OldPassword);
            await TurnOnAsync(id);
            await Page.GotoAsync($"/Events/Detail/{ev.Id}/Program", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
            ILocator Button(string name) => Page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });
            var dialog = Page.Locator(".mud-dialog");
            await Button("Upravit").ClickAsync();
            await Button("Text").ClickAsync();
            await dialog.GetByLabel("Text", new() { Exact = true }).FillAsync("Příchod");
            await Button("Použít").ClickAsync();
            await Expect(dialog).ToHaveCountAsync(0);

            await Page.Locator(AppBarSignOut).ClickAsync();
            await Expect(dialog).ToContainTextAsync("Zahodit neuložené změny?");
            await Button("Zpět k úpravám").ClickAsync();
            await Expect(dialog).ToHaveCountAsync(0);

            Assert.Single(StoredEndpoints(id));
            Assert.Equal(Owner(id, Fingerprint(id)), await OwnerAsync());
        }
        finally
        {
            using var db = Fixture.App.NewContext();
            db.Events.Remove(db.Events.Single(e => e.Id == ev.Id));
            db.SaveChanges();
        }
    }

    [Fact]
    public async Task Po_odhlaseni_jiny_clen_odber_nedostane()
    {
        await Context.AddInitScriptAsync(FakePush);
        var first = SeedMember();
        var second = SeedMember();
        await LoginAsync(first.Login, OldPassword);
        await TurnOnAsync(first.Id);
        await SignOutAsync();
        await LoginAsync(second.Login, OldPassword);

        await OpenProfileAsync();

        await ExpectToggleAsync(false);
        Assert.Empty(StoredEndpoints(first.Id));
        Assert.Empty(StoredEndpoints(second.Id));

        // Neither does signing out the second member take the mark of the first one.
        await SignOutAsync();
        await LoginAsync(first.Login, OldPassword);
        await OpenProfileAsync();
        await ExpectToggleAsync(true);
    }

    public enum Off { Never, TurnedOff, RemovedElsewhere }

    [Theory]
    [InlineData(Off.Never)]
    [InlineData(Off.TurnedOff)]
    [InlineData(Off.RemovedElsewhere)]
    public async Task Vypnuta_upozorneni_se_po_odhlaseni_a_prihlaseni_nezapnou(Off reason)
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        if (reason != Off.Never)
            await TurnOnAsync(id);
        if (reason == Off.TurnedOff)
        {
            await Toggle.UncheckAsync();
            await ExpectToggleAsync(false);
        }
        if (reason == Off.RemovedElsewhere)
            ForgetOnServer(id);

        await SignOutAsync();
        await LoginAsync(login, OldPassword);
        await OpenProfileAsync();

        await ExpectToggleAsync(false);
        Assert.Empty(StoredEndpoints(id));
    }

    [Theory]
    [InlineData("localStorage.setItem('e2ePushBroken', '1')")]
    [InlineData("window.pushHangs = true")]
    public async Task Selhani_skriptu_odhlaseni_nezastavi(string failure)
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        await TurnOnAsync(id);
        await Page.EvaluateAsync($"() => {{ {failure}; }}");

        await SignOutAsync();
    }

    [Fact]
    public async Task Chyba_databaze_odhlaseni_nezastavi()
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        await TurnOnAsync(id);
        await using var db = Fixture.App.NewContext();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE PushSubscriptions RENAME TO PushSubscriptionsAway");

        try
        {
            await SignOutAsync();
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE PushSubscriptionsAway RENAME TO PushSubscriptions");
        }
    }

    /// <summary>
    /// The application itself waits up to 30 seconds for the lock. Only the way to <c>/Logout</c> is measured: the
    /// endpoint reads the member from the same database.
    /// </summary>
    [Fact]
    public async Task Zamcena_databaze_odhlaseni_nezdrzi()
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        await TurnOnAsync(id);
        await using var db = Fixture.App.NewContext();
        await db.Database.OpenConnectionAsync();
        await db.Database.ExecuteSqlRawAsync("BEGIN IMMEDIATE");

        try
        {
            await Page.RunAndWaitForRequestAsync(
                () => Page.Locator(AppBarSignOut).ClickAsync(new() { NoWaitAfter = true }),
                "**/Logout", new() { Timeout = 10_000 });
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("ROLLBACK");
        }

        await Expect(Page.Locator("a[title='Přihlásit']")).ToBeVisibleAsync(new() { Timeout = 30_000 });
    }

    /// <summary>Subscriptions from before the mark existed: only one the server knows is this member's.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Odber_bez_znacky_ji_dostane_jen_kdyz_ho_server_zna(bool known)
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        await TurnOnAsync(id);
        await Page.EvaluateAsync($"localStorage.removeItem('{OwnerKey}')");
        if (!known)
            ForgetOnServer(id);

        await OpenProfileAsync();

        await ExpectToggleAsync(known);
        Assert.Equal(known ? 1 : 0, StoredEndpoints(id).Count);
        Assert.Equal(known ? Owner(id, Fingerprint(id)) : null, await OwnerAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Vypnuti_smaze_znacku_i_odber(bool allDevices)
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        await TurnOnAsync(id);

        if (allDevices)
            await Page.GetByRole(AriaRole.Button, new() { Name = "Odregistrovat všechna zařízení" }).ClickAsync();
        else
            await Toggle.UncheckAsync();

        await ExpectToggleAsync(false);
        Assert.Empty(StoredEndpoints(id));
        Assert.Null(await OwnerAsync());
    }

    [Fact]
    public async Task Chyba_pri_obnoveni_stranku_neshodi()
    {
        await Context.AddInitScriptAsync(FakePush);
        var (login, id) = SeedMember();
        await LoginAsync(login, OldPassword);
        await TurnOnAsync(id);
        await SetOwnerAsync(id, "jiny-otisk");
        await Page.EvaluateAsync("localStorage.setItem('e2ePushBroken', '1')");

        // The profile asks again only after the failed restore, which proves that the circuit is still alive.
        await OpenProfileAsync();
        await Expect(Page.GetByText("Tvůj prohlížeč nepodporuje push notifikace.")).ToBeVisibleAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Uložit změny" }).ClickAsync();
        await Expect(Page.GetByText("Profil uložen.")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await Expect(Page.Locator("#blazor-error-ui")).ToBeHiddenAsync();
    }

    /// <summary>The real browser API: without a registered service worker <c>ready</c> would never resolve.</summary>
    [Fact]
    public async Task Prohlizec_bez_service_workeru_odpovi_hned()
    {
        var (login, _) = SeedMember();
        await LoginAsync(login, OldPassword);
        await Page.GotoAsync("/Admin/Profile", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

        var answered = await Page.EvaluateAsync<bool>("""
            () => Promise.race([
                Promise.all([demizonPush.getSubscription(), demizonPush.unsubscribe()]).then(() => true),
                new Promise(resolve => setTimeout(() => resolve(false), 3000)),
            ])
            """);

        Assert.True(answered);
    }
}
