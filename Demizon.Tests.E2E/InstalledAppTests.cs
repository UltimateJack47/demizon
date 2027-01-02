using System.Text.Json;
using CryptoHelper;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// The site opened from the home screen of an iPhone and the way there. Chromium stands in for Safari: what differs
/// (<c>navigator.standalone</c>, the user agent, the missing push API, the safe area) is faked, the rest is real.
/// </summary>
public class InstalledAppTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    private const string Password = "e2e-iphone-heslo";
    private const int InsetTop = 59;
    private const int InsetBottom = 34;
    private const string BackArrow = "a:has(path[d^='M20 11H7.83']), button:has(path[d^='M20 11H7.83'])";
    private const string Guide = "Přidat na plochu";
    private const string Unsupported = "Tvůj prohlížeč nepodporuje push notifikace.";

    protected override int ViewportWidth => 393;
    protected override int ViewportHeight => 852;

    private const string Installed = "Object.defineProperty(navigator, 'standalone', { value: true });";

    /// <summary>Safari outside the home screen knows neither of them.</summary>
    private const string NoPushApi = "delete window.Notification; delete window.PushManager;";

    /// <summary>
    /// Push API that starts with no decision. <c>pushLog</c> keeps the order of the calls and whether the permission was
    /// asked for inside a click: <c>window.event</c> is set only while the handler runs.
    /// </summary>
    private static string FakePush(string answer) => $$"""
        (() => {
            window.pushLog = [];
            let permission = 'default';
            const endpoint = 'https://push.test/iphone-' + crypto.randomUUID();
            const subscription = {
                toJSON: () => ({ endpoint, keys: { p256dh: 'p', auth: 'a' } }),
                unsubscribe: async () => { current = null; return true; },
            };
            let current = null;
            const registration = { pushManager: {
                getSubscription: async () => current,
                subscribe: async () => { pushLog.push('subscribe'); if (window.subscribeFails) throw new Error('E2E'); return current = subscription; },
            } };
            Object.defineProperty(navigator, 'serviceWorker', { value: {
                ready: Promise.resolve(registration),
                register: async () => { pushLog.push('register'); return registration; },
                getRegistration: async () => registration,
            } });
            Object.defineProperty(Notification, 'permission', { get: () => permission });
            Notification.requestPermission = async () => {
                pushLog.push('ask in ' + window.event?.type);
                return permission = '{{answer}}';
            };
        })();
        """;

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        using var db = Fixture.App.NewContext();
        db.PushSubscriptions.RemoveRange(db.PushSubscriptions.Where(s => s.Endpoint.StartsWith("https://push.test/iphone-")));
        db.SaveChanges();
    }

    private static string Device(string userAgent, int touchPoints) => $$"""
        Object.defineProperty(navigator, 'userAgent', { value: '{{userAgent}}' });
        Object.defineProperty(navigator, 'maxTouchPoints', { value: {{touchPoints}} });
        """;

    private static readonly string IPhone = Device(
        "Mozilla/5.0 (iPhone; CPU iPhone OS 18_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.5 Mobile/15E148 Safari/604.1", 5);

    private const string MacAgent =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.5 Safari/605.1.15";

    private static readonly string IPad = Device(MacAgent, 5);
    private static readonly string Mac = Device(MacAgent, 0);

    private ILocator Toggle => Page.Locator(".mud-switch input");

    private (string Login, int Id) SeedMember()
    {
        var login = $"e2e-{Guid.NewGuid():N}"[..16];
        using var db = Fixture.App.NewContext();
        var member = new Member
        {
            Name = login, Surname = "Test", Login = login, Email = $"{login}@demizon.test",
            PasswordHash = PasswordHasher.HashPassword(Password), Gender = Gender.Male,
        };
        db.Members.Add(member);
        db.SaveChanges();
        return (login, member.Id);
    }

    private int Subscriptions(int memberId)
    {
        using var db = Fixture.App.NewContext();
        return db.PushSubscriptions.Count(s => s.MemberId == memberId);
    }

    private Task GotoAsync(string url) =>
        Page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

    private async Task<int> OpenProfileAsync(string script)
    {
        await Context.AddInitScriptAsync(script);
        var (login, id) = SeedMember();
        await LoginAsync(login, Password);
        await GotoAsync("/Admin/Profile");
        return id;
    }

    private async Task SetNotchAsync(int top, int right, int bottom, int left)
    {
        var cdp = await Context.NewCDPSessionAsync(Page);
        await cdp.SendAsync("Emulation.setSafeAreaInsetsOverride", new Dictionary<string, object>
        {
            ["insets"] = new { top, right, bottom, left },
        });
    }

    private async Task<LocatorBoundingBoxResult> BoxAsync(string selector) =>
        (await Page.Locator(selector).First.BoundingBoxAsync())!;

    // --- Turning notifications on ---

    [Theory]
    [InlineData(null)]
    [InlineData("Space")]
    [InlineData("Enter")]
    [InlineData("ArrowRight")]
    public async Task O_povoleni_se_zada_primo_v_klepnuti_a_pred_vsim_ostatnim(string? key)
    {
        var id = await OpenProfileAsync(FakePush("granted"));
        await Expect(Toggle).ToBeEnabledAsync();

        if (key is not null)
            await Toggle.PressAsync(key);
        else
            await Page.Locator(".mud-switch").ClickAsync();

        await Expect(Page.GetByText("Notifikace zapnuty.")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        Assert.Equal([key is null ? "ask in click" : "ask in keydown", "register", "subscribe"], await Page.EvaluateAsync<string[]>("pushLog"));
        Assert.Equal(1, Subscriptions(id));

        if (key == "Space")
            await Toggle.PressAsync(key);
        else
            await Toggle.UncheckAsync();

        await Expect(Page.GetByText("Notifikace vypnuty.")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        Assert.Equal(3, await Page.EvaluateAsync<int>("pushLog.length"));
        Assert.Equal(0, Subscriptions(id));
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Odmitnute_povoleni_ukaze_ze_jsou_notifikace_zablokovane()
    {
        var id = await OpenProfileAsync(FakePush("denied"));

        await Page.Locator(".mud-switch").ClickAsync();

        await Expect(Page.GetByText("Notifikace jsou zablokované")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        Assert.Equal(["ask in click"], await Page.EvaluateAsync<string[]>("pushLog"));
        Assert.Equal(0, Subscriptions(id));
    }

    /// <summary>The member closed the prompt without a choice, or the push service refused the subscription.</summary>
    [Theory]
    [InlineData("default", "", new[] { "ask in click" })]
    [InlineData("granted", "window.subscribeFails = true;", new[] { "ask in click", "register", "subscribe" })]
    public async Task Nezdarene_zapnuti_prepinac_vrati_a_dalsi_klepnuti_se_zepta_znovu(string answer, string script, string[] calls)
    {
        var id = await OpenProfileAsync(FakePush(answer) + script);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await Page.Locator(".mud-switch").ClickAsync();
            await Page.WaitForFunctionAsync($"pushLog.length === {attempt * calls.Length}", null, new() { Timeout = 5_000 });
            await Expect(Toggle).Not.ToBeCheckedAsync();
            await Expect(Page.GetByText("Notifikace vypnuty", new() { Exact = true })).ToBeVisibleAsync();
        }

        Assert.Equal(Enumerable.Repeat(calls, 3).SelectMany(c => c), await Page.EvaluateAsync<string[]>("pushLog"));
        Assert.Equal(0, Subscriptions(id));
    }

    // --- Guide for the home screen ---

    public enum Shows { Guide, Toggle, Unsupported }

    public static TheoryData<string, string, Shows> Browsers => new()
    {
        { "Safari na iPhonu", IPhone + NoPushApi, Shows.Guide },
        { "Safari na iPadu, který se hlásí jako Mac", IPad + NoPushApi, Shows.Guide },
        { "iPhone z plochy", IPhone + Installed + FakePush("granted"), Shows.Toggle },
        { "iPad z plochy", IPad + Installed + FakePush("granted"), Shows.Toggle },
        { "starý iPhone z plochy", IPhone + Installed + NoPushApi, Shows.Unsupported },
        { "Mac bez upozornění", Mac + NoPushApi, Shows.Unsupported },
        { "běžný prohlížeč", FakePush("granted"), Shows.Toggle },
    };

    [Theory]
    [MemberData(nameof(Browsers))]
    public async Task Profil_ukaze_navod_nebo_prepinac(string browser, string script, Shows expected)
    {
        await OpenProfileAsync(script);

        // Without the push API the switch is there until the page finds out, disabled.
        await Expect(Page.Locator(".mud-switch input:enabled")).ToHaveCountAsync(expected == Shows.Toggle ? 1 : 0);
        await Expect(Page.Locator(".mud-switch")).ToHaveCountAsync(expected == Shows.Toggle ? 1 : 0);
        await Expect(Page.GetByText(Guide)).ToHaveCountAsync(expected == Shows.Guide ? 1 : 0);
        await Expect(Page.GetByText(Unsupported)).ToHaveCountAsync(expected == Shows.Unsupported ? 1 : 0);
        Assert.Empty(RelevantConsoleErrors);

        if (browser == "Safari na iPhonu")
        {
            await Page.Locator(".demi-install-steps").ScrollIntoViewIfNeededAsync();
            await Page.ScreenshotAsync(new() { Path = Path.Combine(Fixture.ArtifactDirectory, "iphone-guide.png") });
        }
    }

    // --- Without the browser bar ---

    [Fact]
    public async Task Z_plochy_neni_nic_pod_vyrezem_ani_pod_spodnim_okrajem()
    {
        await Context.AddInitScriptAsync(IPhone + Installed);
        await LoginAsAdminAsync();
        await SetNotchAsync(InsetTop, 0, InsetBottom, 0);
        await GotoAsync("/Admin/Profile");

        Assert.Contains("viewport-fit=cover", await Page.Locator("meta[name=viewport]").GetAttributeAsync("content"));
        var menu = await BoxAsync(".mud-appbar button");
        Assert.True(menu.Y >= InsetTop, $"Menu je {menu.Y} px od horního okraje.");
        var bar = await BoxAsync(".mud-appbar");
        var content = await BoxAsync(".mud-main-content .mud-card");
        Assert.True(content.Y >= bar.Y + bar.Height, $"Obsah začíná na {content.Y} px, lišta končí na {bar.Y + bar.Height} px.");
        await Page.ScreenshotAsync(new() { Path = Path.Combine(Fixture.ArtifactDirectory, "installed-profile.png") });

        await Page.EvaluateAsync("scrollTo(0, document.documentElement.scrollHeight)");
        var end = await Page.EvaluateAsync<double>(
            "innerHeight - Math.max(...[...document.querySelectorAll('.mud-main-content .mud-card')].map(c => c.getBoundingClientRect().bottom))");
        Assert.True(end >= InsetBottom, $"Poslední karta končí {end} px od spodního okraje.");

        await Page.Locator(".mud-appbar button").First.ClickAsync();
        await Expect(Page.Locator(".mud-drawer--open")).ToBeVisibleAsync();
        var drawer = await BoxAsync(".mud-drawer");
        Assert.Equal(bar.Y + bar.Height, drawer.Y, 1f);
        Assert.Equal(ViewportHeight, drawer.Y + drawer.Height, 1f);

        var (overflow, culprits) = await MeasureOverflowAsync(Page);
        Assert.True(overflow <= 2, string.Join(" | ", culprits));
    }

    [Fact]
    public async Task Z_plochy_ma_lista_s_tlacitky_odstup_od_spodniho_okraje()
    {
        await Context.AddInitScriptAsync(IPhone + Installed);
        await LoginAsAdminAsync();
        await SetNotchAsync(InsetTop, 0, InsetBottom, 0);
        int danceId;
        using (var db = Fixture.App.NewContext())
            danceId = db.Dances.First().Id;
        await GotoAsync($"/Dances/Detail/{danceId}/Notation");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Upravit" }).Or(Page.GetByRole(AriaRole.Button, new() { Name = "Přidat noty" }))
            .First.ClickAsync();

        var bar = Page.Locator(".notation-bar");
        await Expect(bar).ToBeVisibleAsync();

        Assert.Equal($"{8 + InsetBottom}px", await bar.EvaluateAsync<string>("e => getComputedStyle(e).paddingBottom"));
    }

    [Fact]
    public async Task Na_sirku_neni_obsah_pod_vyrezem_po_strane()
    {
        await Context.AddInitScriptAsync(IPhone + Installed);
        await LoginAsAdminAsync();
        await Page.SetViewportSizeAsync(ViewportHeight, ViewportWidth);
        await SetNotchAsync(0, InsetTop, 21, InsetTop);
        await GotoAsync("/Admin/Profile");

        Assert.True((await BoxAsync(".mud-appbar button")).X >= InsetTop - 12); // Edge.Start pulls the button by 12 px
        Assert.True((await BoxAsync(".mud-main-content .mud-card")).X >= InsetTop);
        var (overflow, culprits) = await MeasureOverflowAsync(Page);
        Assert.True(overflow <= 2, string.Join(" | ", culprits));
    }

    /// <summary>Chromium reports the insets even without <c>viewport-fit=cover</c>, so any use of them would show.</summary>
    [Fact]
    public async Task V_prohlizeci_se_nic_neodsazuje()
    {
        await LoginAsAdminAsync();
        await GotoAsync("/Admin/Profile");
        var before = await LayoutAsync();
        await SetNotchAsync(InsetTop, 20, InsetBottom, 20);
        await GotoAsync("/Admin/Profile");

        Assert.Equal(before, await LayoutAsync());
        Assert.Equal("width=device-width, initial-scale=1.0", await Page.Locator("meta[name=viewport]").GetAttributeAsync("content"));

        Task<string> LayoutAsync() => Page.EvaluateAsync<string>("""
            JSON.stringify(['.mud-appbar', '.mud-main-content', '.mud-drawer'].map(s => {
                const style = getComputedStyle(document.querySelector(s));
                return [s, style.padding, style.top, style.height];
            }))
            """);
    }

    [Fact]
    public async Task Na_vnorenych_strankach_je_cesta_zpet()
    {
        await Context.AddInitScriptAsync(IPhone + Installed);
        int eventId, danceId, videoId, memberId;
        using (var db = Fixture.App.NewContext())
        {
            (eventId, danceId, videoId, memberId) =
                (db.Events.First().Id, db.Dances.First().Id, db.VideoLinks.First().Id, db.Members.First().Id);
        }
        await LoginAsAdminAsync();

        foreach (var (page, parent) in new[]
                 {
                     ($"/Events/Detail/{eventId}/Program", $"/Events/Detail/{eventId}"),
                     ($"/Events/Detail/{eventId}", "/Admin/Events"),
                     ($"/Dances/Detail/{danceId}/Notation", $"/Dances/Detail/{danceId}"),
                     ($"/Dances/Detail/{danceId}", "/Admin/Dances"),
                     ($"/Videos/Detail/{videoId}", "/Admin/Videos"),
                     ($"/Members/Detail/{memberId}", "/Admin/Members"),
                     ("/Admin/Announcements/999999", "/Admin/Announcements"),
                     ("/Admin/Costumes/Transfers/999999", "/Admin/Costumes"),
                     ("/Admin/Costumes/Items/nic", "/Admin/Costumes"),
                     ("/Admin/Costumes/Catalog", "/Admin/Costumes"),
                     ("/Admin/Costumes/Holders", "/Admin/Costumes"),
                     ("/Admin/Costumes/Inventory", "/Admin/Costumes"),
                     ("/Admin/Costumes/Handover", "/Admin/Costumes"),
                     ("/Admin/Costumes/Labels", "/Admin/Costumes/Catalog"),
                 })
        {
            await GotoAsync(page);
            await Page.Locator(BackArrow).First.ClickAsync();
            await Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == parent, new() { Timeout = 10_000 });
        }
    }

    /// <summary>The home screen app has its own cookies and starts on a page for members.</summary>
    [Fact]
    public async Task Neprihlaseny_se_z_plochy_dostane_k_prihlaseni()
    {
        await Context.AddInitScriptAsync(IPhone + Installed);
        await SetNotchAsync(InsetTop, 0, InsetBottom, 0);
        await GotoAsync("/Admin/MemberAttendance/");

        var signIn = Page.GetByText("Přihlásit se", new() { Exact = true });
        Assert.True((await signIn.BoundingBoxAsync())!.Y >= InsetTop);
        await signIn.ClickAsync();
        await Expect(Page.Locator("input[name='Password']")).ToBeVisibleAsync();
    }

    // --- Tap on a notification ---

    [Theory]
    [InlineData(true, "/Dances", "/Dances", null)]
    [InlineData(true, "//evil.test/", "/", null)]
    [InlineData(true, "/\\\\evil.test/", "/", null)]
    [InlineData(false, "/Dances", "/Photos", "/Dances")]
    public async Task Klepnuti_na_upozorneni_otevre_stranku_ve_spustene_aplikaci_jinak_v_nove_karte(
        bool installed, string url, string expectedPage, string? expectedNewTab)
    {
        if (installed)
            await Context.AddInitScriptAsync(Installed);
        await GotoAsync("/Photos");
        await Page.EvaluateAsync("async () => { await navigator.serviceWorker.register('/service-worker.js'); await navigator.serviceWorker.ready; }");

        var opened = await TapNotificationAsync(url);

        Assert.Equal(expectedNewTab, opened);
        await Page.WaitForURLAsync(u => new Uri(u).AbsolutePath == expectedPage && u.StartsWith(Fixture.App.BaseUrl));
        Assert.Single(Context.Pages);
    }

    /// <summary>
    /// The page is busy for longer than the service worker waits, so a new window was already requested. Only the iPhone
    /// has a single window and wakes the page up to show it; elsewhere the first window must stay where it is.
    /// </summary>
    [Theory]
    [InlineData(true, "/Dances")]
    [InlineData(false, "/Photos")]
    public async Task Opozdena_odpoved_presune_puvodni_okno_jen_na_iPhonu(bool iPhone, string expectedPage)
    {
        await Context.AddInitScriptAsync(Installed + (iPhone ? IPhone : ""));
        await GotoAsync("/Photos");
        await Page.EvaluateAsync("async () => { await navigator.serviceWorker.register('/service-worker.js'); await navigator.serviceWorker.ready; }");
        await Page.EvaluateAsync("""
            () => {
                navigator.serviceWorker.addEventListener('message', () => sessionStorage.setItem('delivered', '1'));
                setTimeout(() => { const end = Date.now() + 2500; while (Date.now() < end); }, 50);
            }
            """);
        await Task.Delay(200);

        Assert.Equal("/Dances", await TapNotificationAsync("/Dances"));

        await Page.WaitForFunctionAsync("sessionStorage.getItem('delivered')");
        await Task.Delay(500);
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        Assert.Equal(expectedPage, new Uri(Page.Url).AbsolutePath);
    }

    [Fact]
    public async Task Klepnuti_na_upozorneni_bez_otevreneho_webu_otevre_novou_kartu()
    {
        await GotoAsync("/Photos");
        await Page.EvaluateAsync("async () => { await navigator.serviceWorker.register('/service-worker.js'); await navigator.serviceWorker.ready; }");
        await Page.GotoAsync("about:blank");

        Assert.Equal("/Dances", await TapNotificationAsync("/Dances"));
    }

    /// <summary>
    /// Runs the real handler in the real service worker and returns what it asked <c>openWindow</c> for. Only the event
    /// and <c>openWindow</c> are faked, the browser allows both only after a real tap. Playwright for .NET has no access
    /// to service workers, hence the raw protocol.
    /// </summary>
    private async Task<string?> TapNotificationAsync(string url)
    {
        var browser = await Fixture.Browser.NewBrowserCDPSessionAsync();
        var targets = await browser.SendAsync("Target.getTargets");
        var targetId = targets!.Value.GetProperty("targetInfos").EnumerateArray()
            .Single(t => t.GetProperty("type").GetString() == "service_worker"
                         && t.GetProperty("url").GetString()!.StartsWith(Fixture.App.BaseUrl))
            .GetProperty("targetId").GetString()!;
        var attached = await browser.SendAsync("Target.attachToTarget",
            new Dictionary<string, object> { ["targetId"] = targetId, ["flatten"] = false });

        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.Event("Target.receivedMessageFromTarget").OnEvent += (_, e) =>
            answer.TrySetResult(JsonDocument.Parse(e!.Value.GetProperty("message").GetString()!).RootElement);

        var expression = $$"""
            (async () => {
                let opened = null, work;
                clients.openWindow = async u => { opened = u; };
                const event = new Event('notificationclick');
                event.notification = { close() {}, data: { url: '{{url}}' } };
                event.waitUntil = promise => { work = promise; };
                self.dispatchEvent(event);
                await work;
                return opened;
            })()
            """;
        await browser.SendAsync("Target.sendMessageToTarget", new Dictionary<string, object>
        {
            ["sessionId"] = attached!.Value.GetProperty("sessionId").GetString()!,
            ["message"] = JsonSerializer.Serialize(new
            {
                id = 1, method = "Runtime.evaluate",
                @params = new { expression, awaitPromise = true, returnByValue = true },
            }),
        });

        var result = (await answer.Task.WaitAsync(TimeSpan.FromSeconds(10))).GetProperty("result");
        Assert.False(result.TryGetProperty("exceptionDetails", out var error), error.ToString());
        await browser.DetachAsync();
        return result.GetProperty("result").TryGetProperty("value", out var value) ? value.GetString() : null;
    }
}
