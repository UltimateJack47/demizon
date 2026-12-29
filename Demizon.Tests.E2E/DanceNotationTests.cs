using System.Text;
using System.Text.RegularExpressions;
using CryptoHelper;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// Noty u tanců: karta v detailu, stránka not, transpozice, tisk, úprava s náhledem a práva.
/// Tance i členové patří jednomu testu a po něm se smažou, aplikace je sdílená celou kolekcí.
/// </summary>
public class DanceNotationTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    private const string TwoTunes =
        """
        X:1
        T:Žluťoučký kůň
        M:2/4
        L:1/8
        K:G
        "G"GA Bd|"D"dc A2|"G"GA Bd|"D"A2 "G"G2|
        w:Pří-liš žlu-ťouč-ký kůň ú-pěl ďá-bel-ské ó-dy
        |:"C"ec ec|"G"dB G2|"D"AB cA|"G"G4:|
        w:tan-cuj tan-cuj vy-krú-caj vy-krú-caj, len mi hej

        X:2
        T:Druhá melodie
        M:3/4
        L:1/4
        K:D
        "D"D F A|"A"E G c|"D"d3|
        """;

    private readonly string _name = $"E2E noty {Guid.NewGuid():N}"[..17];

    private ILocator Sheet => Page.Locator(".sheet-music");
    private ILocator Tunes => Page.Locator(".sheet-music > div");
    private ILocator Card => Page.Locator(".dance-notation-card");
    private ILocator Source => Page.GetByLabel("Zápis v ABC notaci");
    private ILocator Messages => Page.Locator(".notation-messages");
    private ILocator Bar => Page.Locator(".notation-bar");
    private ILocator Dialog => Page.Locator(".mud-dialog").Last;

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        using var db = Fixture.App.NewContext();
        db.Dances.RemoveRange(db.Dances.Where(d => d.Name.StartsWith(_name)));
        db.Members.RemoveRange(db.Members.Where(m => m.Surname == _name));
        db.SaveChanges();
    }

    // ------------------------------------------------------------ pomůcky

    private int SeedDance(string? notation, string suffix = "")
    {
        var dance = new Dance { Name = _name + suffix, IsVisible = true, Region = "Horňácko", Notation = notation?.ReplaceLineEndings("\n") };
        using var db = Fixture.App.NewContext();
        db.Dances.Add(dance);
        db.SaveChanges();
        return dance.Id;
    }

    private Dance Stored(int id)
    {
        using var db = Fixture.App.NewContext();
        return db.Dances.Single(d => d.Id == id);
    }

    private Task LoginAsEditorAsync() => LoginAsync(AppHost.ContentManagerLogin, AppHost.ContentManagerPassword);

    private ILocator Button(string name) => Page.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    private Task ClickInDialogAsync(string name) =>
        Dialog.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync();

    private async Task OpenAsync(int id)
    {
        await Page.GotoAsync($"/Dances/Detail/{id}/Notation", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.Locator("h5")).ToContainTextAsync(_name, new() { Timeout = 20_000 });
    }

    private async Task OpenEditorAsync(int id)
    {
        await OpenAsync(id);
        await Button("Upravit").ClickAsync();
        await Expect(Source).ToBeEditableAsync(new() { Timeout = 10_000 });
    }

    private async Task SaveAsync()
    {
        await Button("Uložit noty").ClickAsync();
        await Expect(Page.Locator(".mud-snackbar").Filter(new() { HasText = "Noty byly uloženy." }))
            .ToBeVisibleAsync(new() { Timeout = 10_000 });
        await Expect(Source).ToHaveCountAsync(0);
    }

    private Task ExpectDrawnAsync(int tunes) => Expect(Tunes.Filter(new() { Has = Page.Locator("svg path") }))
        .ToHaveCountAsync(tunes, new() { Timeout = 10_000 });

    /// <summary>Akordy v pořadí, jak jsou nakreslené.</summary>
    private async Task<string> SheetTextAsync() => string.Join(' ', await Sheet.Locator("svg text").AllTextContentsAsync());

    // ------------------------------------------------------------ AC-4 karta v detailu

    [Theory]
    [InlineData(AppHost.MemberLogin, AppHost.MemberPassword, false)]
    [InlineData(AppHost.ContentManagerLogin, AppHost.ContentManagerPassword, true)]
    [InlineData(AppHost.AdminLogin, AppHost.AdminPassword, true)]
    public async Task Karta_not_je_v_detailu_a_bez_not_ji_vidi_jen_kdo_je_smi_pridat(string login, string password, bool edits)
    {
        var requests = new List<string>();
        Page.Request += (_, request) => { lock (requests) requests.Add(request.Url); };
        var with = SeedDance(TwoTunes);
        var without = SeedDance(null, " bez");
        await LoginAsync(login, password);

        await Page.GotoAsync($"/Dances/Detail/{without}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.GetByText("O tanci")).ToBeVisibleAsync(new() { Timeout = 20_000 });
        await Expect(Card).ToHaveCountAsync(edits ? 1 : 0);
        await Expect(Page.GetByText("Přidat noty")).ToHaveCountAsync(edits ? 1 : 0);
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        lock (requests) Assert.DoesNotContain(requests, url => url.Contains("abcjs"));

        await Page.GotoAsync($"/Dances/Detail/{with}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await ExpectDrawnAsync(2);
        await Expect(Card).ToContainTextAsync("Žluťoučký kůň");
        lock (requests) Assert.Contains(requests, url => url.Contains("abcjs"));
        if (edits)
            await CaptureAsync("desktop-dance-detail-notation");

        await Card.GetByText("Otevřít noty").ClickAsync();
        await Page.WaitForURLAsync($"**/Dances/Detail/{with}/Notation");
        await ExpectDrawnAsync(2);
        await Expect(Button("Upravit")).ToHaveCountAsync(edits ? 1 : 0);
        Assert.Empty(RelevantConsoleErrors);
    }

    // ------------------------------------------------------------ AC-5 stránka not

    [Theory]
    [InlineData(1440, "desktop")]
    [InlineData(390, "mobile")]
    public async Task Stranka_ukaze_vsechny_melodie_s_akordy_a_textem_a_nic_nepreteka(int width, string capture)
    {
        var id = SeedDance(TwoTunes);
        await Page.SetViewportSizeAsync(width, 844);
        await LoginAsMemberAsync();
        await OpenAsync(id);
        await ExpectDrawnAsync(2);

        var text = await SheetTextAsync();
        foreach (var expected in new[] { "Žluťoučký kůň", "Druhá melodie", "ťouč", "ďá", "G", "D", "C", "A" })
            Assert.Contains(expected, text);

        var (overflow, culprits) = await MeasureOverflowAsync(Page);
        Assert.True(overflow <= 2, $"Noty přetékají o {overflow} px. Viníci: {string.Join(" | ", culprits)}");
        // Čitelnost: řádek se zalomí, ne zmenší. Bez zalomení by na 390 px bylo měřítko pod 0,5.
        var scales = await Sheet.Locator("svg").EvaluateAllAsync<double[]>(
            "all => all.map(svg => svg.getBoundingClientRect().width / svg.viewBox.baseVal.width)");
        Assert.NotEmpty(scales);
        Assert.All(scales, scale => Assert.InRange(scale, 0.8, 1.3));
        await CaptureAsync($"{capture}-dance-notation");
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Po_zmene_sirky_se_radky_zalomi_znovu()
    {
        await LoginAsMemberAsync();
        await OpenAsync(SeedDance(TwoTunes));
        await ExpectDrawnAsync(2);
        var lines = await Tunes.First.Locator("svg").CountAsync();

        await Page.SetViewportSizeAsync(390, 844);
        await Expect(Tunes.First.Locator("svg")).Not.ToHaveCountAsync(lines);
        await Page.SetViewportSizeAsync(1440, 844);
        await Expect(Tunes.First.Locator("svg")).ToHaveCountAsync(lines);
    }

    [Fact]
    public async Task Tanec_bez_not_a_neexistujici_tanec_to_reknou()
    {
        var id = SeedDance(null);
        await LoginAsMemberAsync();
        await OpenAsync(id);
        await Expect(Page.GetByText("Noty zatím nejsou.")).ToBeVisibleAsync();
        await Expect(Button("Tisknout")).ToHaveCountAsync(0);

        await Page.GotoAsync("/Dances/Detail/987654/Notation", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Expect(Page.GetByText("Tanec neexistuje.")).ToBeVisibleAsync(new() { Timeout = 20_000 });
    }

    // ------------------------------------------------------------ AC-6 transpozice

    [Fact]
    public async Task Transpozice_zmeni_noty_i_akordy_a_neulozi_se()
    {
        // Bez textu a názvu jsou v obrázku jako text jen akordy.
        var id = SeedDance("X:1\nL:1/4\nK:C\n\"C\"C \"G\"G \"Am\"A z|");
        await LoginAsMemberAsync();
        await OpenAsync(id);
        await ExpectDrawnAsync(1);
        Assert.Equal("C G Am", await SheetTextAsync());
        var notes = await Sheet.InnerHTMLAsync();

        await Page.GetByTitle("O půltón výš").ClickAsync();
        await Page.GetByTitle("O půltón výš").ClickAsync();
        await Expect(Page.GetByText("Transpozice +2")).ToBeVisibleAsync();
        await Expect(Sheet.Locator("svg text").First).ToHaveTextAsync("D");
        Assert.Equal("D A Bm", await SheetTextAsync());
        var shifted = await Sheet.InnerHTMLAsync();
        Assert.NotEqual(PathsOf(notes), PathsOf(shifted));

        for (var i = 0; i < 14; i++)
            await Page.GetByTitle("O půltón níž").ClickAsync();
        await Expect(Page.GetByText("Transpozice −12")).ToBeVisibleAsync();
        await Expect(Page.GetByTitle("O půltón níž")).ToBeDisabledAsync();
        await Expect(Sheet.Locator("svg text").First).ToHaveTextAsync("C");
        for (var i = 0; i < 24; i++)
            await Page.GetByTitle("O půltón výš").ClickAsync();
        await Expect(Page.GetByText("Transpozice +12")).ToBeVisibleAsync();
        await Expect(Page.GetByTitle("O půltón výš")).ToBeDisabledAsync();

        Assert.Contains("\"C\"C \"G\"G", Stored(id).Notation);
        await OpenAsync(id);
        await Expect(Page.GetByText("Původní tónina")).ToBeVisibleAsync();
        Assert.Empty(RelevantConsoleErrors);
    }

    private static string PathsOf(string html) => string.Join('|', Regex.Matches(html, @"<path[^>]*\bd=""([^""]+)""").Select(m => m.Groups[1].Value));

    // ------------------------------------------------------------ AC-7 tisk

    [Theory]
    [InlineData(1440, "dance-notation")]
    [InlineData(390, "dance-notation-from-phone")]
    public async Task Tisk_je_na_A4_na_vysku_jen_s_nazvem_a_notami(int width, string capture)
    {
        await Page.SetViewportSizeAsync(width, 844);
        await LoginAsEditorAsync();
        await OpenAsync(SeedDance(TwoTunes));
        await ExpectDrawnAsync(2);
        await Page.EvaluateAsync("() => { window.print = () => window.printed = true; }");
        await Button("Tisknout").ClickAsync();
        await Page.WaitForFunctionAsync("() => window.printed === true");
        await Page.EvaluateAsync("""
            () => window.addEventListener('beforeprint', () => window.printedLines =
                document.querySelectorAll('.sheet-music > div:first-child svg').length)
            """);

        var pdf = await PdfAsync(capture);
        Assert.Equal(1, CountPages(pdf));
        var box = Regex.Match(pdf, @"/MediaBox \[0 0 ([\d.]+) ([\d.]+)\]");
        Assert.InRange(double.Parse(box.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), 594, 597);
        Assert.InRange(double.Parse(box.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture), 841, 843);
        // Název a dva řádky tak, jak je autor zapsal, i když je na telefonu obrazovka zalomila jinak.
        Assert.Equal(3, await Page.EvaluateAsync<int>("() => window.printedLines"));

        await Page.EmulateMediaAsync(new() { Media = Media.Print });
        await Expect(Page.Locator("h5")).ToBeVisibleAsync();
        await Expect(Tunes).ToHaveCountAsync(2);
        var controls = await Page.EvaluateAsync<string[]>("""
            () => Array.from(document.querySelectorAll('button, a, .mud-appbar, .mud-drawer, .mud-snackbar'))
                .filter(el => el.checkVisibility({ checkVisibilityCSS: true }))
                .map(el => `${el.tagName} ${el.className} ${el.textContent}`)
            """);
        Assert.Empty(controls);
    }

    [Fact]
    public async Task Notovy_radek_se_pri_tisku_nerozdeli()
    {
        // Každý řádek zabere víc než půl stránky. Kdyby se směly dělit, vešly by se čtyři na tři stránky.
        var verses = string.Concat(Enumerable.Range(1, 30).Select(i => $"w:sloka {i} text not\n"));
        await LoginAsMemberAsync();
        await OpenAsync(SeedDance("X:1\nL:1/4\nK:C\n" + string.Concat(Enumerable.Repeat("CDEF|\n" + verses, 4))));
        await ExpectDrawnAsync(1);

        var heights = await Sheet.Locator("svg").EvaluateAllAsync<double[]>(
            "all => all.map(svg => svg.getBoundingClientRect().height * 680 / svg.getBoundingClientRect().width).filter(h => h > 100)");
        Assert.Equal(4, heights.Length);
        // Stránka má 267 mm, tedy 1009 px.
        Assert.All(heights, height => Assert.InRange(height, 520, 740));

        Assert.Equal(4, CountPages(await PdfAsync("dance-notation-tall")));
    }

    /// <summary>PDF zůstane mezi artefakty k prohlédnutí. Slovníky stránek v něm Chromium nekomprimuje.</summary>
    private async Task<string> PdfAsync(string name) =>
        Encoding.Latin1.GetString(await Page.PdfAsync(new()
        {
            Path = Path.Combine(Fixture.ArtifactDirectory, $"{name}.pdf"),
            PreferCSSPageSize = true,
        }));

    private static int CountPages(string pdf) => Regex.Count(pdf, @"/Type /Page\b");

    // ------------------------------------------------------------ AC-8 úprava

    [Theory]
    [InlineData(1440, "desktop")]
    [InlineData(390, "mobile")]
    public async Task Nahled_se_prekresluje_pri_psani_a_ulozit_jde_i_s_chybou(int width, string capture)
    {
        var id = SeedDance(null);
        await Page.SetViewportSizeAsync(width, 844);
        await LoginAsEditorAsync();
        await OpenEditorAsync(id);
        await Page.GetByText("Jak noty zapsat").ClickAsync();
        await Expect(Page.Locator(".notation-help pre")).ToContainTextAsync("K:G");
        await Page.GetByText("Jak noty zapsat").ClickAsync();

        await Source.PressSequentiallyAsync("X:1\nT:Psaná\nK:G\n", new() { Delay = 5 });
        await Source.PressSequentiallyAsync("\"G\"GABc|", new() { Delay = 40 });
        await Expect(Sheet).ToContainTextAsync("Psaná");
        await Expect(Sheet.Locator("svg text").Filter(new() { HasTextRegex = new Regex("^G$") })).ToHaveCountAsync(1);
        await Expect(Source).ToHaveValueAsync("X:1\nT:Psaná\nK:G\n\"G\"GABc|");
        await Expect(Messages).ToHaveTextAsync("");

        // Chyba v druhé melodii, řádek se počítá v celém poli.
        const string broken = "X:1\nT:Psaná\nK:G\n\"G\"GABc|\n\nX:2\nK:C\nCDEF $ GABc|";
        await Source.FillAsync(broken);
        await Expect(Messages).ToContainTextAsync("Řádek 8, znak 6:");
        await Expect(Messages).Not.ToContainTextAsync("<");
        await ExpectDrawnAsync(2);
        var (overflow, culprits) = await MeasureOverflowAsync(Page);
        Assert.True(overflow <= 2, $"Editor přetéká o {overflow} px. Viníci: {string.Join(" | ", culprits)}");
        await CaptureAsync($"{capture}-dance-notation-edit");

        await SaveAsync();
        await ExpectDrawnAsync(2);
        var dance = Stored(id);
        Assert.Equal(broken, dance.Notation);
        Assert.Equal((_name, "Horňácko", true), (dance.Name, dance.Region, dance.IsVisible));
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Starsi_vykresleni_neprepise_novejsi()
    {
        // Knihovna dojde až po druhé úpravě, do té doby čekají obě vykreslení.
        var release = new TaskCompletionSource();
        await Page.RouteAsync("**/abcjs-basic-min.js*", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });
        await LoginAsEditorAsync();
        await OpenEditorAsync(SeedDance(null));
        await Source.FillAsync("X:1\nT:Starší\nK:G\nG|");
        await Page.WaitForTimeoutAsync(500);
        await Source.FillAsync("X:1\nT:Novější\nK:G\nA|");
        await Page.WaitForTimeoutAsync(500);
        release.SetResult();

        await Expect(Sheet).ToContainTextAsync("Novější");
        await Page.WaitForTimeoutAsync(300);
        await Expect(Sheet).Not.ToContainTextAsync("Starší");
        await ExpectDrawnAsync(1);
    }

    [Fact]
    public async Task Nejdelsi_cesky_zapis_projde_a_delsi_zustane_v_poli_s_hlaskou()
    {
        var id = SeedDance(null);
        await LoginAsEditorAsync();
        await OpenEditorAsync(id);
        // Skoro 40 kB v UTF-8, výchozí limit jedné zprávy SignalR je 32 kB.
        const string head = "X:1\nK:C\nCDEF|\n%";
        var longest = head + new string('ř', 20_000 - head.Length);

        await Source.FillAsync(longest + "ž");
        await Button("Uložit noty").ClickAsync();
        await Expect(Bar).ToContainTextAsync("nejvýš 20000 znaků", new() { Timeout = 10_000 });
        await Expect(Source).ToHaveValueAsync(longest + "ž");
        Assert.Null(Stored(id).Notation);

        // I text, který by nevešel ani do nejvyššího počtu bajtů.
        await Source.FillAsync(new string('ř', 40_000));
        await Button("Uložit noty").ClickAsync();
        await Expect(Bar.GetByText("Noty mohou mít nejvýš 20000 znaků.", new() { Exact = true })).ToBeVisibleAsync();
        Assert.Null(Stored(id).Notation);

        await Source.FillAsync(longest);
        await SaveAsync();
        Assert.Equal(longest, Stored(id).Notation);

        await Button("Upravit").ClickAsync();
        await Expect(Source).ToHaveValueAsync(longest);
        await Source.FillAsync("");
        await SaveAsync();
        Assert.Null(Stored(id).Notation);
        await Expect(Page.GetByText("Noty zatím nejsou.")).ToBeVisibleAsync();
        Assert.Empty(RelevantConsoleErrors);
    }

    /// <summary>AC-3 na webu: stejný okruh uloží noty i formulář a ani jedno druhé nepřepíše.</summary>
    [Fact]
    public async Task Formular_tance_noty_nesmaze()
    {
        var id = SeedDance(TwoTunes);
        await LoginAsEditorAsync();
        await Page.GotoAsync($"/Dances/Detail/{id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await ExpectDrawnAsync(2);
        var changed = TwoTunes.ReplaceLineEndings("\n").Replace("Druhá melodie", "Změněná melodie");
        using (var db = Fixture.App.NewContext())
        {
            db.Dances.Single(d => d.Id == id).Notation = changed;
            db.SaveChanges();
        }

        await Page.GetByTitle("Upravit tanec").ClickAsync();
        await Dialog.GetByLabel("Region").FillAsync("Dolňácko");
        await ClickInDialogAsync("Uložit");

        await Expect(Card).ToContainTextAsync("Změněná melodie", new() { Timeout = 10_000 });
        var dance = Stored(id);
        Assert.Equal((changed, "Dolňácko"), (dance.Notation, dance.Region));
    }

    // ------------------------------------------------------------ AC-9 práva a odchod

    [Fact]
    public async Task Odebrana_role_plati_hned_i_na_otevrene_strance()
    {
        const string password = "e2e-docasny-spravce-1";
        var login = $"e2e-{Guid.NewGuid():N}"[..16];
        using (var db = Fixture.App.NewContext())
        {
            db.Members.Add(new Member
            {
                Name = "Správce", Surname = _name, Login = login, Email = $"{login}@demizon.test",
                PasswordHash = PasswordHasher.HashPassword(password), Gender = Gender.Male,
                Roles = [new MemberRole { Role = UserRole.ContentManager }],
            });
            db.SaveChanges();
        }

        var id = SeedDance("X:1\nK:G\nGABc|");
        await LoginAsync(login, password);
        await OpenEditorAsync(id);
        await Source.FillAsync("X:1\nK:G\nBez práva");
        using (var db = Fixture.App.NewContext())
        {
            db.MemberRoles.RemoveRange(db.MemberRoles.Where(r => r.Member.Login == login));
            db.SaveChanges();
        }

        await Button("Uložit noty").ClickAsync();

        await Expect(Bar).ToContainTextAsync("nemáš oprávnění", new() { Timeout = 10_000 });
        await Expect(Source).ToHaveValueAsync("X:1\nK:G\nBez práva");
        Assert.Equal("X:1\nK:G\nGABc|", Stored(id).Notation);
    }

    [Fact]
    public async Task Neulozene_zmeny_hlida_odchod_i_zavreni_zalozky()
    {
        var id = SeedDance("X:1\nK:G\nGABc|");
        await LoginAsEditorAsync();
        await OpenEditorAsync(id);
        await Source.FillAsync("X:1\nK:G\nRozepsáno");

        await Page.GetByTitle("Zpět na tanec").ClickAsync();
        await Expect(Dialog).ToContainTextAsync("Zahodit neuložené změny?");
        await ClickInDialogAsync("Zpět k úpravám");
        await Expect(Source).ToHaveValueAsync("X:1\nK:G\nRozepsáno");
        await Button("Zrušit úpravy").ClickAsync();
        await ClickInDialogAsync("Zpět k úpravám");
        await Expect(Source).ToHaveValueAsync("X:1\nK:G\nRozepsáno");

        var asked = new TaskCompletionSource<string>();
        void Dismiss(object? _, IDialog dialog)
        {
            asked.TrySetResult(dialog.Type);
            _ = dialog.DismissAsync();
        }

        Page.Dialog += Dismiss;
        await Page.CloseAsync(new() { RunBeforeUnload = true });
        Assert.Equal("beforeunload", await asked.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        Page.Dialog -= Dismiss;

        // Vrácení na uložený text už změna není.
        await Source.FillAsync("X:1\nK:G\nGABc|");
        await Page.GetByTitle("Zpět na tanec").ClickAsync();
        await Page.WaitForURLAsync($"**/Dances/Detail/{id}");
        Assert.Equal("X:1\nK:G\nGABc|", Stored(id).Notation);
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
        await LoginAsEditorAsync();
        await OpenEditorAsync(SeedDance(null));
        await Source.FillAsync("X:1");

        await Page.GetByTitle("Odhlásit").ClickAsync();
        await ClickInDialogAsync("Zahodit");

        await Page.WaitForURLAsync($"{Fixture.App.BaseUrl}/");
        Assert.Empty(dialogs);
    }

    [Fact]
    public async Task Neprihlaseny_stranku_not_neuvidi()
    {
        var id = SeedDance(TwoTunes);
        var response = await Page.GotoAsync($"/Dances/Detail/{id}/Notation", new() { WaitUntil = WaitUntilState.NetworkIdle });
        Assert.DoesNotContain("Druhá melodie", await response!.TextAsync());
        await Page.WaitForFunctionAsync("() => window.Blazor !== undefined");
        Assert.DoesNotContain("Druhá melodie", await Page.ContentAsync());
    }

    // ------------------------------------------------------------ AC-10 HTML a cizí servery

    [Fact]
    public async Task HTML_v_zapisu_se_neprovede_a_kresleni_nevola_cizi_server()
    {
        const string html = "<img src=https://evil.example/x onerror=\"window.pwned=1\"><script>window.pwned=2</script>";
        var notation = $"%%titlefont url(https://evil.example/font) 20\nX:1\nT:{html}\nC:{html}\nK:G\n"
                       + $"\"{html.Replace("\"", "'")}\"GAB {html} [ce |\nw:{html}\n%%text {html}\nW:{html}\nN:{html}\n";
        var hosts = new HashSet<string>();
        Page.Request += (_, request) => { lock (hosts) hosts.Add(new Uri(request.Url).Host); };
        var id = SeedDance(notation);
        await LoginAsEditorAsync();
        // Písma a styly rozvržení se z cizích serverů berou na každé stránce, noty k nim nesmí přidat další.
        await OpenAsync(SeedDance(null, " bez"));
        string[] layoutHosts;
        lock (hosts) layoutHosts = [.. hosts];

        await OpenEditorAsync(id);
        await ExpectDrawnAsync(1);
        await Expect(Messages).ToContainTextAsync("Řádek");
        await Expect(Messages).ToContainTextAsync("img");
        await AssertCleanAsync();

        await Button("Zrušit úpravy").ClickAsync();
        await ExpectDrawnAsync(1);
        await AssertCleanAsync();
        await Page.GotoAsync($"/Dances/Detail/{id}", new() { WaitUntil = WaitUntilState.NetworkIdle });
        await ExpectDrawnAsync(1);
        await AssertCleanAsync();

        async Task AssertCleanAsync()
        {
            await Page.WaitForTimeoutAsync(300);
            Assert.Null(await Page.EvaluateAsync<int?>("() => window.pwned ?? null"));
            Assert.Equal(0, await Page.Locator(".sheet-music :is(img, script, a), .notation-messages :is(img, script, span)").CountAsync());
            lock (hosts) Assert.Empty(hosts.Except(layoutHosts));
        }
    }
}
