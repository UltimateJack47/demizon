using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// Projde všechny stránky administrace jako přihlášený admin a na každé ověří
/// to, co jde ověřit strojově: vykreslila se, nehlásí chybu v konzoli,
/// nepřetéká do strany a nemá klikatelné prvky s nulovou velikostí.
/// </summary>
/// <remarks>
/// Tohle je automatizovaná náhrada za „proklikat administraci po upgradu
/// MudBlazoru“. Nenahradí lidské oko u barev a proporcí — na to se ukládají
/// screenshoty — ale zachytí přesně ty regrese, které po upgradu komponentové
/// knihovny bývají: rozbité breakpointy, komponenta, která se nevykreslí,
/// a JS chyba, kterou v Development nikdo nezaloguje.
/// </remarks>
public class AdminWalkthroughTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    public static TheoryData<string, string> AdminPages => new()
    {
        { "/Admin", "admin-home" },
        { "/Admin/Members", "admin-members" },
        { "/Admin/Events", "admin-events" },
        { "/Admin/Dances", "admin-dances" },
        { "/Admin/Photos", "admin-photos" },
        { "/Admin/Videos", "admin-videos" },
        { "/Admin/MemberAttendance/", "admin-attendance" },
        { "/Admin/AttendanceStats", "admin-attendance-stats" },
        { "/Admin/Rehearsals", "admin-rehearsals" },
        { "/Admin/Announcements", "admin-announcements" },
        { "/Admin/Profile", "admin-profile" },
    };

    [Theory]
    [MemberData(nameof(AdminPages))]
    public async Task Stranka_administrace_se_vykresli_a_nepretece(string route, string name)
    {
        await LoginAsAdminAsync();

        var response = await Page.GotoAsync(route, new PageGotoOptions
        {
            WaitUntil = WaitUntilState.NetworkIdle,
        });
        Assert.NotNull(response);
        Assert.True(response!.Ok, $"{route} vrátila HTTP {response.Status}");

        // Blazor dorenderuje po připojení okruhu, takže samotné NetworkIdle
        // nestačí — čeká se na okruh a konkrétní obsah, ne na časový limit.
        await WaitForCircuitAsync(Page);
        await Page.WaitForSelectorAsync("main, .mud-main-content",
            new PageWaitForSelectorOptions { Timeout = 20_000 });

        var body = await Page.InnerTextAsync("body");
        Assert.False(string.IsNullOrWhiteSpace(body), $"{route} je prázdná");

        var (overflow, culprits) = await MeasureOverflowAsync(Page);
        Assert.True(overflow <= 2,
            $"{route} přetéká vodorovně o {overflow} px. Viníci: {string.Join(" | ", culprits)}");

        var broken = await ZeroSizedInteractiveAsync(Page);
        Assert.Empty(broken);

        Assert.Empty(RelevantConsoleErrors);

        await CaptureAsync($"desktop-{name}");
    }

    [Theory]
    [MemberData(nameof(AdminPages))]
    public async Task Stranka_administrace_nepretece_na_mobilu(string route, string name)
    {
        await using var mobile = await Fixture.NewContextAsync(390, 844);
        var page = await mobile.NewPageAsync();

        await page.GotoAsync("/Login", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await WaitForCircuitAsync(page);
        await page.FillAsync("input[name='Login']", AppHost.AdminLogin);
        await page.FillAsync("input[name='Password']", AppHost.AdminPassword);
        await page.ClickAsync("button[type='submit']");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        await page.GotoAsync(route, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await WaitForCircuitAsync(page);
        await page.WaitForSelectorAsync("main, .mud-main-content",
            new PageWaitForSelectorOptions { Timeout = 20_000 });

        var (overflow, culprits) = await MeasureOverflowAsync(page);
        Assert.True(overflow <= 2,
            $"{route} přetéká na 390 px o {overflow} px. Viníci: {string.Join(" | ", culprits)}");

        await page.ScreenshotAsync(new PageScreenshotOptions
        {
            Path = Path.Combine(Fixture.ArtifactDirectory, $"mobile-{name}.png"),
            FullPage = true,
        });
    }

    /// <summary>
    /// Dialog a snackbar jsou dvě MudBlazor komponenty, které se při upgradu
    /// rozbíjejí nejvíc, protože obě renderují mimo strom stránky (do
    /// providerů na konci body). Když provider chybí, dialog se prostě
    /// neotevře — a build o tom nic neví.
    /// </summary>
    [Fact]
    public async Task Dialog_se_otevre_a_zavre()
    {
        await LoginAsAdminAsync();
        await OpenAsync("/Admin/Members");
        await Page.WaitForSelectorAsync(".mud-table, main", new PageWaitForSelectorOptions { Timeout = 20_000 });

        // Cíleně podle textu. Dřív tu bylo button:has(.mud-icon-root).First,
        // což je přepínač navigačního šuplíku z AdminMainLayout — dialog se
        // nikdy neotevřel, timeout spolkl `catch` a test procházel naprázdno.
        // Chybějící MudDialogProvider, tedy přesně ta regrese, kterou má
        // hlídat, by ho nerozbila.
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Vytvořit" })
            .ClickAsync();

        var dialog = Page.Locator(".mud-dialog").First;
        await dialog.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible,
            Timeout = 10_000,
        });

        // MudBlazor připojuje key interceptor dialogu až po renderu přes JS
        // interop, takže viditelný dialog ještě nemusí Escape slyšet a první
        // stisk se ztratí (v CI i lokálně cca 1 běh z 5). Stisk se proto
        // opakuje, dokud dialog nezmizí; zavřít ho ale pořád musí Escape.
        for (var attempt = 0; attempt < 5 && !await dialog.IsHiddenAsync(); attempt++)
        {
            await Page.Keyboard.PressAsync("Escape");
            for (var poll = 0; poll < 20 && !await dialog.IsHiddenAsync(); poll++)
            {
                await Page.WaitForTimeoutAsync(100);
            }
        }

        await dialog.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Hidden,
            Timeout = 1_000,
        });

        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Providery_MudBlazoru_jsou_na_strance()
    {
        await LoginAsAdminAsync();

        // Bez těchto providerů se dialogy ani snackbary nemají kam vykreslit.
        // Je to jednoduchá kontrola, ale chybí-li, projeví se to jako "klik nic
        // nedělá" na půlce administrace.
        var providers = await Page.EvaluateAsync<int>(
            "() => document.querySelectorAll('.mud-popover-provider, .mud-dialog-provider, .mud-snackbar-provider').length");

        Assert.True(providers > 0, "Na stránce není žádný MudBlazor provider.");
    }

    /// <summary>
    /// V mobilním (stacked) režimu vypisuje MudTable buňky pod sebe a hodnotu
    /// popisuje atributem <c>data-label</c>. Bez něj vidí uživatel jen sloupec
    /// hodnot bez jakéhokoli vodítka, co která je.
    /// </summary>
    /// <remarks>
    /// Nalezeno pohledem na screenshot z E2E sady, ne strukturální kontrolou:
    /// stránka nepřetékala, prvky měly rozměry, konzole mlčela — a přesto byla
    /// tabulka členů na telefonu nečitelná. Žádná z admin tabulek
    /// <c>DataLabel</c> neměla.
    /// </remarks>
    [Theory]
    [MemberData(nameof(TablePages))]
    public async Task Bunky_tabulky_maji_na_mobilu_popisek(string route)
    {
        await using var mobile = await Fixture.NewContextAsync(390, 844);
        var page = await mobile.NewPageAsync();

        await page.GotoAsync("/Login", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await WaitForCircuitAsync(page);
        await page.FillAsync("input[name='Login']", AppHost.AdminLogin);
        await page.FillAsync("input[name='Password']", AppHost.AdminPassword);
        await page.ClickAsync("button[type='submit']");
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        await page.GotoAsync(route, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await WaitForCircuitAsync(page);
        await page.WaitForSelectorAsync("main, .mud-main-content",
            new PageWaitForSelectorOptions { Timeout = 20_000 });

        var cells = await page.Locator("table tbody td").CountAsync();
        if (cells == 0)
            return; // prázdná tabulka — o popiscích nic neříká

        var unlabeled = await page.EvaluateAsync<int>(
            "() => Array.from(document.querySelectorAll('table tbody td'))"
            + ".filter(td => !(td.getAttribute('data-label') || '').trim()).length");

        Assert.Equal(0, unlabeled);
    }

    public static TheoryData<string> TablePages =>
    [
        "/Admin/Members",
        "/Admin/Events",
        "/Admin/Dances",
        "/Admin/Videos",
        "/Admin/Photos",
        "/Admin/AttendanceStats",
    ];

    /// <summary>
    /// Dialogový formulář nesmí jít zavřít s nevyplněnými povinnými polími.
    /// </summary>
    /// <remarks>
    /// Nalezeno ručním proklikáním: <c>ClickedOk</c> zavíral dialog bez jakékoli
    /// validace. <c>Required="true"</c> na poli jen vykreslí hvězdičku a chybu —
    /// zavření neblokuje nic, protože k tomu je potřeba <c>MudForm</c>. U akce
    /// to končilo výjimkou (<c>EventViewModel.ToEntity()</c> dělá
    /// <c>Date.Start!.Value</c>) a uživatel viděl obecné „Něco se pokazilo.“;
    /// u ostatních by se uložily prázdné hodnoty.
    /// <para>
    /// <c>AttendanceForm</c> tu chybí záměrně — bez odpovědi nejde potvrdit vůbec,
    /// to hlídá <see cref="AttendancePermissionTests"/>.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData("/Admin/Events", "Termín je povinný!")]
    [InlineData("/Admin/Dances", "Název je povinný!")]
    [InlineData("/Admin/Videos", "Název je povinný!")]
    [InlineData("/Admin/Members", "Jméno je povinné!")]
    public async Task Formular_nejde_ulozit_s_nevyplnenymi_povinnymi_poli(string route, string expectedError)
    {
        await LoginAsAdminAsync();
        await OpenAsync(route);
        await Page.WaitForSelectorAsync("main, .mud-main-content",
            new PageWaitForSelectorOptions { Timeout = 20_000 });

        // Tlačítko v toolbaru tabulky, ne to v dialogu (obě se jmenují stejně).
        await Page.Locator(".mud-table-toolbar")
            .GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Vytvořit" })
            .ClickAsync();

        var dialog = Page.Locator(".mud-dialog").First;
        await dialog.WaitForAsync(new LocatorWaitForOptions
        {
            State = WaitForSelectorState.Visible,
            Timeout = 10_000,
        });

        await dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Vytvořit" })
            .ClickAsync();

        // Dialog musí zůstat otevřený a pole hlásit chybu.
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog).ToContainTextAsync(expectedError);

        // A hlavně žádné zavádějící „Něco se pokazilo.“
        var body = await Page.InnerTextAsync("body");
        Assert.DoesNotContain("Něco se pokazilo", body);
    }

    private static Task<string[]> ZeroSizedInteractiveAsync(IPage page) =>
        page.EvaluateAsync<string[]>("""
            () => Array.from(document.querySelectorAll('button, a[href], input, select'))
                .filter(el => el.checkVisibility({ checkOpacity: true, checkVisibilityCSS: true }))
                .filter(el => {
                    const rect = el.getBoundingClientRect();
                    return rect.width < 1 || rect.height < 1;
                })
                .map(el => el.tagName + ':' + (el.getAttribute('aria-label') || el.textContent || '').trim().slice(0, 30))
                .slice(0, 10)
            """);
}
