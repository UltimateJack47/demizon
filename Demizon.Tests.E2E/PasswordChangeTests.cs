using CryptoHelper;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// A password changed on the web. The page runs in a Blazor circuit that cannot write a cookie, so only
/// a real browser shows whether the member stays signed in.
/// </summary>
public class PasswordChangeTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    private const string OldPassword = "e2e-stare-heslo";
    private const string NewPassword = "e2e-nové heslo & 1";

    private string SeedMember(UserRole? role = null)
    {
        var login = $"e2e-{Guid.NewGuid():N}"[..16];
        using var db = Fixture.App.NewContext();
        db.Members.Add(new Member
        {
            Name = login, Surname = "Test", Login = login, Email = $"{login}@demizon.test",
            PasswordHash = PasswordHasher.HashPassword(OldPassword), Gender = Gender.Male,
            Roles = role is { } r ? [new MemberRole { Role = r }] : [],
        });
        db.SaveChanges();
        return login;
    }

    private bool PasswordIs(string login, string password)
    {
        using var db = Fixture.App.NewContext();
        return PasswordHasher.VerifyHashedPassword(db.Members.Single(m => m.Login == login).PasswordHash, password);
    }

    private static async Task SignInAsync(IPage page, string login, string password, bool rememberMe = false)
    {
        await page.GotoAsync("/Login", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await page.FillAsync("input[name='Login']", login);
        await page.FillAsync("input[name='Password']", password);
        if (rememberMe)
            await page.CheckAsync("input[name='RememberMe']");
        await page.ClickAsync("button[type='submit']");
        await page.WaitForURLAsync("**/Admin");
    }

    private static async Task ExpectSignedInAsync(IPage page, bool signedIn)
    {
        await page.GotoAsync("/Admin", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        if (signedIn)
            await Expect(page.Locator("body")).ToContainTextAsync("Docházka");
        else
            await Expect(page.Locator("body")).Not.ToContainTextAsync("Docházka");
    }

    private async Task<BrowserContextCookiesResult> AuthCookieAsync() =>
        (await Context.CookiesAsync()).Single(c => c.Name == ".AspNetCore.Cookies");

    private async Task FillNewPasswordOnProfileAsync(string password, bool withConfirmation = true)
    {
        await Page.GotoAsync("/Admin/Profile", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await FillAsync(Page.GetByLabel("Nové heslo (ponech prázdné pro zachování)"), password);
        var confirm = Page.GetByLabel("Nové heslo znovu");
        await Expect(confirm).ToBeEnabledAsync();
        if (withConfirmation)
            await FillAsync(confirm, password);
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Uložit změny" }).ClickAsync();
    }

    /// <summary>MudTextField sends the value to the server on change, which comes with leaving the field.</summary>
    private static async Task FillAsync(ILocator field, string value)
    {
        await field.FillAsync(value);
        await field.BlurAsync();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Zmena_hesla_v_profilu_necha_tenhle_prohlizec_prihlaseny_a_odhlasi_jiny(bool rememberMe)
    {
        var login = SeedMember();
        await SignInAsync(Page, login, OldPassword, rememberMe);
        await using var otherContext = await Fixture.NewContextAsync();
        var other = await otherContext.NewPageAsync();
        await SignInAsync(other, login, OldPassword);

        await FillNewPasswordOnProfileAsync(NewPassword);

        await Page.WaitForURLAsync("**/Admin/Profile?passwordChanged=true");
        await Expect(Page.Locator("body")).ToContainTextAsync("Heslo změněno");
        Assert.True(PasswordIs(login, NewPassword));
        // -1 = a session cookie. The new one lasts as long as the one it replaces.
        Assert.Equal(rememberMe, (await AuthCookieAsync()).Expires > 0);
        await ExpectSignedInAsync(Page, true);
        await ExpectSignedInAsync(other, false);
        Assert.Empty(RelevantConsoleErrors);
    }

    [Fact]
    public async Task Ulozeni_profilu_bez_hesla_nikoho_neodhlasi()
    {
        var login = SeedMember();
        await SignInAsync(Page, login, OldPassword);
        await using var otherContext = await Fixture.NewContextAsync();
        var other = await otherContext.NewPageAsync();
        await SignInAsync(other, login, OldPassword);

        await Page.GotoAsync("/Admin/Profile", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await FillAsync(Page.GetByLabel("Příjmení"), "Upravene");
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Uložit změny" }).ClickAsync();
        await Expect(Page.Locator("body")).ToContainTextAsync("Profil uložen.");

        await ExpectSignedInAsync(Page, true);
        await ExpectSignedInAsync(other, true);
        Assert.True(PasswordIs(login, OldPassword));
    }

    [Fact]
    public async Task Profil_kratke_heslo_odmitne()
    {
        var login = SeedMember();
        await SignInAsync(Page, login, OldPassword);

        await FillNewPasswordOnProfileAsync("1234567");

        await Expect(Page.Locator("body")).ToContainTextAsync("Heslo musí mít alespoň 8 znaků.");
        Assert.True(PasswordIs(login, OldPassword));
    }

    [Fact]
    public async Task Profil_heslo_bez_zopakovani_odmitne()
    {
        var login = SeedMember();
        await SignInAsync(Page, login, OldPassword);

        await FillNewPasswordOnProfileAsync(NewPassword, withConfirmation: false);

        await Expect(Page.Locator("body")).ToContainTextAsync("Hesla se neshodují.");
        Assert.True(PasswordIs(login, OldPassword));
    }

    [Fact]
    public async Task Zmena_vlastniho_hesla_ve_sprave_clenu_odmitne_kratke_a_po_dlouhem_necha_prihlaseneho()
    {
        var login = SeedMember();
        await SignInAsync(Page, login, OldPassword);
        await Page.GotoAsync("/Admin/Members", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
        await Page.Locator("tr", new PageLocatorOptions { HasText = $"{login}@demizon.test" })
            .GetByRole(AriaRole.Button).Last.ClickAsync();
        var dialog = Page.Locator(".mud-dialog").First;
        var password = dialog.GetByLabel("Nové heslo (ponech prázdné pro zachování)");
        var confirm = dialog.GetByLabel("Nové heslo znovu");
        var save = dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = "Upravit" });

        await FillAsync(password, "1234567");
        await Expect(confirm).ToBeEnabledAsync();
        await FillAsync(confirm, "1234567");
        await save.ClickAsync();
        await Expect(dialog).ToContainTextAsync("Heslo musí mít alespoň 8 znaků.");
        Assert.True(PasswordIs(login, OldPassword));

        await FillAsync(password, NewPassword);
        await FillAsync(confirm, NewPassword);
        await save.ClickAsync();
        await Page.WaitForURLAsync("**/Admin/Profile?passwordChanged=true");
        Assert.True(PasswordIs(login, NewPassword));
        await ExpectSignedInAsync(Page, true);
    }
}
