using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// The way from a page for members through signing in and back, in a browser of a phone size. The rules for the return
/// address are in <c>SignInReturnUrlTests</c>.
/// </summary>
public class SignInReturnTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    protected override int ViewportWidth => 393;
    protected override int ViewportHeight => 852;

    private ILocator SignIn => Page.GetByText("Přihlásit se", new() { Exact = true });

    private Task GotoAsync(string url) =>
        Page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });

    private async Task SubmitAsync(string login, string password)
    {
        await Page.FillAsync("input[name='Login']", login);
        await Page.FillAsync("input[name='Password']", password);
        await Page.ClickAsync("button[type='submit']");
    }

    [Theory]
    [InlineData("/Admin/MemberAttendance/")]
    [InlineData("/Events/Detail/{0}/Program?a=1&b=x%2Fy")]
    public async Task Po_prihlaseni_i_na_druhy_pokus_se_clen_vrati_na_puvodni_stranku(string template)
    {
        int eventId;
        using (var db = Fixture.App.NewContext())
            eventId = db.Events.First().Id;
        var target = string.Format(template, eventId);

        await GotoAsync(target);
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Stránka je jen pro přihlášené členy" })).ToBeVisibleAsync();
        await Page.ScreenshotAsync(new() { Path = Path.Combine(Fixture.ArtifactDirectory, "signed-out.png") });
        await SignIn.ClickAsync();
        await Page.WaitForURLAsync("**/Login?returnUrl=*");
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        await SubmitAsync(AppHost.MemberLogin, "spatne-heslo");
        await Page.WaitForURLAsync("**/Login/true?returnUrl=*");
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        await SubmitAsync(AppHost.MemberLogin, AppHost.MemberPassword);
        await Page.WaitForURLAsync(Fixture.App.BaseUrl + target);
        await Expect(Page.Locator("a[title='Odhlásit']")).ToBeVisibleAsync();
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Prihlaseni_ikonou_v_liste_vede_do_administrace()
    {
        await GotoAsync("/Admin/Events");
        await Page.Locator("a[title='Přihlásit']").ClickAsync();
        await Expect(Page.Locator("input[name='Password']")).ToBeVisibleAsync();
        await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);

        await SubmitAsync(AppHost.MemberLogin, AppHost.MemberPassword);

        await Page.WaitForURLAsync($"{Fixture.App.BaseUrl}/Admin");
    }

    [Fact]
    public async Task Clen_bez_role_vidi_ze_nema_opravneni()
    {
        await LoginAsMemberAsync();
        await GotoAsync("/Admin/Photos");

        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Na tuhle stránku nemáš oprávnění" })).ToBeVisibleAsync();
        await Expect(SignIn).ToHaveCountAsync(0);
        await Page.ScreenshotAsync(new() { Path = Path.Combine(Fixture.ArtifactDirectory, "no-permission.png") });
    }
}
