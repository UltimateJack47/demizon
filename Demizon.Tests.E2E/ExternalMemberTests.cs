using CryptoHelper;
using Demizon.Dal.Entities;
using Demizon.Tests.E2E.Infrastructure;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Demizon.Tests.E2E;

/// <summary>
/// An external member never signs in, so the form makes up the login and password and hides both fields.
/// </summary>
public class ExternalMemberTests(E2EFixture fixture) : E2ETestBase(fixture)
{
    private ILocator Dialog => Page.Locator(".mud-dialog").First;

    private async Task OpenMembersAsync()
    {
        await LoginAsAdminAsync();
        await Page.GotoAsync("/Admin/Members", new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle });
    }

    private async Task MarkExternalAndSubmitAsync(string button)
    {
        await Dialog.GetByText("Externista (zastupující člen)").ClickAsync();
        await Expect(Dialog.GetByLabel("E-mail")).ToHaveCountAsync(0);
        await Dialog.GetByRole(AriaRole.Button, new LocatorGetByRoleOptions { Name = button }).ClickAsync();
    }

    private Member StoredMember(string name)
    {
        using var db = Fixture.App.NewContext();
        return db.Members.Single(m => m.Name == name);
    }

    [Fact]
    public async Task Externista_se_da_zalozit()
    {
        var name = $"Ext{Guid.NewGuid():N}"[..14];
        await OpenMembersAsync();
        await Page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Vytvořit" }).ClickAsync();
        await Dialog.GetByLabel("Jméno").FillAsync(name);
        await Dialog.GetByLabel("Jméno").BlurAsync();
        await Dialog.GetByLabel("Příjmení").FillAsync("Test");
        await Dialog.GetByLabel("Příjmení").BlurAsync();

        await MarkExternalAndSubmitAsync("Vytvořit");

        await Expect(Page.Locator("body")).ToContainTextAsync("Člen byl vytvořen.");
        var stored = StoredMember(name);
        Assert.True(stored.IsExternal);
        Assert.StartsWith("ext-", stored.Login);
    }

    [Fact]
    public async Task Clen_se_da_prevest_na_externistu()
    {
        var login = $"e2e-{Guid.NewGuid():N}"[..16];
        using (var db = Fixture.App.NewContext())
        {
            db.Members.Add(new Member
            {
                Name = login, Surname = "Test", Login = login, Email = $"{login}@demizon.test",
                PasswordHash = PasswordHasher.HashPassword("e2e-heslo-clena"), Gender = Gender.Male,
            });
            db.SaveChanges();
        }

        await OpenMembersAsync();
        await Page.Locator("tr", new PageLocatorOptions { HasText = $"{login}@demizon.test" })
            .GetByRole(AriaRole.Button).Nth(1).ClickAsync();
        await MarkExternalAndSubmitAsync("Upravit");

        await Expect(Page.Locator("body")).ToContainTextAsync("Člen byl upraven.");
        var stored = StoredMember(login);
        Assert.True(stored.IsExternal);
        Assert.StartsWith("ext-", stored.Login);
    }
}
