using System.Data.Common;
using Demizon.Common;
using Demizon.Common.Configuration;
using Demizon.Core.Services.FileUpload;
using Demizon.Core.Services.Member;
using Demizon.Core.Services.Storage;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Integration;

/// <summary>Akceptační kritéria z <c>docs/features/profilovky/README.md</c>, část služby.</summary>
public class MemberPhotoServiceTests : IAsyncDisposable
{
    private readonly DatabaseFixture _fixture = new();
    private readonly UploadSettings _settings = new();

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private MemberPhotoService Service(DemizonContext db)
    {
        var options = new StubOptionsSnapshot<UploadSettings>(_settings);
        return new MemberPhotoService(db, new FileUploadService(options, new StorageQuotaService(db, options)),
            NullLogger<MemberPhotoService>.Instance);
    }

    private async Task<int> SeedMemberAsync(string login = "tester", UserRole? role = null)
    {
        await using var db = _fixture.NewContext();
        var member = TestData.Member(login: login, role: role);
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member.Id;
    }

    /// <summary>Fotka uložená mimo službu, jako to dřív dělal formulář člena.</summary>
    private async Task<int> SeedPhotoAsync(int memberId, bool isPublic)
    {
        await using var db = _fixture.NewContext();
        var file = TestData.StoredFile();
        file.MemberId = memberId;
        file.IsPublic = isPublic;
        file.Data = [1];
        db.Files.Add(file);
        await db.SaveChangesAsync();
        return file.Id;
    }

    private async Task<List<int>> StoredIdsAsync()
    {
        await using var db = _fixture.NewContext();
        return await db.Files.Select(f => f.Id).Order().ToListAsync();
    }

    private static FileUploadRequest Jpeg() => Upload(CostumeTestData.Jpeg().ToArray());

    private static FileUploadRequest Upload(byte[] bytes) => new()
    {
        Stream = new MemoryStream(bytes), FileName = "foto", FileExtension = ".jpg", ContentType = "image/jpeg",
        FileSize = bytes.Length,
    };

    // ---------------------------------------------------------------- výběr

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Prihlaseny_vidi_interni_pak_verejnou_a_verejnost_jen_verejnou(bool hasInternal, bool hasPublic)
    {
        var member = await SeedMemberAsync();
        int? internalId = hasInternal ? await SeedPhotoAsync(member, isPublic: false) : null;
        int? publicId = hasPublic ? await SeedPhotoAsync(member, isPublic: true) : null;

        await using var db = _fixture.NewContext();
        var photos = await Service(db).GetAsync(member);
        var forPublic = await Service(db).GetPublicIdsAsync();

        Assert.Equal(new MemberPhotoIds(internalId, publicId), photos);
        Assert.Equal(internalId ?? publicId, photos.ForSignedIn);
        Assert.Equal(publicId, forPublic.TryGetValue(member, out var id) ? id : null);
    }

    [Fact]
    public async Task Z_vice_starsich_fotek_se_bere_nejnovejsi()
    {
        var member = await SeedMemberAsync();
        await SeedPhotoAsync(member, isPublic: true);
        var newest = await SeedPhotoAsync(member, isPublic: true);

        await using var db = _fixture.NewContext();

        Assert.Equal(newest, (await Service(db).GetAsync(member)).PublicId);
        Assert.Equal(newest, (await Service(db).GetPublicIdsAsync())[member]);
    }

    /// <summary>AC-7.</summary>
    [Fact]
    public async Task Vyber_fotek_necte_data_obrazku()
    {
        var member = await SeedMemberAsync();
        await SeedPhotoAsync(member, isPublic: true);
        var log = new CommandLog();

        await using var db = _fixture.NewContext(log);
        await Service(db).GetAsync(member);
        await Service(db).GetPublicIdsAsync();

        Assert.Equal(2, log.Commands.Count);
        Assert.All(log.Commands, sql =>
        {
            var selected = sql[..sql.IndexOf("FROM", StringComparison.Ordinal)];
            Assert.DoesNotContain("Data", selected);
        });
        Assert.Empty(db.ChangeTracker.Entries<Dal.Entities.File>());
    }

    // ---------------------------------------------------------------- výměna

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SetAsync_nahradi_vsechny_fotky_tehoz_druhu_a_ostatni_necha(bool isPublic)
    {
        var member = await SeedMemberAsync();
        var other = await SeedMemberAsync("jiny");
        await SeedPhotoAsync(member, isPublic);
        await SeedPhotoAsync(member, isPublic);
        var otherKind = await SeedPhotoAsync(member, !isPublic);
        var otherMember = await SeedPhotoAsync(other, isPublic);

        await using var db = _fixture.NewContext();
        var saved = ResultAssert.Ok(await Service(db).SetAsync(member, isPublic, Jpeg(), member));

        Assert.Equal([otherKind, otherMember, saved], await StoredIdsAsync());
        await using var verify = _fixture.NewContext();
        var photo = await verify.Files.SingleAsync(f => f.Id == saved);
        Assert.Equal((member, isPublic), (photo.MemberId, photo.IsPublic));
        Assert.NotEmpty(photo.Data!);
        Assert.NotEmpty(photo.ThumbnailData!);
    }

    /// <summary>Kontext žije v Blazoru celý okruh, takže další výměna jde přes ten samý.</summary>
    [Fact]
    public async Task Opakovana_vymena_v_jednom_kontextu_necha_jen_posledni()
    {
        var member = await SeedMemberAsync();
        await using var db = _fixture.NewContext();

        ResultAssert.Ok(await Service(db).SetAsync(member, true, Jpeg(), member));
        ResultAssert.Ok(await Service(db).RemoveAsync(member, true, member));
        ResultAssert.Ok(await Service(db).SetAsync(member, true, Jpeg(), member));
        var last = ResultAssert.Ok(await Service(db).SetAsync(member, true, Jpeg(), member));

        Assert.Equal([last], await StoredIdsAsync());
    }

    [Fact]
    public async Task Kdyz_se_nova_neulozi_stara_zustane()
    {
        var member = await SeedMemberAsync();
        var old = await SeedPhotoAsync(member, isPublic: true);
        await using var db = _fixture.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_insert BEFORE INSERT ON Files BEGIN SELECT RAISE(ABORT, 'simulated'); END;");

        ResultAssert.Failed(await Service(db).SetAsync(member, true, Jpeg(), member), ResultErrorKind.Failure);

        Assert.Equal([old], await StoredIdsAsync());
        Assert.False(db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task Neplatny_nebo_velky_soubor_odmitne_s_duvodem_a_stara_zustane()
    {
        var member = await SeedMemberAsync();
        var old = await SeedPhotoAsync(member, isPublic: false);
        await using var db = _fixture.NewContext();

        var notImage = await Service(db).SetAsync(member, false, Upload("text"u8.ToArray()), member);
        _settings.MaxFileBytes = 10;
        var tooBig = await Service(db).SetAsync(member, false, Jpeg(), member);

        ResultAssert.Failed(notImage, ResultErrorKind.Rejected);
        Assert.Equal("Soubor není platný obrázek.", notImage.Error);
        ResultAssert.Failed(tooBig, ResultErrorKind.Rejected);
        Assert.Contains("přesahuje limit", tooBig.Error);
        Assert.Equal([old], await StoredIdsAsync());
    }

    // ---------------------------------------------------------------- odebrání

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RemoveAsync_smaze_vsechny_tehoz_druhu_a_druhou_necha(bool isPublic)
    {
        var member = await SeedMemberAsync();
        await SeedPhotoAsync(member, isPublic);
        await SeedPhotoAsync(member, isPublic);
        var otherKind = await SeedPhotoAsync(member, !isPublic);

        await using var db = _fixture.NewContext();
        ResultAssert.Ok(await Service(db).RemoveAsync(member, isPublic, member));

        Assert.Equal([otherKind], await StoredIdsAsync());
    }

    // ---------------------------------------------------------------- oprávnění

    [Fact]
    public async Task Admin_smi_zmenit_cizi_fotku()
    {
        var member = await SeedMemberAsync();
        var admin = await SeedMemberAsync("admin", UserRole.Admin);
        await using var db = _fixture.NewContext();

        ResultAssert.Ok(await Service(db).SetAsync(member, true, Jpeg(), admin));
        ResultAssert.Ok(await Service(db).RemoveAsync(member, true, admin));

        Assert.Empty(await StoredIdsAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UserRole.ContentManager)]
    [InlineData(UserRole.Leader)]
    public async Task Jiny_clen_cizi_fotku_nezmeni(UserRole? role)
    {
        var member = await SeedMemberAsync();
        var stranger = await SeedMemberAsync("cizi", role);
        var photo = await SeedPhotoAsync(member, isPublic: true);
        await using var db = _fixture.NewContext();

        ResultAssert.Failed(await Service(db).SetAsync(member, true, Jpeg(), stranger), ResultErrorKind.Rejected);
        ResultAssert.Failed(await Service(db).RemoveAsync(member, true, stranger), ResultErrorKind.Rejected);

        Assert.Equal([photo], await StoredIdsAsync());
    }

    /// <summary>Stránka zůstala otevřená, ale mezitím člen o roli přišel.</summary>
    [Fact]
    public async Task Odebrana_role_admina_plati_hned()
    {
        var member = await SeedMemberAsync();
        var admin = await SeedMemberAsync("admin", UserRole.Admin);
        await using var db = _fixture.NewContext();
        await db.Members.Include(m => m.Roles).LoadAsync();
        await using (var elsewhere = _fixture.NewContext())
            await elsewhere.MemberRoles.ExecuteDeleteAsync();

        ResultAssert.Failed(await Service(db).SetAsync(member, true, Jpeg(), admin), ResultErrorKind.Rejected);
    }

    [Fact]
    public async Task Neexistujici_clen_je_NotFound()
    {
        var admin = await SeedMemberAsync("admin", UserRole.Admin);
        await using var db = _fixture.NewContext();

        ResultAssert.Failed(await Service(db).SetAsync(999, true, Jpeg(), admin), ResultErrorKind.NotFound);
        ResultAssert.Failed(await Service(db).RemoveAsync(999, true, admin), ResultErrorKind.NotFound);
    }

    private sealed class CommandLog : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Commands.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}
