using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Demizon.Contracts.Auth;
using Demizon.Contracts.Members;
using Demizon.Core.Services.Authentication;
using Demizon.Core.Services.Member;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Services.Authentication;
using Demizon.Mvc.ViewModels;
using Demizon.Tests.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace Demizon.Tests.Web;

/// <summary>
/// Password rules and what a password change does to the member's sessions: the web cookie, the JWT and
/// the refresh token. Everything goes through HTTP, because the check lives in the authentication handlers.
/// </summary>
[Collection("WebHost")]
public class PasswordChangeApiTests(AuthApiFactory factory)
{
    private const string OldPassword = "stare-heslo";
    private const string NewPassword = "nove-heslo";

    private static string NewLogin() => $"heslo-{Guid.NewGuid():N}"[..20];

    private string SeedMember(string password = OldPassword, UserRole? role = null)
    {
        var login = NewLogin();
        factory.SeedMember(login, password, role);
        return login;
    }

    private async Task<HttpResponseMessage> TryLoginAsync(string login, string password)
    {
        using var client = factory.CreateClient();
        return await client.PostAsJsonAsync("/api/auth/token", new TokenRequest(login, password));
    }

    private async Task<TokenResponse> LoginAsync(string login, string password = OldPassword)
    {
        using var response = await TryLoginAsync(login, password);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TokenResponse>())!;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string jwt, object? body = null)
    {
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(method, url) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        return await client.SendAsync(request);
    }

    private Task<HttpResponseMessage> ChangePasswordAsync(string jwt, string newPassword, string current = OldPassword) =>
        SendAsync(HttpMethod.Put, "/api/members/me/password", jwt, new ChangePasswordRequest(current, newPassword));

    private async Task<HttpStatusCode> JwtStatusAsync(string jwt) =>
        (await SendAsync(HttpMethod.Get, "/api/members/me", jwt)).StatusCode;

    private async Task<HttpResponseMessage> RefreshAsync(string refreshToken)
    {
        using var client = factory.CreateClient();
        return await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(refreshToken));
    }

    /// <summary>A browser signed in through the same form post as the login page.</summary>
    private async Task<HttpClient> BrowserAsync(string login, string password = OldPassword)
    {
        var browser = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await PostLoginFormAsync(browser, login, password);
        Assert.Equal("/Admin", response.Headers.Location?.OriginalString);
        return browser;
    }

    private static Task<HttpResponseMessage> PostLoginFormAsync(
        HttpClient browser, string login, string password, params string[] flags)
    {
        var fields = new Dictionary<string, string> { ["Login"] = login, ["Password"] = password };
        foreach (var flag in flags)
            fields[flag] = "true";
        return browser.PostAsync("/ProcessLogin", new FormUrlEncodedContent(fields));
    }

    /// <summary>
    /// <c>/google/connect</c> is a plain endpoint behind the cookie. Without a valid one it redirects to the login path.
    /// </summary>
    private static async Task<bool> IsSignedInAsync(HttpClient browser)
    {
        using var response = await browser.GetAsync("/google/connect");
        return response.Headers.Location?.OriginalString.Contains("/Login?") != true;
    }

    /// <summary>
    /// A login can pass to somebody else while the old cookie is still valid: an administrator renames members, or
    /// the migration resolves duplicates. The profile is saved without the current password.
    /// </summary>
    [Fact]
    public async Task Cookie_s_loginem_ktery_pripadl_jinemu_ukaze_porad_vlastni_profil()
    {
        var (mine, other) = (SeedMember(), SeedMember());
        using var browser = await BrowserAsync(mine);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
            await db.Members.Where(m => m.Login == mine).ExecuteUpdateAsync(s => s.SetProperty(m => m.Login, NewLogin()));
            await db.Members.Where(m => m.Login == other).ExecuteUpdateAsync(s => s.SetProperty(m => m.Login, mine));
        }

        var profile = await browser.GetStringAsync("/Admin/Profile");

        Assert.Contains($"{mine}@", profile);
        Assert.DoesNotContain($"{other}@", profile);
    }

    // ---------------------------------------------------------------- AC-E1

    [Theory]
    [InlineData("1234567")]
    [InlineData("        ")]
    [InlineData("")]
    public async Task Nove_heslo_pod_osm_znaku_API_odmitne(string password)
    {
        var login = SeedMember();
        var tokens = await LoginAsync(login);

        var response = await ChangePasswordAsync(tokens.Token, password);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await JwtStatusAsync(tokens.Token));
        Assert.Equal(HttpStatusCode.OK, (await TryLoginAsync(login, OldPassword)).StatusCode);
    }

    /// <summary>The mobile app shows this text to the member, a 400 alone does not say which password is wrong.</summary>
    [Theory]
    [InlineData("jine-heslo", NewPassword, "Aktuální heslo je nesprávné.")]
    [InlineData(OldPassword, "1234567", "Heslo musí mít alespoň 8 znaků.")]
    public async Task Odmitnuta_zmena_hesla_rekne_ktere_heslo_je_spatne(string current, string password, string error)
    {
        var tokens = await LoginAsync(SeedMember());

        var response = await ChangePasswordAsync(tokens.Token, password, current);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.Equal(error, body!["error"]);
    }

    [Fact]
    public async Task Nove_heslo_s_osmi_znaky_projde()
    {
        var login = SeedMember();

        var response = await ChangePasswordAsync((await LoginAsync(login)).Token, "12345678");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TryLoginAsync(login, "12345678")).StatusCode);
    }

    [Fact]
    public async Task Stavajici_kratke_heslo_se_dal_prihlasi()
    {
        var login = SeedMember(password: "1234");

        Assert.Equal(HttpStatusCode.OK, (await TryLoginAsync(login, "1234")).StatusCode);
        using var browser = await BrowserAsync(login, "1234");
        Assert.True(await IsSignedInAsync(browser));
    }

    // ---------------------------------------------------------------- AC-E2, AC-E3

    [Fact]
    public async Task Zmena_hesla_v_mobilu_odhlasi_ostatni_zarizeni_a_tomuhle_da_nove_tokeny()
    {
        var login = SeedMember();
        var phone = await LoginAsync(login);
        var tablet = await LoginAsync(login);
        using var browser = await BrowserAsync(login);
        Assert.Equal(HttpStatusCode.OK, await JwtStatusAsync(tablet.Token));
        Assert.True(await IsSignedInAsync(browser));

        var response = await ChangePasswordAsync(phone.Token, NewPassword);
        var renewed = await response.Content.ReadFromJsonAsync<TokenResponse>();

        Assert.NotNull(renewed);
        Assert.Equal(phone.MemberId, renewed.MemberId);
        Assert.Equal(HttpStatusCode.OK, await JwtStatusAsync(renewed.Token));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(renewed.RefreshToken)).StatusCode);

        foreach (var old in new[] { phone, tablet })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, await JwtStatusAsync(old.Token));
            Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(old.RefreshToken)).StatusCode);
        }
        Assert.False(await IsSignedInAsync(browser));
    }

    /// <summary>Several requests at once, so that they verify the current password before the first one stores the new one.</summary>
    [Fact]
    public async Task Ze_soubeznych_zmen_se_stejnym_starym_heslem_projde_jen_jedna()
    {
        var login = SeedMember();
        var phone = await LoginAsync(login);
        var passwords = Enumerable.Range(1, 4).Select(i => $"{NewPassword}-{i}").ToArray();

        var responses = await Task.WhenAll(passwords.Select(p => ChangePasswordAsync(phone.Token, p)));

        // 401 for a request that came in only after the change had ended the session.
        var winner = Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(responses.Where(r => r != winner),
            r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.Unauthorized }));
        Assert.Equal(HttpStatusCode.OK, (await TryLoginAsync(login, passwords[Array.IndexOf(responses, winner)])).StatusCode);
        var renewed = await winner.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.Equal(HttpStatusCode.OK, await JwtStatusAsync(renewed!.Token));
    }

    [Fact]
    public async Task Admin_zmenou_hesla_jineho_clena_odhlasi_jeho_a_ne_sebe()
    {
        var login = SeedMember();
        var tokens = await LoginAsync(login);
        using var browser = await BrowserAsync(login);
        var adminLogin = SeedMember(role: UserRole.Admin);
        var adminTokens = await LoginAsync(adminLogin);
        using var adminBrowser = await BrowserAsync(adminLogin);

        await SaveFormAsync(login, form => form.Password = NewPassword);

        Assert.Equal(HttpStatusCode.Unauthorized, await JwtStatusAsync(tokens.Token));
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(tokens.RefreshToken)).StatusCode);
        Assert.False(await IsSignedInAsync(browser));
        Assert.Equal(HttpStatusCode.OK, (await TryLoginAsync(login, NewPassword)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, await JwtStatusAsync(adminTokens.Token));
        Assert.True(await IsSignedInAsync(adminBrowser));
    }

    /// <summary>What <c>MemberForm.razor</c> and <c>Profile.razor</c> do with the member.</summary>
    private async Task SaveFormAsync(string login, Action<MemberViewModel> edit)
    {
        using var scope = factory.Services.CreateScope();
        var members = scope.ServiceProvider.GetRequiredService<IMemberService>();
        var form = members.GetOneByLogin(login)!.ToViewModel();
        edit(form);
        await members.UpdateAsync(form.Id, form.ToEntity());
    }

    private async Task<(int Devices, int Browsers)> SeedPushRegistrationsAsync(string login)
    {
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
            var memberId = (await db.Members.SingleAsync(m => m.Login == login)).Id;
            db.DeviceTokens.Add(new DeviceToken { MemberId = memberId, Token = $"fcm-{login}" });
            db.PushSubscriptions.Add(new PushSubscription
            {
                MemberId = memberId, Endpoint = $"https://push.test/{login}", P256dh = "p256dh", Auth = "auth",
            });
            await db.SaveChangesAsync();
        }
        return await PushRegistrationsAsync(login);
    }

    private async Task<(int Devices, int Browsers)> PushRegistrationsAsync(string login)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
        return (await db.DeviceTokens.CountAsync(t => t.Member.Login == login),
            await db.PushSubscriptions.CountAsync(s => s.Member.Login == login));
    }

    /// <summary>A signed-out device would otherwise go on receiving the member's notifications.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Zmena_hesla_vypne_upozorneni_jen_tomu_clenovi(bool fromApi)
    {
        var login = SeedMember();
        var other = SeedMember();
        Assert.Equal((1, 1), await SeedPushRegistrationsAsync(login));
        Assert.Equal((1, 1), await SeedPushRegistrationsAsync(other));

        if (fromApi)
            (await ChangePasswordAsync((await LoginAsync(login)).Token, NewPassword)).EnsureSuccessStatusCode();
        else
            await SaveFormAsync(login, form => form.Password = NewPassword);

        Assert.Equal((0, 0), await PushRegistrationsAsync(login));
        Assert.Equal((1, 1), await PushRegistrationsAsync(other));
    }

    [Fact]
    public async Task Opetovne_prihlaseni_po_zmene_na_webu_vrati_na_profil_jen_se_spravnym_heslem()
    {
        var login = SeedMember();
        using var browser = await BrowserAsync(login);
        await SaveFormAsync(login, form => form.Password = NewPassword);

        var wrong = await PostLoginFormAsync(browser, login, OldPassword, PasswordChangeSignIn.FormField);
        Assert.Equal("/Login/true", wrong.Headers.Location?.OriginalString);
        Assert.False(await IsSignedInAsync(browser));

        var right = await PostLoginFormAsync(browser, login, NewPassword, PasswordChangeSignIn.FormField);
        Assert.Equal("/Admin/Profile?passwordChanged=true", right.Headers.Location?.OriginalString);
        Assert.True(await IsSignedInAsync(browser));
    }

    [Fact]
    public async Task Token_bez_otisku_hesla_neplati()
    {
        var member = await LoginAsync(SeedMember());
        var issued = new JwtSecurityTokenHandler().ReadJwtToken(member.Token);
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(AuthApiFactory.JwtSecret));

        string Resign(IEnumerable<Claim> claims) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issued.Issuer, issued.Audiences.Single(),
            claims.Where(c => c.Type is ClaimTypes.Name or ClaimTypes.PrimarySid or PasswordFingerprint.ClaimType),
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));

        Assert.Equal(HttpStatusCode.OK, await JwtStatusAsync(Resign(issued.Claims)));
        Assert.Equal(HttpStatusCode.Unauthorized,
            await JwtStatusAsync(Resign(issued.Claims.Where(c => c.Type != PasswordFingerprint.ClaimType))));
    }

    /// <summary>The password changed between verifying the old one and issuing the tokens.</summary>
    [Fact]
    public async Task Clenovi_nactenemu_pred_zmenou_hesla_se_tokeny_nevydaji()
    {
        var login = SeedMember();
        using var scope = factory.Services.CreateScope();
        var loadedBefore = scope.ServiceProvider.GetRequiredService<IMemberService>().GetOneByLogin(login)!;

        await SaveFormAsync(login, form => form.Password = NewPassword);

        Assert.Null(await scope.ServiceProvider.GetRequiredService<TokenIssuer>().IssueAsync(loadedBefore));
    }

    [Fact]
    public async Task Zmena_hesla_nezapise_do_auditu_hash_ani_otisk()
    {
        var login = SeedMember();
        var tokens = await LoginAsync(login);
        await ChangePasswordAsync(tokens.Token, NewPassword);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
        var hash = (await db.Members.SingleAsync(m => m.Login == login)).PasswordHash;
        var audit = await db.AuditLogs
            .Where(a => a.EntityType == nameof(Member) && a.EntityId == tokens.MemberId.ToString()).ToListAsync();

        Assert.NotEmpty(audit);
        Assert.All(audit, a =>
        {
            var values = a.OldValues + a.NewValues;
            Assert.DoesNotContain(nameof(Member.PasswordHash), values);
            Assert.DoesNotContain(PasswordFingerprint.Compute(hash), values);
        });
    }

    // ---------------------------------------------------------------- AC-E4

    [Fact]
    public async Task Prihlaseni_na_druhem_zarizeni_prvni_neodhlasi()
    {
        var login = SeedMember();
        var phone = await LoginAsync(login);
        var tablet = await LoginAsync(login);

        Assert.Equal(HttpStatusCode.OK, await JwtStatusAsync(phone.Token));
        var phoneRefresh = await RefreshAsync(phone.RefreshToken);
        Assert.Equal(HttpStatusCode.OK, phoneRefresh.StatusCode);
        // Rotation on one device leaves the other alone, and a used token stays used.
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(tablet.RefreshToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(phone.RefreshToken)).StatusCode);
        var renewed = await phoneRefresh.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(renewed!.RefreshToken)).StatusCode);
    }

    // ---------------------------------------------------------------- AC-E5

    [Fact]
    public async Task Uprava_clena_beze_zmeny_hesla_nikoho_neodhlasi()
    {
        var login = SeedMember();
        var tokens = await LoginAsync(login);
        using var browser = await BrowserAsync(login);
        await SeedPushRegistrationsAsync(login);

        await SaveFormAsync(login, form => form.Surname = "Upravene");
        var api = await SendAsync(HttpMethod.Put, "/api/members/me", tokens.Token,
            new UpdateProfileRequest("Jan", "Zmeneny", $"{login}@demizon.test"));

        Assert.Equal(HttpStatusCode.OK, api.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await JwtStatusAsync(tokens.Token));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(tokens.RefreshToken)).StatusCode);
        Assert.True(await IsSignedInAsync(browser));
        Assert.Equal((1, 1), await PushRegistrationsAsync(login));
        Assert.Equal(HttpStatusCode.OK, (await TryLoginAsync(login, OldPassword)).StatusCode);
    }
}
