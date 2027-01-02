using System.Security.Claims;
using CryptoHelper;
using Demizon.Common.Configuration;
using Demizon.Core.Services.FileUpload;
using Demizon.Core.Services.Member;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Member.Components;
using Demizon.Mvc.ViewModels;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;

namespace Demizon.Tests.Web.Components;

/// <summary>Formulář ukládá sám, proto běží nad skutečnou <see cref="MemberService"/> a SQLite v paměti.</summary>
public class MemberFormTests : DialogTestBase
{
    private const string OldPassword = "stare-heslo";
    private const string NewPassword = "nove-heslo-1";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private int _adminId;
    private int _memberId;

    private DemizonContext NewContext() =>
        new(new DbContextOptionsBuilder<DemizonContext>().UseSqlite(_connection).UseLazyLoadingProxies().Options);

    public override async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using var db = NewContext();
        await db.Database.EnsureCreatedAsync();
        var admin = Seed("admin", UserRole.Admin);
        var member = Seed("jana");
        db.Members.AddRange(admin, member);
        await db.SaveChangesAsync();
        (_adminId, _memberId) = (admin.Id, member.Id);
        await base.InitializeAsync();
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _connection.DisposeAsync();
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped(_ => NewContext());
        services.AddScoped<IMemberService, MemberService>();
        services.AddScoped<IMemberPhotoService, MemberPhotoService>();
        services.AddScoped<IFileUploadService, FileUploadService>();
        services.AddOptions<UploadSettings>();
    }

    private static Member Seed(string login, params UserRole[] roles) => new()
    {
        Name = login, Surname = "Testová", Login = login, Email = $"{login}@example.com",
        PasswordHash = PasswordHasher.HashPassword(OldPassword), Roles = roles.Select(r => new MemberRole { Role = r }).ToList(),
    };

    private async Task<Member> StoredAsync(string login)
    {
        await using var db = NewContext();
        return await db.Members.Include(m => m.Roles).SingleAsync(m => m.Login == login);
    }

    private async Task<IDialogReference> OpenAsync(int? id, string signedInAs = "admin", string? loginInCookie = null)
    {
        await using var db = NewContext();
        var model = id is null ? new MemberViewModel() : (await db.Members.SingleAsync(m => m.Id == id)).ToViewModel();
        var actorId = signedInAs == "admin" ? _adminId : _memberId;
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.PrimarySid, actorId.ToString()), new Claim(ClaimTypes.Name, loginInCookie ?? signedInAs)], "test"));
        return await OpenAsync(new DialogParameters<MemberForm>
        {
            { x => x.Model, model }, { x => x.IsUpdate, id is not null },
            { x => x.AuthenticationState, Task.FromResult(new AuthenticationState(user)) },
        });
    }

    private async Task FillNewMemberAsync(string password, string repeated)
    {
        await TypeAsync("Jméno", "Petr");
        await TypeAsync("Příjmení", "Nový");
        await TypeAsync("Login", "petr");
        await TypeAsync("E-mail", "petr@example.com");
        await TypeAsync("Heslo", password);
        await TypeAsync("Heslo znovu", repeated);
    }

    private async Task<int> MemberCountAsync()
    {
        await using var db = NewContext();
        return await db.Members.CountAsync();
    }

    // ------------------------------------------------------- nový člen

    [Fact]
    public async Task Novy_clen_se_ulozi_s_heslem_i_rolemi()
    {
        var dialog = await OpenAsync(null);
        await FillNewMemberAsync(NewPassword, NewPassword);
        await CheckAsync("Vůdce souboru", true);

        await ClickAsync("Vytvořit");

        Assert.True(await ResultAsync<bool>(dialog));
        var stored = await StoredAsync("petr");
        Assert.Equal(("Petr", "Nový", "petr@example.com"), (stored.Name, stored.Surname, stored.Email));
        Assert.True(PasswordHasher.VerifyHashedPassword(stored.PasswordHash, NewPassword));
        Assert.Equal(UserRole.Leader, Assert.Single(stored.Roles).Role);
    }

    [Theory]
    [InlineData(NewPassword, "jine-heslo-1")]
    [InlineData("kratke", "kratke")]
    public async Task Ruzna_nebo_kratka_hesla_nikoho_nezalozi(string password, string repeated)
    {
        var dialog = await OpenAsync(null);
        await FillNewMemberAsync(password, repeated);

        await ClickAsync("Vytvořit");

        AssertStaysOpen(dialog);
        Assert.Equal(2, await MemberCountAsync());
    }

    [Fact]
    public async Task Prazdny_formular_ukaze_co_chybi()
    {
        var dialog = await OpenAsync(null);

        await ClickAsync("Vytvořit");

        foreach (var error in new[] { "Jméno je povinné!", "Příjmení je povinné!", "Login je povinný!", "E-mail je povinný!", "Heslo je povinné!" })
            Assert.Contains(error, Text);
        AssertStaysOpen(dialog);
        Assert.Equal(2, await MemberCountAsync());
    }

    [Fact]
    public async Task Obsazeny_login_noveho_clena_nezalozi()
    {
        var dialog = await OpenAsync(null);
        await FillNewMemberAsync(NewPassword, NewPassword);
        await TypeAsync("Login", "Jana");

        await ClickAsync("Vytvořit");

        AssertStaysOpen(dialog);
        Assert.Contains("už je obsazený", Assert.Single(Snackbars));
        Assert.Equal(2, await MemberCountAsync());
    }

    [Fact]
    public async Task Obsazeny_login_pri_uprave_neulozi_role_ani_nic_jineho()
    {
        var dialog = await OpenAsync(_memberId);
        await TypeAsync("Příjmení", "Změněná");
        await TypeAsync("Login", "ADMIN");
        await CheckAsync("Vůdce souboru", true);

        await ClickAsync("Upravit");

        AssertStaysOpen(dialog);
        Assert.Contains("už je obsazený", Assert.Single(Snackbars));
        var stored = await StoredAsync("jana");
        Assert.Equal("Testová", stored.Surname);
        Assert.Empty(stored.Roles);
    }

    // ------------------------------------------------------ externista

    [Fact]
    public async Task Externista_se_ulozi_bez_vyplneni_prihlaseni_a_neni_verejny()
    {
        var dialog = await OpenAsync(null);
        await TypeAsync("Jméno", "Karel");
        await TypeAsync("Příjmení", "Záskok");
        await CheckAsync("Veřejné", true);
        await CheckAsync("Externista (zastupující člen)", true);
        Assert.All(["Login", "E-mail", "Heslo"], label => Assert.False(HasField(label)));

        await ClickAsync("Vytvořit");

        Assert.True(await ResultAsync<bool>(dialog));
        await using var db = NewContext();
        var stored = await db.Members.SingleAsync(m => m.IsExternal);
        Assert.Equal("Karel", stored.Name);
        Assert.StartsWith("ext-", stored.Login);
        Assert.Null(stored.Email);
        Assert.False(stored.IsVisible);
    }

    [Fact]
    public async Task Omylem_zaskrtnuty_externista_vrati_vyplneny_login_i_heslo()
    {
        var dialog = await OpenAsync(null);
        await FillNewMemberAsync(NewPassword, NewPassword);

        await CheckAsync("Externista (zastupující člen)", true);
        await CheckAsync("Externista (zastupující člen)", false);
        await TypeAsync("E-mail", "petr@example.com");
        await ClickAsync("Vytvořit");

        Assert.True(await ResultAsync<bool>(dialog));
        Assert.True(PasswordHasher.VerifyHashedPassword((await StoredAsync("petr")).PasswordHash, NewPassword));
    }

    // ---------------------------------------------------------- úprava

    [Fact]
    public async Task Uprava_ciziho_clena_heslo_nenabizi_a_necha_ulozene()
    {
        var dialog = await OpenAsync(_memberId);
        Assert.False(HasField("Nové heslo znovu"));

        await TypeAsync("Příjmení", "Vdaná");
        await ClickAsync("Upravit");

        Assert.True(await ResultAsync<bool>(dialog));
        var stored = await StoredAsync("jana");
        Assert.Equal("Vdaná", stored.Surname);
        Assert.True(PasswordHasher.VerifyHashedPassword(stored.PasswordHash, OldPassword));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(NewPassword)]
    public async Task Vlastni_heslo_se_zmeni_jen_kdyz_je_vyplnene_a_pak_se_clen_prihlasi_znovu(string? password)
    {
        var dialog = await OpenAsync(_adminId);
        if (password is not null)
        {
            await TypeAsync("Nové heslo (ponech prázdné pro zachování)", password);
            await TypeAsync("Nové heslo znovu", password);
        }

        await ClickAsync("Upravit");

        Assert.True(await ResultAsync<bool>(dialog));
        Assert.True(PasswordHasher.VerifyHashedPassword((await StoredAsync("admin")).PasswordHash, password ?? OldPassword));
        var signIns = JSInterop.Invocations["demizonSignInAgain"];
        if (password is null)
            Assert.Empty(signIns);
        else
            Assert.Equal(["admin", password, false], Assert.Single(signIns).Arguments);
    }

    [Fact]
    public async Task Poslednimu_adminovi_nejde_role_odebrat_a_neulozi_se_ani_nic_jineho()
    {
        var dialog = await OpenAsync(_adminId);
        await TypeAsync("Příjmení", "Změněná");
        await CheckAsync("Admin", false);

        await ClickAsync("Upravit");

        AssertStaysOpen(dialog);
        Assert.Contains("Soubor musí mít aspoň jednoho admina.", Snackbars);
        var stored = await StoredAsync("admin");
        Assert.Equal("Testová", stored.Surname);
        Assert.Equal(UserRole.Admin, Assert.Single(stored.Roles).Role);
    }

    /// <summary>Login ze staré cookie mohl mezitím připadnout jinému členovi, třeba správci.</summary>
    [Fact]
    public async Task Prihlaseny_se_pozna_podle_id_ne_podle_loginu_v_cookie()
    {
        await OpenAsync(_memberId, signedInAs: "jana", loginInCookie: "admin");

        Assert.DoesNotContain("Oprávnění", Text);
    }

    [Fact]
    public async Task Clen_bez_role_admin_opravneni_nevidi_ani_nezmeni()
    {
        var dialog = await OpenAsync(_memberId, signedInAs: "jana");
        Assert.DoesNotContain("Oprávnění", Text);
        Assert.DoesNotContain("Externista", Text);

        await ClickAsync("Upravit");

        Assert.True(await ResultAsync<bool>(dialog));
        Assert.Empty((await StoredAsync("jana")).Roles);
    }
}
