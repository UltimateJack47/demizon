using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Attendance;
using Demizon.Mvc.Services.Authentication;
using Demizon.Mvc.Shared;
using Demizon.Tests.Web.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Web;

/// <summary>A signed-out member is told to sign in and returns to the page they wanted, and only to a page of this site.</summary>
[Collection("WebHost")]
public class SignInReturnUrlTests(AuthApiFactory factory)
{
    private const string Password = "navrat-heslo-1";
    private const string SignedOut = "Stránka je jen pro přihlášené členy";
    private const string NoPermission = "Na tuhle stránku nemáš oprávnění";

    // ---------------------------------------------------------------- AC-9

    [Theory]
    [InlineData("/Admin/MemberAttendance/", "/Admin/MemberAttendance/")]
    [InlineData("/Events/Detail/5/Program?a=1&b=x%2Fy", "/Events/Detail/5/Program?a=1&b=x%2Fy")]
    [InlineData("/k/K0001#dole", "/k/K0001#dole")]
    [InlineData("/Admin/Members?q=//evil.test", "/Admin/Members?q=//evil.test")]
    [InlineData("/Admin/Members?q=Šárka", "/Admin/Members?q=%C5%A0%C3%A1rka")]
    [InlineData("/Admin/x/../Events", "/Admin/Events")]
    [InlineData("/", "/")]
    public void Stranka_webu_projde(string returnUrl, string expected) =>
        Assert.Equal(expected, SignInReturnUrl.Validate(returnUrl));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Admin/Events")]
    [InlineData("~/Admin")]
    [InlineData("https://evil.test/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("//evil.test")]
    [InlineData("///evil.test")]
    [InlineData("/\\evil.test")]
    [InlineData("\\\\evil.test")]
    [InlineData(" /Admin")]
    [InlineData("/\t/evil.test")]
    [InlineData("/Admin\r\nSet-Cookie: a=b")]
    [InlineData("/%2Fevil.test")]
    [InlineData("/%2f%2fevil.test")]
    [InlineData("/%5Cevil.test")]
    [InlineData("/%09/evil.test")]
    [InlineData("/Admin%0D%0Aevil")]
    [InlineData("/.//evil.test")]
    [InlineData("/Admin/..//evil.test")]
    [InlineData("/%2e%2e//evil.test")]
    public void Cizi_adresa_neprojde(string? returnUrl) => Assert.Null(SignInReturnUrl.Validate(returnUrl));

    [Theory]
    [InlineData("/Login")]
    [InlineData("/login/true?returnUrl=%2FAdmin")]
    [InlineData("/Logout")]
    [InlineData("/LOGOUT/")]
    [InlineData("/SignOut?x=1")]
    [InlineData("/ProcessLogin")]
    [InlineData("/Log%6Fut")]
    [InlineData("/SetLanguage/cs?returnUrl=%2FLogout")]
    [InlineData("/%2FLogout")]
    [InlineData("/Admin/../Logout")]
    [InlineData("/Admin/%2e%2e/Logout")]
    [InlineData("/Admin\\..\\Logout")]
    [InlineData("/Admin%2F..%2FLogout")]
    public void Prihlasovaci_a_odhlasovaci_stranka_neprojde(string returnUrl) =>
        Assert.Null(SignInReturnUrl.Validate(returnUrl));

    // ---------------------------------------------------------------- AC-8

    private string SeedMember(UserRole? role = null, bool isExternal = false)
    {
        var login = $"navrat-{Guid.NewGuid():N}";
        factory.SeedMember(login, Password, role, isExternal);
        return login;
    }

    private HttpClient Browser() =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static async Task<string?> SignInAsync(
        HttpClient browser, string login, string password, string? returnUrl, bool passwordChanged = false)
    {
        var fields = new Dictionary<string, string> { ["Login"] = login, ["Password"] = password };
        if (returnUrl is not null) fields["returnUrl"] = returnUrl;
        if (passwordChanged) fields["PasswordChanged"] = "true";
        using var response = await browser.PostAsync("/ProcessLogin", new FormUrlEncodedContent(fields));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return response.Headers.Location?.OriginalString;
    }

    [Theory]
    [InlineData("/Events/Detail/5?a=1&b=Šárka", "/Events/Detail/5?a=1&b=%C5%A0%C3%A1rka")]
    [InlineData(null, "/Admin")]
    [InlineData("", "/Admin")]
    [InlineData("//evil.test", "/Admin")]
    [InlineData("/Logout", "/Admin")]
    public async Task Prihlaseni_presmeruje_jen_na_povolenou_stranku(string? returnUrl, string expected)
    {
        using var browser = Browser();

        Assert.Equal(expected, await SignInAsync(browser, SeedMember(), Password, returnUrl));
    }

    [Theory]
    [InlineData("/Admin/Events?a=1&b=2", "/Login/true?returnUrl=%2FAdmin%2FEvents%3Fa%3D1%26b%3D2")]
    [InlineData("//evil.test", "/Login/true")]
    [InlineData(null, "/Login/true")]
    public async Task Spatne_heslo_cil_nezahodi(string? returnUrl, string expected)
    {
        using var browser = Browser();

        Assert.Equal(expected, await SignInAsync(browser, SeedMember(), "spatne-heslo", returnUrl));
    }

    [Fact]
    public async Task Externista_se_neprihlasi_ani_s_cilem()
    {
        using var browser = Browser();

        Assert.Equal("/Login/true?returnUrl=%2FAdmin%2FEvents",
            await SignInAsync(browser, SeedMember(isExternal: true), Password, "/Admin/Events"));
        Assert.Contains(SignedOut, await PageAsync(browser, "/Admin/Events"));
    }

    [Fact]
    public async Task Zmena_hesla_se_vraci_na_profil()
    {
        using var browser = Browser();

        Assert.Equal("/Admin/Profile?passwordChanged=true",
            await SignInAsync(browser, SeedMember(), Password, "/Admin/Events", passwordChanged: true));
    }

    [Theory]
    [InlineData("/Login?returnUrl=%2FAdmin%2FEvents%3Fa%3D1%26b%3D2", "/Admin/Events?a=1&b=2")]
    [InlineData("/Login/true?returnUrl=%2FAdmin%2FEvents", "/Admin/Events")]
    [InlineData("/Login", null)]
    public async Task Prihlasovaci_formular_cil_odesle(string url, string? expected)
    {
        using var browser = Browser();

        var field = Regex.Match(await PageAsync(browser, url), @"<input type=""hidden"" name=""returnUrl"" value=""([^""]*)""");

        Assert.Equal(expected, field.Success ? field.Groups[1].Value : null);
    }

    /// <summary>Endpoints outside Blazor are guarded by the cookie scheme, which redirects by itself.</summary>
    [Theory]
    [InlineData("/google/connect")]
    [InlineData("/google/callback?code=a&state=b")]
    public async Task Neprihlaseny_se_z_propojeni_kalendare_dostane_na_prihlaseni_a_zpet(string url)
    {
        using var browser = Browser();

        using var response = await browser.GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var login = response.Headers.Location!.PathAndQuery;
        Assert.Equal($"/Login?returnUrl={Uri.EscapeDataString(url)}", login);
        Assert.Contains($"name=\"returnUrl\" value=\"{url}\"", await PageAsync(browser, login));
        Assert.Equal(url, await SignInAsync(browser, SeedMember(), Password, url));
    }

    // ---------------------------------------------------------------- AC-7

    private static async Task<string> PageAsync(HttpClient browser, string url) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(url));

    public static TheoryData<string> MemberPages() => new(
        typeof(MemberAttendance).Assembly.GetTypes()
            .Where(t => t.GetCustomAttributes<AuthorizeAttribute>().Any())
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>())
            .Select(r => Regex.Replace(r.Template, @"\{\w+:int\}", "7"))
            .Select(r => Regex.Replace(r, @"\{\w+\}", "K0001")));

    [Theory]
    [MemberData(nameof(MemberPages))]
    public async Task Neprihlaseny_dostane_na_kazde_strance_tlacitko_s_navratem(string url)
    {
        using var browser = Browser();

        var page = await PageAsync(browser, url + "?a=1&b=2");

        Assert.Contains(SignedOut, page);
        Assert.Contains($"href=\"/Login?returnUrl={Uri.EscapeDataString(url + "?a=1&b=2")}\"", page);
        Assert.DoesNotContain("Not authorized", page);
        Assert.DoesNotContain(NoPermission, page);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UserRole.CostumeKeeper)]
    public async Task Clen_bez_role_dostane_jinou_hlasku_bez_prihlaseni(UserRole? role)
    {
        using var browser = Browser();
        await SignInAsync(browser, SeedMember(role), Password, null);

        var page = await PageAsync(browser, "/Admin/Photos");

        Assert.Contains(NoPermission, page);
        Assert.DoesNotContain(SignedOut, page);
        Assert.DoesNotContain("Přihlásit se", page);
        Assert.DoesNotContain("Not authorized", page);
    }

    /// <summary>The layout guards itself too. No page gets that far today, hence the layout alone.</summary>
    [Fact]
    public async Task Sablona_administrace_ukaze_stejnou_hlasku()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        ((IHostEnvironmentNavigationManager)scope.ServiceProvider.GetRequiredService<NavigationManager>())
            .Initialize("http://localhost/", "http://localhost/Admin/Events?a=1");
        await using var renderer = new HtmlRenderer(scope.ServiceProvider, NullLoggerFactory.Instance);

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<CascadingValue<Task<AuthenticationState>>>(
                ParameterView.FromDictionary(new Dictionary<string, object?>
                {
                    ["Value"] = Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()))),
                    ["ChildContent"] = (RenderFragment)(builder =>
                    {
                        builder.OpenComponent<AdminMainLayout>(0);
                        builder.CloseComponent();
                    }),
                }));
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });

        Assert.Contains(SignedOut, html);
        Assert.Contains("href=\"/Login?returnUrl=%2FAdmin%2FEvents%3Fa%3D1\"", html);
    }
}
