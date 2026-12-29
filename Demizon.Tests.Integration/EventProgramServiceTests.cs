using Demizon.Common;
using Demizon.Core.Services.Dance;
using Demizon.Core.Services.Event;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Integration;

/// <summary>
/// Program vystoupení nad souborovou SQLite: uložení celého seznamu, verze, souběh a co s programem udělá
/// změna katalogu tanců.
/// </summary>
public sealed class EventProgramServiceTests : IAsyncLifetime
{
    private readonly FileDatabase _database = new();
    private int _eventId;
    private int _danceId;

    public async Task InitializeAsync()
    {
        await using var db = _database.NewContext();
        var ev = TestData.Event();
        var dance = new Dance { Name = "Verbuňk" };
        db.AddRange(ev, dance);
        await db.SaveChangesAsync();
        (_eventId, _danceId) = (ev.Id, dance.Id);
    }

    public Task DisposeAsync()
    {
        _database.Dispose();
        return Task.CompletedTask;
    }

    // -------------------------------------------------------------- pomůcky

    private static EventProgramService Programs(DemizonContext db) => new(db, NullLogger<EventProgramService>.Instance);

    private static DanceService Dances(DemizonContext db) => new(db, NullLogger<DanceService>.Instance);

    private static EventProgramEntry Text(string title, int? minutes = null, string? note = null) =>
        new(EventProgramItemKind.Text, null, title, note, minutes);

    private static EventProgramEntry Heading(string title, int? minutes = null) =>
        new(EventProgramItemKind.Heading, null, title, null, minutes);

    private EventProgramEntry Dance(int? minutes = null) =>
        new(EventProgramItemKind.Dance, _danceId, "", null, minutes);

    private async Task<EventProgram> StoredAsync()
    {
        await using var db = _database.NewContext();
        return (await Programs(db).GetAsync(_eventId))!;
    }

    private async Task<EventProgram> SaveAsync(params EventProgramEntry[] items)
    {
        await using var db = _database.NewContext();
        return ResultAssert.Ok(await Programs(db).SaveAsync(_eventId, (await StoredAsync()).Version, items));
    }

    private static string[] Titles(EventProgram program) => program.Items.Select(i => i.Title).ToArray();

    // -------------------------------------------------- AC-B5 akce ke zkopírování

    [Fact]
    public async Task Ke_zkopirovani_nabidne_jen_jine_akce_s_programem_od_nejnovejsi()
    {
        await using var db = _database.NewContext();
        var older = TestData.Event("Starší");
        older.DateFrom = new DateTime(2024, 5, 1, 18, 0, 0);
        var newer = TestData.Event("Novější");
        newer.DateFrom = new DateTime(2025, 5, 1, 18, 0, 0);
        db.AddRange(older, newer, TestData.Event("Bez programu"));
        await db.SaveChangesAsync();
        foreach (var id in new[] { _eventId, older.Id, newer.Id })
            ResultAssert.Ok(await Programs(db).SaveAsync(id, (await Programs(db).GetAsync(id))!.Version, [Text("Slovo")]));

        Assert.Equal(
            [new EventWithProgram(newer.Id, "Novější", newer.DateFrom), new(older.Id, "Starší", older.DateFrom)],
            await Programs(db).GetOtherEventsWithProgramAsync(_eventId));
    }

    // -------------------------------------------------- AC-A1 uložení a čtení

    [Fact]
    public async Task Program_se_ulozi_a_nacte_ve_stejnem_poradi_se_vsemi_poli()
    {
        EventProgramEntry[] items =
        [
            Heading("Sobota 14:00, náměstí"),
            new(EventProgramItemKind.Text, null, "  Příchod ", " od kostela ", 3),
            new(EventProgramItemKind.Dance, _danceId, "co poslal klient", "sólo Petr", 5),
            Text("Slovo"),
        ];

        var saved = await SaveAsync(items);

        EventProgramEntry[] expected =
        [
            Heading("Sobota 14:00, náměstí"),
            new(EventProgramItemKind.Text, null, "Příchod", "od kostela", 3),
            new(EventProgramItemKind.Dance, _danceId, "Verbuňk", "sólo Petr", 5),
            Text("Slovo"),
        ];
        Assert.Equal(expected, saved.Items);
        var stored = await StoredAsync();
        Assert.Equal(expected, stored.Items);
        Assert.Equal(saved.Version, stored.Version);

        await using var db = _database.NewContext();
        Assert.Equal([0, 1, 2, 3], await db.EventProgramItems.OrderBy(i => i.Id).Select(i => i.Position).ToListAsync());
    }

    [Fact]
    public async Task Ulozeni_nahradi_cely_seznam_a_cizi_program_necha()
    {
        int otherId;
        await using (var db = _database.NewContext())
        {
            var other = TestData.Event("Jiná akce");
            db.Events.Add(other);
            await db.SaveChangesAsync();
            otherId = other.Id;
            var empty = (await Programs(db).GetAsync(otherId))!;
            ResultAssert.Ok(await Programs(db).SaveAsync(otherId, empty.Version, [Text("Cizí")]));
        }

        await SaveAsync(Text("Jedna"), Text("Dva"));

        Assert.Equal(["Tři"], Titles(await SaveAsync(Text("Tři"))));
        Assert.Empty((await SaveAsync()).Items);
        await using var verify = _database.NewContext();
        Assert.Equal(["Cizí"], Titles((await Programs(verify).GetAsync(otherId))!));
    }

    [Fact]
    public async Task Pri_chybe_ulozeni_zustane_puvodni_program()
    {
        var original = await SaveAsync(Text("Původní"));
        var failure = new FailSaveInterceptor();
        await using var db = _database.NewContext(failure);

        ResultAssert.Failed(
            await Programs(db).SaveAsync(_eventId, original.Version, [Text("Nový")]), ResultErrorKind.Failure);

        // Stejný okruh ukládá dál něco jiného, neuložený program se nesmí přidat.
        failure.Fail = false;
        db.Dances.Add(new Dance { Name = "Jiný tanec" });
        await db.SaveChangesAsync();
        var stored = await StoredAsync();
        Assert.Equal(["Původní"], Titles(stored));
        Assert.Equal(original.Version, stored.Version);
    }

    [Fact]
    public async Task Neexistujici_akce()
    {
        await using var db = _database.NewContext();

        Assert.Null(await Programs(db).GetAsync(999));
        ResultAssert.Failed(
            await Programs(db).SaveAsync(999, (await StoredAsync()).Version, [Text("A")]), ResultErrorKind.NotFound);
    }

    // --------------------------------------------------------- AC-A2 pravidla

    public static TheoryData<EventProgramEntry, string> InvalidItems() => new()
    {
        { Text(""), "Položka 2: chybí název." },
        { Text("   "), "Položka 2: chybí název." },
        { Heading(" "), "Položka 2: chybí název." },
        { Text(new string('x', 201)), "Položka 2: název může mít nejvýš 200 znaků." },
        { Text("A", note: new string('x', 501)), "Položka 2: poznámka může mít nejvýš 500 znaků." },
        { Text("A", 0), "Položka 2: minuty musí být od 1 do 600." },
        { Text("A", 601), "Položka 2: minuty musí být od 1 do 600." },
        { Heading("A", 5), "Položka 2: nadpis nemá minuty." },
        { new(EventProgramItemKind.Dance, 999, "A", null, null), "Položka 2: tanec v katalogu není." },
        { new(EventProgramItemKind.Dance, null, "A", null, null), "Položka 2: tanec v katalogu není." },
    };

    [Theory]
    [MemberData(nameof(InvalidItems))]
    public async Task Neplatna_polozka_se_odmitne_a_program_zustane(EventProgramEntry item, string error)
    {
        var original = await SaveAsync(Text("Původní"));
        await using var db = _database.NewContext();

        var result = await Programs(db).SaveAsync(_eventId, original.Version, [Text("V pořádku"), item]);

        ResultAssert.Failed(result, ResultErrorKind.Rejected);
        Assert.Equal(error, result.Error);
        Assert.Equal(original.Version, (await StoredAsync()).Version);
    }

    [Fact]
    public async Task Hranicni_hodnoty_projdou_a_201_polozek_ne()
    {
        var full = Enumerable.Range(0, 200)
            .Select(i => Text(new string('x', 200), i % 2 == 0 ? 1 : 600, new string('n', 500)))
            .ToArray();
        var saved = await SaveAsync(full);
        Assert.Equal(200, saved.Items.Count);

        await using var db = _database.NewContext();
        var result = await Programs(db).SaveAsync(_eventId, saved.Version, [.. full, Text("navíc")]);

        ResultAssert.Failed(result, ResultErrorKind.Rejected);
        Assert.Equal("Program může mít nejvýš 200 položek.", result.Error);
    }

    // ---------------------------------------------------------- AC-A3 souběh

    /// <summary>
    /// Druhé uložení se pustí přesně mezi čtením verze a zápisem prvního. Kdyby verze neležela pod zápisovým
    /// zámkem, druhé by v té mezeře doběhlo a první by ho přepsalo.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ze_dvou_soubeznych_ulozeni_se_stejnou_verzi_uspeje_jedno(bool emptyProgram)
    {
        if (!emptyProgram)
            await SaveAsync(Text("Původní"));
        var version = (await StoredAsync()).Version;

        Task<Result<EventProgram>>? second = null;
        var finishedInGap = false;
        await using var firstDb = _database.NewContext(new AfterQueryInterceptor(
            sql => sql.Contains("FROM \"EventProgramItems\""),
            async () =>
            {
                second = Task.Run(async () =>
                {
                    await using var secondDb = _database.NewContext();
                    return await Programs(secondDb).SaveAsync(_eventId, version, [Text("Druhý")]);
                });
                finishedInGap = await Task.WhenAny(second, Task.Delay(1000)) == second;
            }));

        var first = await Programs(firstDb).SaveAsync(_eventId, version, [Text("První")]);

        ResultAssert.Ok(first);
        Assert.False(finishedInGap, "Druhé uložení nemělo projít, dokud první drží zámek.");
        ResultAssert.Failed(await second!, ResultErrorKind.Conflict);
        var stored = await StoredAsync();
        Assert.Equal(["První"], Titles(stored));
        Assert.Equal(first.Value!.Version, stored.Version);
    }

    [Fact]
    public async Task Z_mnoha_soubeznych_ulozeni_uspeje_prave_jedno()
    {
        var version = (await StoredAsync()).Version;

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            await using var db = _database.NewContext();
            return await Programs(db).SaveAsync(_eventId, version, [Text($"Uložení {i}")]);
        })));

        var winner = Assert.Single(results, r => r.IsSuccess);
        Assert.All(results.Where(r => !r.IsSuccess), r => Assert.Equal(ResultErrorKind.Conflict, r.ErrorKind));
        Assert.Equal(Titles(winner.Value!), Titles(await StoredAsync()));
    }

    [Fact]
    public async Task Stara_verze_je_konflikt_i_kdyz_se_ulozil_stejny_obsah()
    {
        var old = await SaveAsync(Text("Stejný"));
        await SaveAsync(Text("Stejný"));

        await using var db = _database.NewContext();
        ResultAssert.Failed(
            await Programs(db).SaveAsync(_eventId, old.Version, [Text("Nový")]), ResultErrorKind.Conflict);
        Assert.Equal(["Stejný"], Titles(await StoredAsync()));
    }

    [Fact]
    public async Task Zaneprazdnena_databaze_ulozeni_odmitne_a_nic_nezmeni()
    {
        var original = await SaveAsync(Text("Původní"));
        await using var blocker = _database.NewContext();
        await using var transaction = await blocker.Database.BeginTransactionAsync();

        await using var db = _database.NewImpatientContext();
        var result = await Programs(db).SaveAsync(_eventId, original.Version, [Text("Nový")]);

        ResultAssert.Failed(result, ResultErrorKind.Rejected);
        Assert.Contains("zaneprázdněná", result.Error);
        await transaction.RollbackAsync();
        Assert.Equal(original.Version, (await StoredAsync()).Version);

        // Po uvolnění projde i ze stejného kontextu.
        ResultAssert.Ok(await Programs(db).SaveAsync(_eventId, original.Version, [Text("Nový")]));
    }

    // ----------------------------------------------------- AC-A4 katalog tanců

    [Fact]
    public async Task Prejmenovany_tanec_ma_v_programu_novy_nazev_a_verze_se_nezmeni()
    {
        var saved = await SaveAsync(Dance());
        await RenameDanceAsync("Verbuňk slovácký");

        var stored = await StoredAsync();

        Assert.Equal(["Verbuňk slovácký"], Titles(stored));
        Assert.Equal(saved.Version, stored.Version);
    }

    private async Task RenameDanceAsync(string name)
    {
        await using var db = _database.NewContext();
        await db.Dances.Where(d => d.Id == _danceId).ExecuteUpdateAsync(s => s.SetProperty(d => d.Name, name));
    }

    /// <summary>Kontext okruhu má tanec načtený ještě se starým názvem.</summary>
    [Fact]
    public async Task Smazany_tanec_zustane_v_programu_jako_text_s_aktualnim_nazvem()
    {
        var saved = await SaveAsync(Text("Příchod", 2), new EventProgramEntry(
            EventProgramItemKind.Dance, _danceId, "", "sólo Petr", 5));
        await using var circuit = _database.NewContext();
        Assert.Equal("Verbuňk", (await circuit.Dances.SingleAsync()).Name);
        await RenameDanceAsync("Verbuňk slovácký");

        ResultAssert.Ok(await Dances(circuit).DeleteAsync(_danceId));

        var stored = await StoredAsync();
        Assert.Equal([Text("Příchod", 2), Text("Verbuňk slovácký", 5, "sólo Petr")], stored.Items);
        Assert.NotEqual(saved.Version, stored.Version);
        await using var db = _database.NewContext();
        Assert.False(await db.Dances.AnyAsync());
    }

    [Fact]
    public async Task Neuspesne_smazani_tance_program_nezmeni()
    {
        var saved = await SaveAsync(Dance(5));
        await using var db = _database.NewContext(new FailSaveInterceptor());

        ResultAssert.Failed(await Dances(db).DeleteAsync(_danceId), ResultErrorKind.Failure);

        var stored = await StoredAsync();
        Assert.Equal(saved.Version, stored.Version);
        Assert.Equal(EventProgramItemKind.Dance, Assert.Single(stored.Items).Kind);
    }

    /// <summary>Text po smazaném tanci musí jít uložit znovu, takže se vejde do limitu názvu.</summary>
    [Fact]
    public async Task Tanec_s_nazvem_pres_limit_jde_ulozit_a_po_smazani_i_upravit()
    {
        await RenameDanceAsync(new string('x', 250));
        var saved = await SaveAsync(Dance());
        Assert.Equal(250, Assert.Single(saved.Items).Title.Length);

        await using (var db = _database.NewContext())
            ResultAssert.Ok(await Dances(db).DeleteAsync(_danceId));

        var stored = await StoredAsync();
        Assert.Equal(200, Assert.Single(stored.Items).Title.Length);
        await SaveAsync([.. stored.Items]);
    }

    // ------------------------------------------- dlouho žijící kontext okruhu

    /// <summary>
    /// Kontext, který program uložil, by si řádky mohl pamatovat. Po uložení odjinud už neexistují
    /// a smazání tance nebo akce by na nich spadlo.
    /// </summary>
    [Fact]
    public async Task Okruh_smaze_tanec_i_akci_i_kdyz_program_mezitim_prepsal_nekdo_jiny()
    {
        await using var circuit = _database.NewContext();
        await circuit.Events.SingleAsync();
        await circuit.Dances.SingleAsync();
        ResultAssert.Ok(await Programs(circuit).SaveAsync(_eventId, (await StoredAsync()).Version, [Dance()]));
        await SaveAsync(Dance(), Text("Přidáno odjinud"));

        Assert.Equal(["Verbuňk", "Přidáno odjinud"], Titles((await Programs(circuit).GetAsync(_eventId))!));
        ResultAssert.Ok(await Dances(circuit).DeleteAsync(_danceId));
        ResultAssert.Ok(await new EventService(circuit, NullLogger<EventService>.Instance).DeleteAsync(_eventId));

        await using var db = _database.NewContext();
        Assert.False(await db.EventProgramItems.AnyAsync());
    }

    // ----------------------------------------------------------- AC-A7 součet

    [Fact]
    public async Task Soucet_pocita_polozky_bez_nadpisu_a_chybejici_minuty()
    {
        var saved = await SaveAsync(
            Heading("Blok"), Text("Příchod", 3), Dance(12), Text("Slovo"), Heading("Druhý blok"), Dance());

        Assert.Equal((15, 2), (saved.TotalMinutes, saved.ItemsWithoutMinutes));
        var stored = await StoredAsync();
        Assert.Equal((15, 2), (stored.TotalMinutes, stored.ItemsWithoutMinutes));
    }

    [Fact]
    public async Task Prazdny_program_ma_nulovy_soucet()
    {
        var program = await StoredAsync();

        Assert.Empty(program.Items);
        Assert.Equal((0, 0), (program.TotalMinutes, program.ItemsWithoutMinutes));
    }
}
