using System.Globalization;
using System.Text.RegularExpressions;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// Stránka, kterou si mobilní appka nese v assetech a kreslí v ní noty (demizon_flutter/assets/sheet_music).
/// Otevírá se z disku stejně jako v telefonu, obrazovku kolem ní testuje Flutter.
/// </summary>
public class AppSheetMusicTests(E2EFixture fixture) : E2ETestBase(fixture)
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

    private readonly string _name = $"E2E appka {Guid.NewGuid():N}"[..18];
    private readonly List<string> _requests = [];
    private readonly List<string> _errors = [];
    private IBrowserContext _phone = null!;
    private IPage _app = null!;

    private ILocator Tunes => _app.Locator("#sheet > div");
    private ILocator FirstTuneLines => Tunes.First.Locator("svg");

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _phone = await Fixture.Browser.NewContextAsync(new()
        {
            ViewportSize = new() { Width = 390, Height = 844 },
            IsMobile = true,
            HasTouch = true,
        });
        _app = await _phone.NewPageAsync();
        _app.Request += (_, request) => { lock (_requests) _requests.Add(request.Url); };
        _app.PageError += (_, error) => { lock (_errors) _errors.Add(error); };
        await _app.GotoAsync(new Uri(PagePath()).AbsoluteUri);
    }

    public override async Task DisposeAsync()
    {
        await _phone.CloseAsync();
        await base.DisposeAsync();
        using var db = Fixture.App.NewContext();
        db.Dances.RemoveRange(db.Dances.Where(d => d.Name == _name));
        db.SaveChanges();
    }

    private static string PagePath()
    {
        var repoRoot = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Parent!.Parent!.Parent!.FullName;
        return Path.Combine(repoRoot, "demizon_flutter", "assets", "sheet_music", "index.html");
    }

    /// <summary>Stejné volání jako z appky, vrací, jestli se něco nakreslilo.</summary>
    private Task<bool> ShowAsync(string text, int transpose = 0) => _app.EvaluateAsync<bool>(
        "([text, transpose]) => showNotation(text, transpose)", new object[] { text.ReplaceLineEndings("\n"), transpose });

    private async Task<string> TextAsync() => string.Join(' ', await _app.Locator("#sheet svg text").AllTextContentsAsync());

    private static Task<string[]> LinesOf(ILocator sheet) => sheet.Locator("svg").EvaluateAllAsync<string[]>("""
        all => all.map(svg => [svg.getAttribute('viewBox'), ...Array.from(svg.querySelectorAll('path, text'),
            e => e.getAttribute('d') ?? `${e.getAttribute('x')} ${e.getAttribute('y')} ${e.textContent}`)].join('|'))
        """);

    private Task CaptureAppAsync(string name) => _app.ScreenshotAsync(new()
    {
        Path = Path.Combine(Fixture.ArtifactDirectory, $"{name}.png"),
        FullPage = true,
    });

    // ------------------------------------------------------------ M2 kreslení a šířka

    [Theory]
    [InlineData(320, "app-notation-320")]
    [InlineData(390, "app-notation-390")]
    public async Task Na_telefonu_se_nakresli_vsechny_melodie_a_radky_se_zalomi(int width, string capture)
    {
        await _app.SetViewportSizeAsync(width, 844);
        Assert.True(await ShowAsync(TwoTunes));

        await Expect(Tunes.Filter(new() { Has = _app.Locator("svg path") })).ToHaveCountAsync(2);
        var text = await TextAsync();
        foreach (var expected in new[] { "Žluťoučký kůň", "Druhá melodie", "ťouč", "ďá", "G", "D", "C", "A" })
            Assert.Contains(expected, text);
        var (overflow, culprits) = await MeasureOverflowAsync(_app);
        Assert.True(overflow <= 2, $"Noty přetékají o {overflow} px. Viníci: {string.Join(" | ", culprits)}");
        // Řádek se zalomí, ne zmenší. Bez zalomení by měřítko bylo pod 0,55.
        var scales = await _app.Locator("#sheet svg").EvaluateAllAsync<double[]>(
            "all => all.map(svg => svg.getBoundingClientRect().width / svg.viewBox.baseVal.width)");
        Assert.All(scales, scale => Assert.InRange(scale, 0.8, 1.3));
        await CaptureAppAsync(capture);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Po_otoceni_se_noty_prekresli_a_transpozice_zustane()
    {
        await ShowAsync(TwoTunes, 2);
        var lines = await FirstTuneLines.CountAsync();
        var text = await TextAsync();

        await _app.SetViewportSizeAsync(844, 390);
        // Název a dva řádky tak, jak je autor zapsal.
        await Expect(FirstTuneLines).ToHaveCountAsync(3);
        Assert.StartsWith("Žluťoučký kůň Pří- A liš", await TextAsync());
        await CaptureAppAsync("app-notation-landscape");

        await _app.SetViewportSizeAsync(390, 844);
        await Expect(FirstTuneLines).ToHaveCountAsync(lines);
        Assert.Equal(text, await TextAsync());
    }

    [Fact]
    public async Task Noty_jdou_priblizit_prsty()
    {
        await ShowAsync(TwoTunes);
        var lines = await FirstTuneLines.CountAsync();
        var cdp = await _phone.NewCDPSessionAsync(_app);

        await cdp.SendAsync("Input.synthesizePinchGesture", new() { ["x"] = 200, ["y"] = 200, ["scaleFactor"] = 2.0 });

        Assert.InRange(await _app.EvaluateAsync<double>("() => window.visualViewport.scale"), 1.5, 2.5);
        await Expect(FirstTuneLines).ToHaveCountAsync(lines);
    }

    /// <summary>Volby kreslení má appka opsané z webu, tohle hlídá, že se nerozejdou.</summary>
    [Theory]
    [InlineData(390)]
    [InlineData(1440)]
    public async Task Noty_vypadaji_stejne_jako_na_webu(int webWidth)
    {
        // Krátké takty: jen u nich o zalomení rozhoduje počet taktů na řádek, ne šířka.
        var notation = TwoTunes.ReplaceLineEndings("\n") + "\n\nX:3\nM:1/4\nL:1/4\nK:C\nC|D|E|F|G|A|B|c|d|e|f|g|";
        var dance = new Dance { Name = _name, IsVisible = true, Notation = notation };
        using (var db = Fixture.App.NewContext())
        {
            db.Dances.Add(dance);
            db.SaveChanges();
        }

        await Page.SetViewportSizeAsync(webWidth, 844);
        await LoginAsMemberAsync();
        await Page.GotoAsync($"/Dances/Detail/{dance.Id}/Notation", new() { WaitUntil = WaitUntilState.NetworkIdle });
        var web = Page.Locator(".sheet-music");
        await Expect(web.Locator("svg path").First).ToBeVisibleAsync(new() { Timeout = 20_000 });
        var width = await web.EvaluateAsync<int>("sheet => sheet.clientWidth");
        await _app.SetViewportSizeAsync(width + 16, 844);
        await ShowAsync(notation);
        Assert.Equal(width, await _app.EvaluateAsync<int>("() => document.getElementById('sheet').clientWidth"));

        var expected = string.Join('\n', await LinesOf(web));
        var actual = string.Join('\n', await LinesOf(_app.Locator("#sheet")));
        const string number = @"-?\d+(\.\d+)?(e-?\d+)?";
        Assert.Equal(Regex.Replace(expected, number, "#"), Regex.Replace(actual, number, "#"));
        // Šířku textu měří prohlížeč na každé stránce o zlomek pixelu jinak.
        foreach (var (e, a) in Regex.Matches(expected, number).Zip(Regex.Matches(actual, number)))
            Assert.Equal(double.Parse(e.Value, CultureInfo.InvariantCulture), double.Parse(a.Value, CultureInfo.InvariantCulture), 1.0);
    }

    // ------------------------------------------------------------ M3 transpozice

    [Fact]
    public async Task Transpozice_zmeni_noty_i_akordy()
    {
        const string text = "X:1\nL:1/4\nK:C\n\"C\"C \"G\"G \"Am\"A z|";
        await ShowAsync(text);
        Assert.Equal("C G Am", await TextAsync());
        var original = await LinesOf(_app.Locator("#sheet"));

        await ShowAsync(text, 2);
        Assert.Equal("D A Bm", await TextAsync());
        Assert.NotEqual(original, await LinesOf(_app.Locator("#sheet")));

        foreach (var octave in new[] { -12, 12 })
        {
            await ShowAsync(text, octave);
            Assert.Equal("C G Am", await TextAsync());
            Assert.NotEqual(original, await LinesOf(_app.Locator("#sheet")));
        }

        await ShowAsync(text);
        Assert.Equal(original, await LinesOf(_app.Locator("#sheet")));
    }

    [Fact]
    public async Task Pri_transpozici_zustane_stranka_kde_byla()
    {
        var text = "X:1\nL:1/4\nK:C\n" + string.Concat(Enumerable.Repeat("CDEF|GABc|\n", 30));
        await ShowAsync(text);
        await _app.EvaluateAsync("() => window.scrollTo(0, 400)");

        await ShowAsync(text, 1);

        Assert.Equal(400, await _app.EvaluateAsync<int>("() => Math.round(window.scrollY)"));
    }

    // ------------------------------------------------------------ M4 text není HTML

    [Fact]
    public async Task HTML_v_zapisu_se_neprovede_a_nic_se_nestahuje()
    {
        const string html = "</script><img src=https://evil.example/x onerror=\"window.pwned=1\"><script>window.pwned=2</script>";
        var notation = $"%%titlefont url(https://evil.example/font) 20\nX:1\nT:{html}\nC:{html}\nK:G\n"
                       + $"\"{html.Replace("\"", "'")}\"GAB {html} [ce |\nw:{html}\n%%text {html}\nW:{html}\nN:{html}\n";

        Assert.True(await ShowAsync(notation));
        await _app.WaitForTimeoutAsync(300);

        Assert.Contains(html, await TextAsync());
        Assert.Null(await _app.EvaluateAsync<int?>("() => window.pwned ?? null"));
        Assert.Equal(0, await _app.Locator("#sheet :is(img, script, a, iframe)").CountAsync());
        lock (_requests) Assert.All(_requests, url => Assert.StartsWith("file:", url));
    }

    /// <summary>Druhá pojistka: i kdyby abcjs text do stránky jako HTML vložila, zásady stránky ho nespustí.</summary>
    [Fact]
    public async Task Vlozeny_skript_ani_cizi_obrazek_stranka_nepusti()
    {
        var blocked = new List<string>();
        _app.RequestFailed += (_, request) => { lock (blocked) blocked.Add($"{request.Url} {request.Failure}"); };
        await _app.EvaluateAsync("""
            () => {
                document.getElementById('sheet').innerHTML =
                    '<img src="x" onerror="window.pwned=1"><img src="https://evil.example/x">';
                const script = document.createElement('script');
                script.textContent = 'window.pwned=2';
                document.body.append(script);
            }
            """);
        await _app.WaitForTimeoutAsync(300);

        Assert.Null(await _app.EvaluateAsync<int?>("() => window.pwned ?? null"));
        lock (blocked) Assert.Contains("https://evil.example/x csp", blocked);
    }

    // ------------------------------------------------------------ M5 nenakreslené noty

    [Theory]
    [InlineData("X:1")]
    [InlineData("X:1\nT:Jen název\nK:C")]
    [InlineData("%%\u2028\u2029")]
    public async Task Zapis_bez_not_se_ohlasi_a_dalsi_se_nakresli(string text)
    {
        Assert.False(await ShowAsync(text));
        Assert.True(await ShowAsync(TwoTunes));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Melodie_ktera_spadne_nevezme_ostatni()
    {
        await _app.EvaluateAsync("""
            () => {
                const render = ABCJS.renderAbc;
                ABCJS.renderAbc = (paper, text, options) => {
                    if (options.startingTune === window.broken || window.broken === 'all') throw new Error('broken');
                    return render(paper, text, options);
                };
                window.broken = 1;
            }
            """);

        Assert.True(await ShowAsync(TwoTunes));
        await Expect(Tunes.Nth(1)).ToHaveTextAsync("Melodii 2 se nepodařilo nakreslit.");
        await Expect(FirstTuneLines).Not.ToHaveCountAsync(0);

        await _app.EvaluateAsync("() => { window.broken = 'all'; }");
        Assert.False(await ShowAsync(TwoTunes));
    }
}
