using Demizon.Common;
using Demizon.Core.Services.Member;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Integration;

/// <summary>Two password changes that both verified the same current password, each on its own connection.</summary>
public sealed class ConcurrentPasswordChangeTests : IDisposable
{
    private readonly FileDatabase _database = new();

    public void Dispose() => _database.Dispose();

    private static MemberService Service(DemizonContext db) => new(db, NullLogger<MemberService>.Instance);

    private async Task<int> SeedAsync()
    {
        await using var db = _database.NewContext();
        return (await TestData.SeedMemberAsync(db)).Id;
    }

    private async Task AddRegistrationsAsync(int memberId)
    {
        await using var db = _database.NewContext();
        db.RefreshTokens.Add(new RefreshToken
        {
            MemberId = memberId, TokenHash = Guid.NewGuid().ToString(), TokenPrefix = "prefix12", ExpiresAt = DateTime.UtcNow.AddDays(1),
        });
        db.DeviceTokens.Add(new DeviceToken { MemberId = memberId, Token = "fcm" });
        db.PushSubscriptions.Add(new PushSubscription { MemberId = memberId, Endpoint = "https://push.test/1", P256dh = "p", Auth = "a" });
        await db.SaveChangesAsync();
    }

    private async Task<(string Hash, int ValidTokens, int Devices, int Browsers)> StoredAsync(int memberId)
    {
        await using var db = _database.NewContext();
        return ((await db.Members.SingleAsync(m => m.Id == memberId)).PasswordHash,
            await db.RefreshTokens.CountAsync(t => !t.IsRevoked),
            await db.DeviceTokens.CountAsync(), await db.PushSubscriptions.CountAsync());
    }

    [Fact]
    public async Task Ze_dvou_zmen_se_stejnym_starym_heslem_projde_jen_prvni()
    {
        var id = await SeedAsync();
        await AddRegistrationsAsync(id);
        await using var firstDb = _database.NewContext();
        await using var secondDb = _database.NewContext();
        var verifiedByFirst = (await Service(firstDb).GetOneAsync(id)).PasswordHash;
        var verifiedBySecond = (await Service(secondDb).GetOneAsync(id)).PasswordHash;

        ResultAssert.Ok(await Service(firstDb).ChangePasswordAsync(id, verifiedByFirst, "prvni"));
        Assert.Equal(("prvni", 0, 0, 0), await StoredAsync(id));

        // The device of the first change registers again, the rejected one must not sign it out.
        await AddRegistrationsAsync(id);
        var second = await Service(secondDb).ChangePasswordAsync(id, verifiedBySecond, "druha");

        Assert.Equal((ResultErrorKind.Rejected, "Aktuální heslo je nesprávné."), (second.ErrorKind, second.Error));
        Assert.Equal(("prvni", 1, 1, 1), await StoredAsync(id));
    }

    /// <summary>The web form and the admin prove nothing, their change goes through whatever is stored.</summary>
    [Fact]
    public async Task Zmena_z_webu_projde_i_kdyz_heslo_mezitim_zmenil_nekdo_jiny()
    {
        var id = await SeedAsync();
        await using var circuit = _database.NewContext();
        await Service(circuit).GetOneAsync(id);
        await using (var api = _database.NewContext())
            ResultAssert.Ok(await Service(api).ChangePasswordAsync(id, (await Service(api).GetOneAsync(id)).PasswordHash, "api"));

        var form = TestData.Member();
        form.Id = id;
        form.PasswordHash = "web";
        await Service(circuit).UpdateAsync(id, form);

        Assert.Equal("web", (await StoredAsync(id)).Hash);
    }

    [Fact]
    public async Task Neexistujici_clen_je_NotFound()
    {
        await using var db = _database.NewContext();

        Assert.Equal(ResultErrorKind.NotFound, (await Service(db).ChangePasswordAsync(999, "x", "y")).ErrorKind);
    }

    /// <summary>Like the other writes, it never throws.</summary>
    [Fact]
    public async Task Selhani_databaze_je_neuspesny_vysledek()
    {
        var db = _database.NewContext();
        await db.DisposeAsync();

        Assert.Equal(ResultErrorKind.Failure, (await Service(db).ChangePasswordAsync(1, "x", "y")).ErrorKind);
    }
}
