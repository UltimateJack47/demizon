using Demizon.Common;
using Demizon.Core.Services.Announcement;
using Demizon.Core.Services.Member;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Integration;

/// <summary>
/// Oznámení nad souborovou SQLite: pravidla textu, řazení, přečtení včetně souběhu, kdo nečetl, bývalý člen a audit.
/// Oprávnění, stavové kódy a upozornění hlídá <c>AnnouncementsApiTests</c>.
/// </summary>
public sealed class AnnouncementServiceTests : IAsyncLifetime
{
    private readonly FileDatabase _database = new();
    private int _authorId;
    private int _memberId;

    public async Task InitializeAsync()
    {
        _authorId = await SeedMemberAsync("vudce", "Anna", "Zemanová");
        _memberId = await SeedMemberAsync("clen", "Petr", "Dvořák");
    }

    public Task DisposeAsync()
    {
        _database.Dispose();
        return Task.CompletedTask;
    }

    // -------------------------------------------------------------- pomůcky

    private static AnnouncementService Service(DemizonContext db) => new(db, NullLogger<AnnouncementService>.Instance);

    private static AnnouncementInput Input(string title = "Nadpis", string body = "Text", bool isPinned = false) =>
        new(title, body, isPinned);

    private async Task<int> SeedMemberAsync(string login, string name, string surname,
        bool isAttendanceVisible = true, bool isExternal = false)
    {
        await using var db = _database.NewContext();
        var member = TestData.Member(login, name, surname, isAttendanceVisible: isAttendanceVisible, isExternal: isExternal);
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member.Id;
    }

    private async Task DeleteMemberAsync(int id)
    {
        await using var db = _database.NewContext();
        ResultAssert.Ok(await new MemberService(db, NullLogger<MemberService>.Instance).DeleteAsync(id));
    }

    private async Task<int> CreateAsync(string title = "Nadpis", bool isPinned = false, DateTime? createdAt = null)
    {
        await using var db = _database.NewContext();
        var id = ResultAssert.Ok(await Service(db).CreateAsync(Input(title, isPinned: isPinned), _authorId));
        if (createdAt is { } time)
            await db.Announcements.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, time));
        return id;
    }

    private async Task<AnnouncementDetail?> GetAsync(int id, int? memberId = null)
    {
        await using var db = _database.NewContext();
        return await Service(db).GetAsync(id, memberId ?? _memberId);
    }

    private async Task<List<AnnouncementRead>> ReadsAsync(int memberId)
    {
        await using var db = _database.NewContext();
        return await db.AnnouncementReads.AsNoTracking().Where(r => r.MemberId == memberId).ToListAsync();
    }

    // --------------------------------------------------- AC-A1 zápis a pravidla

    [Fact]
    public async Task Oznameni_jde_zalozit_upravit_a_smazat()
    {
        await using var db = _database.NewContext();
        var service = Service(db);
        var before = DateTime.UtcNow;

        var id = ResultAssert.Ok(await service.CreateAsync(Input(" Zájezd ", "\nOdjezd v 8.\n\nPasy s sebou.\n", true), _authorId));

        var created = (await GetAsync(id))!;
        Assert.Equal(("Zájezd", "Odjezd v 8.\n\nPasy s sebou.", true, "Anna Zemanová"),
            (created.Title, created.Body, created.IsPinned, created.AuthorName));
        Assert.InRange(created.CreatedAt, before, DateTime.UtcNow);
        Assert.Equal(DateTimeKind.Utc, created.CreatedAt.Kind);
        Assert.Null(created.UpdatedAt);

        ResultAssert.Ok(await service.UpdateAsync(id, Input("Zájezd", "Odjezd v 9.")));

        var updated = (await GetAsync(id))!;
        Assert.Equal(("Zájezd", "Odjezd v 9.", false), (updated.Title, updated.Body, updated.IsPinned));
        Assert.Equal(created.CreatedAt, updated.CreatedAt);
        Assert.InRange(updated.UpdatedAt!.Value, created.CreatedAt, DateTime.UtcNow);
        Assert.Equal(DateTimeKind.Utc, updated.UpdatedAt.Value.Kind);

        ResultAssert.Ok(await service.DeleteAsync(id));

        Assert.Null(await GetAsync(id));
        Assert.Empty(await ReadsAsync(_authorId));
    }

    public static TheoryData<string, string, string> InvalidInputs => new()
    {
        { "", "Text", "Nadpis je povinný." },
        { "  ", "Text", "Nadpis je povinný." },
        { new string('a', 101), "Text", "Nadpis může mít nejvýš 100 znaků." },
        { "Nadpis", "", "Text je povinný." },
        { "Nadpis", " \n ", "Text je povinný." },
        { "Nadpis", new string('a', 4001), "Text může mít nejvýš 4000 znaků." },
    };

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public async Task Neplatny_nadpis_nebo_text_se_odmitne_a_nic_nezmeni(string title, string body, string error)
    {
        var id = await CreateAsync("Původní");
        await using var db = _database.NewContext();

        var created = await Service(db).CreateAsync(Input(title, body), _authorId);
        var updated = await Service(db).UpdateAsync(id, Input(title, body));

        ResultAssert.Failed(created, ResultErrorKind.Rejected);
        ResultAssert.Failed(updated, ResultErrorKind.Rejected);
        Assert.Equal((error, error), (created.Error, updated.Error));
        await using var verify = _database.NewContext();
        Assert.Equal("Původní", (await verify.Announcements.SingleAsync()).Title);
    }

    [Fact]
    public async Task Nejdelsi_povoleny_nadpis_a_text_projdou()
    {
        await using var db = _database.NewContext();

        var id = ResultAssert.Ok(await Service(db).CreateAsync(
            Input($" {new string('a', 100)} ", $"{new string('b', 4000)}\n"), _authorId));

        var stored = (await GetAsync(id))!;
        Assert.Equal((100, 4000), (stored.Title.Length, stored.Body.Length));
    }

    [Fact]
    public async Task Neexistujici_oznameni_je_NotFound()
    {
        await using var db = _database.NewContext();
        var service = Service(db);

        Assert.Null(await service.GetAsync(99, _memberId));
        Assert.Null(await service.GetReadersAsync(99));
        ResultAssert.Failed(await service.UpdateAsync(99, Input()), ResultErrorKind.NotFound);
        ResultAssert.Failed(await service.DeleteAsync(99), ResultErrorKind.NotFound);
        ResultAssert.Failed(await service.MarkReadAsync(99, _memberId), ResultErrorKind.NotFound);
    }

    /// <summary>Připnutí ani uložení beze změny členům „upraveno“ neukáže.</summary>
    [Fact]
    public async Task Upraveno_se_ukaze_jen_po_zmene_textu()
    {
        var id = await CreateAsync();
        await using var db = _database.NewContext();

        ResultAssert.Ok(await Service(db).UpdateAsync(id, Input(isPinned: true)));

        var pinned = (await GetAsync(id))!;
        Assert.True(pinned.IsPinned);
        Assert.Null(pinned.UpdatedAt);
    }

    /// <summary>Okruh webu drží jeden kontext hodiny a oznámení mezitím mění i ostatní.</summary>
    [Fact]
    public async Task Dlouho_zijici_kontext_vidi_a_prepise_cizi_zmenu()
    {
        await using var circuit = _database.NewContext();
        var service = Service(circuit);
        var id = ResultAssert.Ok(await service.CreateAsync(Input("Původní"), _authorId));
        ResultAssert.Ok(await service.UpdateAsync(id, Input("Moje")));
        await using (var other = _database.NewContext())
            ResultAssert.Ok(await Service(other).UpdateAsync(id, Input("Cizí")));

        Assert.Equal("Cizí", (await service.GetAsync(id, _memberId))!.Title);
        ResultAssert.Ok(await service.UpdateAsync(id, Input("Moje")));

        Assert.Equal("Moje", (await GetAsync(id))!.Title);
        Assert.Empty(circuit.ChangeTracker.Entries<Announcement>());
        Assert.Empty(circuit.ChangeTracker.Entries<AnnouncementRead>());
    }

    [Fact]
    public async Task Selhani_zapisu_vrati_chybu_a_nenecha_nic_v_kontextu()
    {
        var id = await CreateAsync("Původní");
        var failure = new FailSaveInterceptor();
        await using var db = _database.NewContext(failure);
        var service = Service(db);

        ResultAssert.Failed(await service.CreateAsync(Input("Nové"), _authorId), ResultErrorKind.Failure);
        ResultAssert.Failed(await service.UpdateAsync(id, Input("Změna")), ResultErrorKind.Failure);
        ResultAssert.Failed(await service.DeleteAsync(id), ResultErrorKind.Failure);
        failure.Fail = false;
        await db.SaveChangesAsync();

        await using var verify = _database.NewContext();
        Assert.Equal("Původní", (await verify.Announcements.SingleAsync()).Title);
    }

    // ------------------------------------------------ AC-A2 seznam a bývalý člen

    [Fact]
    public async Task Seznam_ma_pripnuta_nahore_pak_od_nejnovejsiho()
    {
        var day = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        await CreateAsync("Připnuté staré", isPinned: true, createdAt: day.AddDays(-9));
        await CreateAsync("Nejnovější", createdAt: day.AddDays(2));
        await CreateAsync("Připnuté nové", isPinned: true, createdAt: day.AddDays(-8));
        await CreateAsync("Stejný čas 1", createdAt: day);
        await CreateAsync("Stejný čas 2", createdAt: day);

        await using var db = _database.NewContext();
        var list = await Service(db).GetListAsync(_memberId);

        Assert.Equal(["Připnuté nové", "Připnuté staré", "Nejnovější", "Stejný čas 2", "Stejný čas 1"],
            list.Select(a => a.Title));
        Assert.All(list, a => Assert.Equal(DateTimeKind.Utc, a.CreatedAt.Kind));
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Seznam_nese_nejvys_200_znaku_textu()
    {
        await using var db = _database.NewContext();
        var service = Service(db);
        ResultAssert.Ok(await service.CreateAsync(Input("Dlouhé", new string('a', 200) + "b"), _authorId));
        ResultAssert.Ok(await service.CreateAsync(Input("Krátké", "Text"), _authorId));

        var previews = (await service.GetListAsync(_memberId)).ToDictionary(a => a.Title, a => a.Preview);

        Assert.Equal(new string('a', 200), previews["Dlouhé"]);
        Assert.Equal("Text", previews["Krátké"]);
    }

    [Fact]
    public async Task Precteno_plati_jen_pro_toho_kdo_cetl()
    {
        var (first, second) = (await CreateAsync("První"), await CreateAsync("Druhé"));
        var other = await SeedMemberAsync("jiny", "Eva", "Malá");
        await using var db = _database.NewContext();
        var service = Service(db);

        ResultAssert.Ok(await service.MarkReadAsync(first, _memberId));

        Assert.Equal([(second, false), (first, true)], (await service.GetListAsync(_memberId)).Select(a => (a.Id, a.IsRead)));
        Assert.True((await service.GetAsync(first, _memberId))!.IsRead);
        Assert.False((await service.GetAsync(second, _memberId))!.IsRead);
        Assert.All(await service.GetListAsync(other), a => Assert.False(a.IsRead));
        Assert.Equal((1, 2), (await service.CountUnreadAsync(_memberId), await service.CountUnreadAsync(other)));
    }

    [Fact]
    public async Task Oznameni_byvaleho_clena_zustane_bez_jmena_autora()
    {
        var id = await CreateAsync("Odkaz");
        await DeleteMemberAsync(_authorId);

        await using var db = _database.NewContext();
        var listed = Assert.Single(await Service(db).GetListAsync(_memberId));

        Assert.Equal(("Odkaz", null), (listed.Title, listed.AuthorName));
        Assert.Null((await GetAsync(id))!.AuthorName);
    }

    // ------------------------------------------------------------ AC-A3 přečtení

    [Fact]
    public async Task Autor_ma_sve_oznameni_rovnou_prectene()
    {
        var id = await CreateAsync();

        Assert.True((await GetAsync(id, _authorId))!.IsRead);
        Assert.False((await GetAsync(id, _memberId))!.IsRead);
        await using var db = _database.NewContext();
        Assert.Equal(0, await Service(db).CountUnreadAsync(_authorId));
    }

    [Fact]
    public async Task Opakovane_oznaceni_necha_jeden_radek_s_prvnim_casem()
    {
        var id = await CreateAsync();
        await using var db = _database.NewContext();
        var service = Service(db);

        ResultAssert.Ok(await service.MarkReadAsync(id, _memberId));
        var first = Assert.Single(await ReadsAsync(_memberId)).ReadAt;
        ResultAssert.Ok(await service.MarkReadAsync(id, _memberId));
        ResultAssert.Ok(await service.MarkAllReadAsync(_memberId));

        Assert.Equal(first, Assert.Single(await ReadsAsync(_memberId)).ReadAt);
        Assert.InRange(first, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow);
    }

    /// <summary>Druhé zařízení oznámení označí přesně mezi kontrolou a zápisem prvního.</summary>
    [Fact]
    public async Task Soubezne_oznaceni_projde_a_kontext_jde_dal_pouzivat()
    {
        var id = await CreateAsync();
        await using var db = _database.NewContext(new AfterQueryInterceptor(
            sql => sql.Contains("\"Announcements\""), async () =>
            {
                await using var other = _database.NewContext();
                ResultAssert.Ok(await Service(other).MarkReadAsync(id, _memberId));
            }));

        ResultAssert.Ok(await Service(db).MarkReadAsync(id, _memberId));

        Assert.Single(await ReadsAsync(_memberId));
        Assert.Empty(db.ChangeTracker.Entries());
        ResultAssert.Ok(await Service(db).UpdateAsync(id, Input("Další zápis")));
    }

    [Fact]
    public async Task Mnoho_soubeznych_oznaceni_skonci_jednim_radkem()
    {
        var id = await CreateAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(async () =>
        {
            await using var db = _database.NewContext();
            return i % 2 == 0
                ? await Service(db).MarkReadAsync(id, _memberId)
                : await Service(db).MarkAllReadAsync(_memberId);
        })));

        Assert.All(results, ResultAssert.Ok);
        Assert.Single(await ReadsAsync(_memberId));
    }

    [Fact]
    public async Task Oznacit_vse_doplni_jen_neprectena_a_jen_prihlasenemu()
    {
        var first = await CreateAsync("První");
        var second = await CreateAsync("Druhé");
        await SeedMemberAsync("jiny", "Eva", "Malá");
        await using var db = _database.NewContext();
        var service = Service(db);
        ResultAssert.Ok(await service.MarkReadAsync(first, _memberId));

        ResultAssert.Ok(await service.MarkAllReadAsync(_memberId));

        Assert.Equal([first, second], (await ReadsAsync(_memberId)).Select(r => r.AnnouncementId).Order());
        Assert.Equal(0, await service.CountUnreadAsync(_memberId));
        Assert.Equal(4, await db.AnnouncementReads.CountAsync()); // dvě čtení člena a dvě autora
    }

    [Fact]
    public async Task Uprava_precteni_nemeni()
    {
        var id = await CreateAsync();
        await using var db = _database.NewContext();
        var service = Service(db);
        ResultAssert.Ok(await service.MarkReadAsync(id, _memberId));

        ResultAssert.Ok(await service.UpdateAsync(id, Input("Opravený nadpis")));

        Assert.True((await service.GetAsync(id, _memberId))!.IsRead);
        Assert.Equal(0, await service.CountUnreadAsync(_memberId));
    }

    // ----------------------------------------------------------- AC-A4 kdo nečetl

    [Fact]
    public async Task Kdo_necetl_pocita_soucasne_cleny_bez_externistu_vcetne_skrytych()
    {
        var hidden = await SeedMemberAsync("skryty", "Jan", "Čech", isAttendanceVisible: false);
        var chalupa = await SeedMemberAsync("chalupa", "Karel", "Chalupa");
        var cyril = await SeedMemberAsync("cyril", "Ota", "Cyril");
        var external = await SeedMemberAsync("externi", "Ivo", "Externí", isExternal: true);
        var externalReader = await SeedMemberAsync("externi2", "Iva", "Externí", isExternal: true);
        var former = await SeedMemberAsync("byvaly", "Bob", "Bývalý");
        var formerReader = await SeedMemberAsync("byvaly2", "Bára", "Bývalá");
        var id = await CreateAsync();
        await CreateAsync("Jiné oznámení");

        await using var db = _database.NewContext();
        var service = Service(db);
        foreach (var reader in new[] { _memberId, externalReader, formerReader })
            ResultAssert.Ok(await service.MarkReadAsync(id, reader));
        await DeleteMemberAsync(former);
        await DeleteMemberAsync(formerReader);
        var joinedLater = await SeedMemberAsync("novy", "Adam", "Nový");

        var readers = (await service.GetReadersAsync(id))!;

        Assert.Equal(2, readers.ReadCount); // člen a autor
        Assert.Equal(
        [
            new AnnouncementMember(cyril, "Ota Cyril"),
            new AnnouncementMember(hidden, "Jan Čech"),
            new AnnouncementMember(chalupa, "Karel Chalupa"),
            new AnnouncementMember(joinedLater, "Adam Nový"),
        ], readers.Unread);
        Assert.DoesNotContain(readers.Unread, m => m.MemberId == external);
        Assert.Equal(2, await service.CountUnreadAsync(joinedLater));
        Assert.All(await service.GetListAsync(joinedLater), a => Assert.False(a.IsRead));
    }

    // ---------------------------------------------------------------- AC-A8 audit

    [Fact]
    public async Task Oznameni_se_audituje_a_precteni_ne()
    {
        await using var db = _database.NewContext();
        var service = Service(db);
        var id = ResultAssert.Ok(await service.CreateAsync(Input(), _authorId));
        ResultAssert.Ok(await service.MarkReadAsync(id, _memberId));
        ResultAssert.Ok(await service.UpdateAsync(id, Input("Nový nadpis")));
        ResultAssert.Ok(await service.DeleteAsync(id));

        await using var verify = _database.NewContext();
        var audit = await verify.AuditLogs.Where(a => a.EntityType.StartsWith("Announcement")).OrderBy(a => a.Id).ToListAsync();

        Assert.Equal(
            [("Announcement", "Added"), ("Announcement", "Modified"), ("Announcement", "Deleted")],
            audit.Select(a => (a.EntityType, a.Action)));
        Assert.All(audit, a => Assert.Equal(id.ToString(), a.EntityId));
    }

    // -------------------------------------------------------------------- schéma

    [Fact]
    public async Task Opravdove_smazani_clena_oznameni_necha_a_jeho_cteni_smaze()
    {
        var id = await CreateAsync();
        await using var db = _database.NewContext();
        ResultAssert.Ok(await Service(db).MarkReadAsync(id, _memberId));

        await db.Members.Where(m => m.Id == _authorId || m.Id == _memberId).ExecuteDeleteAsync();

        Assert.Null((await db.Announcements.AsNoTracking().SingleAsync()).CreatedById);
        Assert.Empty(await db.AnnouncementReads.ToListAsync());
    }
}
