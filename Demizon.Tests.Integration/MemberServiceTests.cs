using Demizon.Common;
using Demizon.Common.Exceptions;
using Demizon.Core.Services.Authentication;
using Demizon.Core.Services.Costume;
using Demizon.Core.Services.Member;
using Demizon.Core.Services.Notification;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Integration;

public class MemberServiceTests : IAsyncDisposable
{
    private readonly DatabaseFixture _fixture = new(currentUserLogin: "admin");

    private MemberService CreateService(DemizonContext db) => new(db, NullLogger<MemberService>.Instance);

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    // ---------------------------------------------------------------- soft delete

    /// <summary>
    /// Soft delete je v <c>DemizonContext</c> implementovaný globálním query filtrem
    /// (<c>Member.DeletedAt == null</c>). Historie docházky musí zůstat, člen se jen skryje.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_nastavi_DeletedAt_a_neodstrani_radek()
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db);

        var deleted = await CreateService(db).DeleteAsync(member.Id);

        ResultAssert.Ok(deleted);

        await using var verify = _fixture.NewContext();
        var stillThere = await verify.Members.IgnoreQueryFilters()
            .SingleAsync(m => m.Id == member.Id);
        Assert.NotNull(stillThere.DeletedAt);
    }

    [Fact]
    public async Task Smazany_clen_zmizi_z_bezneho_dotazu_ale_zustane_pod_IgnoreQueryFilters()
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db);
        await CreateService(db).DeleteAsync(member.Id);

        await using var verify = _fixture.NewContext();
        Assert.Empty(await verify.Members.Where(m => m.Id == member.Id).ToListAsync());
        Assert.Single(await verify.Members.IgnoreQueryFilters().Where(m => m.Id == member.Id).ToListAsync());
    }

    [Fact]
    public async Task Dochazka_smazaneho_clena_zustane_v_databazi()
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db);
        db.Attendances.Add(TestData.RehearsalAttendance(member.Id,
            new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), AttendanceStatus.Yes));
        await db.SaveChangesAsync();

        await CreateService(db).DeleteAsync(member.Id);

        await using var verify = _fixture.NewContext();
        Assert.Single(await verify.Attendances.Where(a => a.MemberId == member.Id).ToListAsync());
    }

    [Fact]
    public async Task DeleteAsync_neexistujiciho_clena_vrati_false()
    {
        await using var db = _fixture.NewContext();

        ResultAssert.Failed(await CreateService(db).DeleteAsync(999));
    }

    [Fact]
    public async Task GetAll_nevraci_smazane_cleny()
    {
        await using var db = _fixture.NewContext();
        var kept = await TestData.SeedMemberAsync(db, "zustava");
        var removed = await TestData.SeedMemberAsync(db, "mizi");
        await CreateService(db).DeleteAsync(removed.Id);

        await using var verify = _fixture.NewContext();
        var all = await CreateService(verify).GetAll().ToListAsync();

        Assert.Equal([kept.Id], all.Select(m => m.Id));
    }

    // ---------------------------------------------------------------- čtení

    [Fact]
    public async Task GetOneAsync_neexistujiciho_clena_hodi_EntityNotFoundException()
    {
        await using var db = _fixture.NewContext();

        await Assert.ThrowsAsync<EntityNotFoundException>(() => CreateService(db).GetOneAsync(12345));
    }

    [Theory]
    [InlineData("jana", false)]
    [InlineData("JANA", false)]
    [InlineData("jana", true)]
    public async Task Obsazeny_login_noveho_clena_odmitne_i_kdyz_patri_smazanemu(string login, bool deleted)
    {
        await using var db = _fixture.NewContext();
        var service = CreateService(db);
        var jana = await TestData.SeedMemberAsync(db, "jana");
        if (deleted)
            ResultAssert.Ok(await service.DeleteAsync(jana.Id));

        ResultAssert.Failed(await service.CreateAsync(TestData.Member(login: login)), ResultErrorKind.Rejected);

        await using var verify = _fixture.NewContext();
        Assert.Equal(1, await verify.Members.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public async Task Vlastni_login_pri_uprave_nevadi_cizi_ano()
    {
        await using var db = _fixture.NewContext();
        var jana = await TestData.SeedMemberAsync(db, "jana");
        await TestData.SeedMemberAsync(db, "petr");

        ResultAssert.Ok(await CreateService(db).CheckLoginAsync("Jana", jana.Id));
        ResultAssert.Failed(await CreateService(db).CheckLoginAsync("Petr", jana.Id), ResultErrorKind.Rejected);
    }

    /// <summary>Dva formuláře odeslané naráz projdou kontrolou oba, rozhodne index.</summary>
    [Fact]
    public async Task Stejny_login_neulozi_ani_databaze()
    {
        await using var db = _fixture.NewContext();
        await TestData.SeedMemberAsync(db, "jana");
        db.Members.Add(TestData.Member(login: "Jana"));

        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task GetOneByLogin_nerozlisuje_velikost_pismen()
    {
        await using var db = _fixture.NewContext();
        await TestData.SeedMemberAsync(db, "jana");

        Assert.Equal("jana", CreateService(db).GetOneByLogin("Jana")?.Login);
    }

    [Fact]
    public async Task GetOneByLogin_najde_clena_podle_loginu()
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db, "jack");

        await using var verify = _fixture.NewContext();
        var found = CreateService(verify).GetOneByLogin("jack");

        Assert.NotNull(found);
        Assert.Equal(member.Id, found.Id);
    }

    [Theory]
    [InlineData("neexistuje")]
    [InlineData("")]
    [InlineData(null)]
    public async Task GetOneByLogin_neznameho_loginu_vrati_null(string? login)
    {
        await using var db = _fixture.NewContext();
        await TestData.SeedMemberAsync(db, "jack");

        await using var verify = _fixture.NewContext();
        Assert.Null(CreateService(verify).GetOneByLogin(login));
    }

    // ---------------------------------------------------------------- Google Calendar

    /// <summary>
    /// Invariant z <c>MemberService.UpdateAsync</c>: Google tokeny spravují výhradně
    /// metody Connect/Disconnect. Kdyby je šlo přepsat běžným uloženým formulářem,
    /// jedno uložení profilu by členovi odpojilo kalendář.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_neprepise_Google_tokeny()
    {
        await using var seed = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(seed);
        await CreateService(seed).ConnectGoogleCalendarAsync(member.Id, "refresh-token-123", "primary");

        await using var db = _fixture.NewContext();
        // Formulář o Google tokenech nic neví, takže je posílá prázdné.
        var fromForm = TestData.Member(login: "tester", name: "Novy", surname: "Prijmeni");
        fromForm.Id = member.Id;
        fromForm.GoogleRefreshToken = null;
        fromForm.GoogleCalendarId = null;

        await CreateService(db).UpdateAsync(member.Id, fromForm);

        await using var verify = _fixture.NewContext();
        var updated = await verify.Members.SingleAsync(m => m.Id == member.Id);
        Assert.Equal("Novy", updated.Name);
        Assert.Equal("refresh-token-123", updated.GoogleRefreshToken);
        Assert.Equal("primary", updated.GoogleCalendarId);
        Assert.NotNull(updated.GoogleConnectedAt);
    }

    // ---------------------------------------------------------------- změna hesla

    private async Task<int> ValidTokensAsync(int memberId)
    {
        await using var db = _fixture.NewContext();
        return await db.RefreshTokens.CountAsync(t => t.MemberId == memberId && !t.IsRevoked);
    }

    private async Task<string> StoredHashAsync(int memberId)
    {
        await using var db = _fixture.NewContext();
        return await db.Members.Where(m => m.Id == memberId).Select(m => m.PasswordHash).SingleAsync();
    }

    /// <summary>What a form sends: a detached entity, the hash only when a new password was typed.</summary>
    private static Member FromForm(int id, string login, string? newHash, string name = "Novy")
    {
        var member = TestData.Member(login, name);
        member.Id = id;
        member.PasswordHash = newHash!;
        return member;
    }

    private async Task<(int Devices, int Browsers)> PushRegistrationsAsync(int memberId)
    {
        await using var db = _fixture.NewContext();
        return (await db.DeviceTokens.CountAsync(t => t.MemberId == memberId),
            await db.PushSubscriptions.CountAsync(s => s.MemberId == memberId));
    }

    private static PushSubscription Browser(int memberId, string endpoint) => new()
    {
        MemberId = memberId, Endpoint = endpoint, P256dh = "p256dh", Auth = "auth",
    };

    /// <summary>A member signed in on two devices, both with notifications in the app and in the browser.</summary>
    private async Task<Member> SeedWithTokensAsync(string login)
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db, login);
        foreach (var device in new[] { "1", "2" })
        {
            db.DeviceTokens.Add(new DeviceToken { MemberId = member.Id, Token = $"{login}-{device}" });
            db.PushSubscriptions.Add(Browser(member.Id, $"https://push.test/{login}-{device}"));
        }
        await db.SaveChangesAsync();
        var tokens = new RefreshTokenService(db, NullLogger<RefreshTokenService>.Instance);
        await tokens.CreateAsync(member.Id, 30);
        await tokens.CreateAsync(member.Id, 30);
        return member;
    }

    [Fact]
    public async Task UpdateAsync_se_zmenou_hesla_zrusi_refresh_tokeny_a_upozorneni_jen_tomu_clenovi()
    {
        var member = await SeedWithTokensAsync("meni-heslo");
        var other = await SeedWithTokensAsync("jiny");

        await using var db = _fixture.NewContext();
        await CreateService(db).UpdateAsync(member.Id, FromForm(member.Id, "meni-heslo", "new-hash"));

        Assert.Equal("new-hash", await StoredHashAsync(member.Id));
        Assert.Equal(0, await ValidTokensAsync(member.Id));
        Assert.Equal((0, 0), await PushRegistrationsAsync(member.Id));
        Assert.Equal(2, await ValidTokensAsync(other.Id));
        Assert.Equal((2, 2), await PushRegistrationsAsync(other.Id));
    }

    /// <summary>
    /// The profile page loads the subscriptions into the context of its circuit. One of them may have been removed
    /// from another device since, and the page goes on using the context after the change.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_se_zmenou_hesla_zvladne_odbery_nactene_v_okruhu()
    {
        var member = await SeedWithTokensAsync("okruh");
        await using var circuit = _fixture.NewContext();
        var subscriptions = new PushSubscriptionService(circuit);
        var loaded = await subscriptions.GetByMemberAsync(member.Id);
        await circuit.DeviceTokens.Where(t => t.MemberId == member.Id).ToListAsync();
        await using (var elsewhere = _fixture.NewContext())
            await new PushSubscriptionService(elsewhere).RemoveAsync(member.Id, loaded[0].Endpoint);

        await CreateService(circuit).UpdateAsync(member.Id, FromForm(member.Id, "okruh", "new-hash"));

        Assert.Equal((0, 0), await PushRegistrationsAsync(member.Id));
        await subscriptions.RemoveAsync(member.Id, loaded[1].Endpoint);
        await subscriptions.AddAsync(Browser(member.Id, loaded[1].Endpoint));
        Assert.Equal((0, 1), await PushRegistrationsAsync(member.Id));
    }

    [Fact]
    public async Task UpdateAsync_bez_noveho_hesla_necha_heslo_refresh_tokeny_i_upozorneni()
    {
        var member = await SeedWithTokensAsync("bez-zmeny");
        var hash = await StoredHashAsync(member.Id);

        await using var db = _fixture.NewContext();
        await CreateService(db).UpdateAsync(member.Id, FromForm(member.Id, "bez-zmeny", newHash: null));

        Assert.Equal(hash, await StoredHashAsync(member.Id));
        Assert.Equal(2, await ValidTokensAsync(member.Id));
        Assert.Equal((2, 2), await PushRegistrationsAsync(member.Id));
    }

    /// <summary>A Blazor circuit keeps one context, so it may still track the hash from before the change.</summary>
    [Fact]
    public async Task UpdateAsync_ze_starsiho_kontextu_nevrati_puvodni_heslo()
    {
        var member = await SeedWithTokensAsync("dva-okruhy");
        await using var openPage = _fixture.NewContext();
        await openPage.Members.SingleAsync(m => m.Id == member.Id);

        await using var elsewhere = _fixture.NewContext();
        await CreateService(elsewhere).UpdateAsync(member.Id, FromForm(member.Id, "dva-okruhy", "new-hash"));
        await CreateService(openPage).UpdateAsync(member.Id, FromForm(member.Id, "dva-okruhy", null, "Upraveno"));

        Assert.Equal("new-hash", await StoredHashAsync(member.Id));
        await using var verify = _fixture.NewContext();
        Assert.Equal("Upraveno", (await verify.Members.SingleAsync(m => m.Id == member.Id)).Name);
    }

    [Fact]
    public async Task UpdateAsync_ktery_se_neulozi_necha_refresh_tokeny_i_upozorneni()
    {
        var member = await SeedWithTokensAsync("neulozeno");

        await using var db = _fixture.NewContext();
        await Assert.ThrowsAnyAsync<Exception>(() => CreateService(db).UpdateAsync(
            member.Id, FromForm(member.Id, "neulozeno", "new-hash", name: null!)));

        Assert.NotEqual("new-hash", await StoredHashAsync(member.Id));
        Assert.Equal(2, await ValidTokensAsync(member.Id));
        Assert.Equal((2, 2), await PushRegistrationsAsync(member.Id));
    }

    // ---------------------------------------------------------------- what a form does not carry

    /// <summary>
    /// The QR service reads the member from the same context, as in a Blazor circuit: a token kept only in the
    /// database would be read as missing there and replaced with a new one.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_necha_QR_token_v_databazi_i_v_kontextu()
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db, "ma-qr");
        var qr = new CostumeQrService(db, NullLogger<CostumeQrService>.Instance);
        var token = (await qr.GetOrCreateTokenAsync(member.Id)).Value;

        await CreateService(db).UpdateAsync(member.Id, FromForm(member.Id, "ma-qr", newHash: null));

        await using (var verify = _fixture.NewContext())
            Assert.Equal(token, (await verify.Members.SingleAsync(m => m.Id == member.Id)).CostumeQrToken);
        Assert.Equal(token, (await qr.GetOrCreateTokenAsync(member.Id)).Value);
    }

    [Fact]
    public async Task UpdateAsync_ze_starsiho_kontextu_neobnovi_smazaneho_clena()
    {
        await using var openPage = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(openPage, "smazany-jinde");
        await using (var elsewhere = _fixture.NewContext())
            ResultAssert.Ok(await CreateService(elsewhere).DeleteAsync(member.Id));

        await CreateService(openPage).UpdateAsync(member.Id, FromForm(member.Id, "smazany-jinde", newHash: null));

        await using var verify = _fixture.NewContext();
        Assert.NotNull((await verify.Members.IgnoreQueryFilters().SingleAsync(m => m.Id == member.Id)).DeletedAt);
    }

    [Fact]
    public async Task UpdateAsync_bez_nove_fotky_necha_drive_nahranou()
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db, "ma-fotku");
        db.Files.Add(new Dal.Entities.File
        {
            MemberId = member.Id, Path = "foto.jpg", FileExtension = ".jpg", ContentType = "image/jpeg",
        });
        await db.SaveChangesAsync();

        await CreateService(db).UpdateAsync(member.Id, FromForm(member.Id, "ma-fotku", newHash: null));

        await using var verify = _fixture.NewContext();
        Assert.Equal(member.Id, (await verify.Files.SingleAsync(f => f.Path == "foto.jpg")).MemberId);
    }

    [Fact]
    public async Task UpdateAsync_neexistujiciho_clena_hodi_EntityNotFoundException()
    {
        await using var db = _fixture.NewContext();

        await Assert.ThrowsAsync<EntityNotFoundException>(
            () => CreateService(db).UpdateAsync(999, TestData.Member()));
    }

    [Fact]
    public async Task ConnectGoogleCalendarAsync_ulozi_token_kalendar_a_cas_propojeni()
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db);
        var before = DateTime.UtcNow;

        await CreateService(db).ConnectGoogleCalendarAsync(member.Id, "token", "cal-id");

        await using var verify = _fixture.NewContext();
        var updated = await verify.Members.SingleAsync(m => m.Id == member.Id);
        Assert.Equal("token", updated.GoogleRefreshToken);
        Assert.Equal("cal-id", updated.GoogleCalendarId);
        Assert.InRange(updated.GoogleConnectedAt!.Value, before.AddSeconds(-5), DateTime.UtcNow.AddSeconds(5));
    }

    [Fact]
    public async Task DisconnectGoogleCalendarAsync_vycisti_vsechna_tri_pole()
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db);
        await CreateService(db).ConnectGoogleCalendarAsync(member.Id, "token", "cal-id");

        await CreateService(db).DisconnectGoogleCalendarAsync(member.Id);

        await using var verify = _fixture.NewContext();
        var updated = await verify.Members.SingleAsync(m => m.Id == member.Id);
        Assert.Null(updated.GoogleRefreshToken);
        Assert.Null(updated.GoogleCalendarId);
        Assert.Null(updated.GoogleConnectedAt);
    }

    [Fact]
    public async Task ConnectGoogleCalendarAsync_neexistujiciho_clena_hodi_EntityNotFoundException()
    {
        await using var db = _fixture.NewContext();

        await Assert.ThrowsAsync<EntityNotFoundException>(
            () => CreateService(db).ConnectGoogleCalendarAsync(999, "t", "c"));
    }

    // ---------------------------------------------------------------- zápis

    [Fact]
    public async Task CreateAsync_ulozi_clena_a_vrati_true()
    {
        await using var db = _fixture.NewContext();

        var created = await CreateService(db).CreateAsync(TestData.Member(login: "novy"));

        ResultAssert.Ok(created);
        await using var verify = _fixture.NewContext();
        Assert.NotNull(await verify.Members.SingleOrDefaultAsync(m => m.Login == "novy"));
    }

    [Fact]
    public async Task CreateAsync_pri_chybe_vrati_false_a_nepropusti_vyjimku()
    {
        await using var db = _fixture.NewContext();
        // Name je v modelu required — uložení musí selhat, ale služba chybu jen zaloguje.
        var invalid = TestData.Member();
        invalid.Name = null!;

        ResultAssert.Failed(await CreateService(db).CreateAsync(invalid));
    }

    // ---------------------------------------------------------------- role

    private async Task<Member> SeedWithRolesAsync(string login, params UserRole[] roles)
    {
        await using var db = _fixture.NewContext();
        var member = TestData.Member(login: login);
        member.Roles = roles.Select(r => new MemberRole { Role = r }).ToList();
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member;
    }

    private async Task<UserRole[]> RolesOfAsync(int memberId)
    {
        await using var verify = _fixture.NewContext();
        return await verify.MemberRoles.Where(r => r.MemberId == memberId)
            .Select(r => r.Role).OrderBy(r => r).ToArrayAsync();
    }

    [Fact]
    public async Task SetRolesAsync_prida_a_odebere_role_podle_seznamu()
    {
        await SeedWithRolesAsync("admin", UserRole.Admin);
        var member = await SeedWithRolesAsync("redaktor", UserRole.Admin);
        await using var db = _fixture.NewContext();

        ResultAssert.Ok(await CreateService(db).SetRolesAsync(member.Id, [UserRole.ContentManager]));

        Assert.Equal([UserRole.ContentManager], await RolesOfAsync(member.Id));
    }

    [Fact]
    public async Task SetRolesAsync_poslednimu_adminovi_admina_neodebere()
    {
        var admin = await SeedWithRolesAsync("admin", UserRole.Admin);
        await using var db = _fixture.NewContext();

        ResultAssert.Failed(await CreateService(db).SetRolesAsync(admin.Id, []), ResultErrorKind.Rejected);

        Assert.Equal([UserRole.Admin], await RolesOfAsync(admin.Id));
    }

    [Fact]
    public async Task SetRolesAsync_smazany_admin_se_jako_druhy_admin_nepocita()
    {
        var deleted = await SeedWithRolesAsync("byvaly", UserRole.Admin);
        var admin = await SeedWithRolesAsync("admin", UserRole.Admin);
        await using (var db = _fixture.NewContext())
            ResultAssert.Ok(await CreateService(db).DeleteAsync(deleted.Id));

        await using var setDb = _fixture.NewContext();
        ResultAssert.Failed(await CreateService(setDb).SetRolesAsync(admin.Id, []), ResultErrorKind.Rejected);
    }

    [Fact]
    public async Task SetRolesAsync_neexistujici_clen_vrati_NotFound()
    {
        await using var db = _fixture.NewContext();

        ResultAssert.Failed(await CreateService(db).SetRolesAsync(999, [UserRole.Admin]), ResultErrorKind.NotFound);
    }
}
