using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Integration.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Demizon.Tests.Integration;

/// <summary>
/// Hlídá konzistenci mezi EF modelem, migracemi a chováním schématu.
/// </summary>
public class ModelAndMigrationsTests : IAsyncDisposable
{
    private readonly DatabaseFixture _fixture = new();

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    /// <summary>
    /// Nejcennější test v tomto souboru: pokud někdo změní entitu a zapomene vygenerovat
    /// migraci, projde mu to buildem i všemi ostatními testy (ty jedou nad
    /// <c>EnsureCreated</c>, tedy nad aktuálním modelem) — a rozbije se to až při
    /// nasazení. Tenhle test to zachytí hned.
    /// </summary>
    [Fact]
    public void Model_odpovida_poslednimu_snapshotu_migraci()
    {
        using var db = _fixture.NewContext();

        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot;
        Assert.NotNull(snapshot);

        var initializer = db.GetService<IModelRuntimeInitializer>();
        var snapshotModel = initializer.Initialize(
            ((IMutableModel)snapshot.Model).FinalizeModel(), designTime: true, validationLogger: null);
        var currentModel = db.GetService<IDesignTimeModel>().Model;

        var differ = db.GetService<IMigrationsModelDiffer>();
        var differences = differ.GetDifferences(
            snapshotModel.GetRelationalModel(),
            currentModel.GetRelationalModel());

        Assert.True(differences.Count == 0,
            "EF model se rozešel se snapshotem migrací. Spusť: dotnet ef migrations add <Nazev> "
            + $"--project Demizon.Dal --startup-project Demizon.Mvc. Rozdílů: {differences.Count}.");
    }

    /// <summary>
    /// Migrace musí projít od nuly. Ostatní testy staví schéma přes <c>EnsureCreated</c>,
    /// takže by rozbitou migraci samy nikdy neodhalily.
    /// </summary>
    [Fact]
    public async Task Vsechny_migrace_projdou_na_prazdne_databazi()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<DemizonContext>()
            .UseSqlite(connection)
            .Options;

        await using var db = new DemizonContext(options);
        await db.Database.MigrateAsync();

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());
        // Schéma musí být použitelné, ne jen vytvořené.
        Assert.Empty(await db.Members.ToListAsync());
    }

    /// <summary>
    /// <c>AddMemberRoles</c> nahrazuje sloupec <c>Members.Role</c> tabulkou. Bez převodu by
    /// databáze po nasazení neměla jediného admina a správa aplikace by se zamkla.
    /// </summary>
    [Fact]
    public async Task Migrace_roli_prevede_adminy_a_beznym_clenum_roli_neprida()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DemizonContext>().UseSqlite(connection).Options;
        await using var db = new DemizonContext(options);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync("20261001001254_AddRehearsalCancellations");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Members (Name, Surname, Login, PasswordHash, Role, Gender, IsVisible,
                                 IsAttendanceVisible, IsDancer, IsMusician, IsExternal)
            VALUES ('A', 'Admin', 'admin', 'x', 'Admin', 'Male', 0, 1, 0, 0, 0),
                   ('B', 'Clen', 'clen', 'x', 'Standard', 'Female', 0, 1, 0, 0, 0);
            """);

        await migrator.MigrateAsync();

        var roles = await db.MemberRoles.Select(r => new { r.Member.Login, r.Role }).ToListAsync();
        var only = Assert.Single(roles);
        Assert.Equal("admin", only.Login);
        Assert.Equal(UserRole.Admin, only.Role);
    }

    /// <summary>Tokeny z doby před sloupcem zůstanou, jak byly, a čas výměny mají prázdný.</summary>
    [Fact]
    public async Task Migrace_RotatedAt_necha_stavajici_refresh_tokeny()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DemizonContext>().UseSqlite(connection).Options;
        await using var db = new DemizonContext(options);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync("20261026145605_AddCostumeStore");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Members (Id, Name, Surname, Login, PasswordHash, Gender, IsVisible,
                                 IsAttendanceVisible, IsDancer, IsMusician, IsExternal)
            VALUES (1, 'A', 'Clen', 'clen', 'x', 'Male', 0, 1, 0, 0, 0);
            INSERT INTO RefreshTokens (TokenHash, TokenPrefix, ExpiresAt, IsRevoked, CreatedAt, MemberId)
            VALUES ('valid', 'valid', '2027-01-01 00:00:00', 0, '2026-12-01 00:00:00', 1),
                   ('used', 'used', '2027-01-01 00:00:00', 1, '2026-12-01 00:00:00', 1);
            """);

        await migrator.MigrateAsync();

        var tokens = await db.RefreshTokens.OrderBy(t => t.Id).ToListAsync();
        Assert.Equal(["valid", "used"], tokens.Select(t => t.TokenHash));
        Assert.Equal([false, true], tokens.Select(t => t.IsRevoked));
        Assert.All(tokens, t => Assert.Null(t.RotatedAt));
    }

    [Fact]
    public async Task Migrace_not_prida_jen_sloupec_a_necha_stavajici_tance()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DemizonContext>().UseSqlite(connection).Options;
        await using var db = new DemizonContext(options);
        var migrator = db.GetService<IMigrator>();
        const string danceColumns = "SELECT name AS Value FROM pragma_table_info('Dances')";

        await migrator.MigrateAsync("20261229211245_AddEventProgramItems");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Dances (Name, IsVisible, Lyrics, Region) VALUES ('Verbuňk', 1, 'text', 'Horňácko');
            """);
        var schema = await SchemaAsync(db);
        var columns = await db.Database.SqlQueryRaw<string>(danceColumns).ToListAsync();

        await migrator.MigrateAsync("AddDanceNotation");

        Assert.Contains("\"Dances\"", Assert.Single((await SchemaAsync(db)).Except(schema)));
        Assert.Contains("\"Dances\"", Assert.Single(schema.Except(await SchemaAsync(db))));
        Assert.Equal([.. columns, "Notation"], await db.Database.SqlQueryRaw<string>(danceColumns).ToListAsync());
        await migrator.MigrateAsync();
        var dance = await db.Dances.SingleAsync();
        Assert.Equal(("Verbuňk", true, "text", "Horňácko"), (dance.Name, dance.IsVisible, dance.Lyrics, dance.Region));
        Assert.Null(dance.Notation);
    }

    /// <summary>Sloupce jsou nepovinné: akce z doby před nimi zůstanou a pokyny mají prázdné.</summary>
    [Fact]
    public async Task Migrace_pokynu_necha_stavajici_akce()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DemizonContext>().UseSqlite(connection).Options;
        await using var db = new DemizonContext(options);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync("20261229161534_AddRefreshTokenRotatedAt");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Events (Name, DateFrom, DateTo, Information, IsPublic, CreatedAt)
            VALUES ('Hody', '2026-06-01 18:00:00', '2026-06-01 21:00:00', 'Kroje s sebou', 1, '2026-01-01 00:00:00');
            """);

        await migrator.MigrateAsync();

        var stored = await db.Events.SingleAsync();
        Assert.Equal("Hody", stored.Name);
        Assert.Equal("Kroje s sebou", stored.Information);
        Assert.Null(stored.MeetingAt);
        Assert.Null(stored.MeetingPlace);
        Assert.Null(stored.CostumeNote);
    }

    /// <summary>
    /// SQLite kvůli zrušenému sloupci tabulku akcí staví znovu. Docházka i program na ní visí s kaskádou, takže by je
    /// smazání staré tabulky vzalo s sebou.
    /// </summary>
    [Fact]
    public async Task Migrace_opakovani_zrusi_jen_sve_sloupce_a_necha_akce_dochazku_i_program()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DemizonContext>().UseSqlite(connection).Options;
        await using var db = new DemizonContext(options);
        var migrator = db.GetService<IMigrator>();
        const string eventColumns = "SELECT name AS Value FROM pragma_table_info('Events')";

        await migrator.MigrateAsync("20261229232254_AddAnnouncements");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Members (Id, Name, Surname, Login, PasswordHash, Gender, IsVisible,
                                 IsAttendanceVisible, IsDancer, IsMusician, IsExternal)
            VALUES (1, 'A', 'Clen', 'clen', 'x', 'Male', 0, 1, 0, 0, 0);
            INSERT INTO Events (Id, Name, DateFrom, DateTo, Information, IsPublic, CreatedAt, MeetingPlace, Recurrence, RecurrenceEndDate)
            VALUES (1, 'Hody', '2026-06-01 18:00:00', '2026-06-01 21:00:00', 'Kroje s sebou', 1, '2026-01-01 00:00:00',
                    'U sokolovny', 'Weekly', '2026-12-31 00:00:00');
            INSERT INTO Attendances (Id, Status, Date, MemberId, EventId, LastUpdated)
            VALUES (1, 'Yes', '2026-06-01 18:00:00', 1, 1, '2026-05-01 00:00:00');
            INSERT INTO EventProgramItems (Id, EventId, Position, Kind, Title)
            VALUES (1, 1, 0, 'Heading', 'Přestávka');
            """);
        var columns = await db.Database.SqlQueryRaw<string>(eventColumns).ToListAsync();

        await migrator.MigrateAsync();

        Assert.Equal(["Recurrence", "RecurrenceEndDate"],
            columns.Except(await db.Database.SqlQueryRaw<string>(eventColumns).ToListAsync()).Order());
        var stored = await db.Events.SingleAsync();
        Assert.Equal(("Hody", "Kroje s sebou", "U sokolovny", true),
            (stored.Name, stored.Information, stored.MeetingPlace, stored.IsPublic));
        Assert.Equal(1, (await db.Attendances.SingleAsync()).EventId);
        Assert.Equal(1, (await db.EventProgramItems.SingleAsync()).EventId);
        Assert.Empty(await db.Database.SqlQueryRaw<string>("SELECT \"table\" AS Value FROM pragma_foreign_key_check").ToListAsync());
    }

    /// <summary>
    /// Bez přejmenování by duplicitní login shodil start aplikace. Tabulka členů se staví znovu a visí na ní skoro
    /// všechno, takže se hlídá i to, že docházka a role zůstanou.
    /// </summary>
    [Fact]
    public async Task Migrace_loginu_duplicity_prejmenuje_a_data_clenu_necha()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DemizonContext>().UseSqlite(connection).Options;
        await using var db = new DemizonContext(options);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync("RemoveEventRecurrence");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Members (Id, Name, Surname, Login, PasswordHash, Gender, IsVisible,
                                 IsAttendanceVisible, IsDancer, IsMusician, IsExternal, DeletedAt, CostumeQrToken)
            VALUES (1, 'A', 'Smazana', 'jana', 'x', 'Female', 0, 1, 0, 0, 0, '2026-01-01 00:00:00', NULL),
                   (2, 'B', 'Aktivni', 'Jana', 'x', 'Female', 0, 1, 1, 0, 0, NULL, 'qr'),
                   (3, 'C', 'Druha', 'jana', 'x', 'Female', 0, 1, 0, 0, 0, NULL, NULL),
                   (4, 'D', 'Jiny', 'petr', 'x', 'Male', 0, 1, 0, 0, 0, NULL, NULL),
                   (5, 'E', 'Obsazeny', 'JANA-3', 'x', 'Female', 0, 1, 0, 0, 0, NULL, NULL);
            INSERT INTO MemberRoles (MemberId, Role) VALUES (2, 'Admin');
            INSERT INTO Attendances (Id, Status, Date, MemberId, LastUpdated)
            VALUES (1, 'Yes', '2026-06-05 00:00:00', 2, '2026-05-01 00:00:00');
            """);

        await migrator.MigrateAsync();

        var logins = await db.Members.IgnoreQueryFilters().OrderBy(m => m.Id).Select(m => m.Login).ToListAsync();
        Assert.Equal(["jana-1", "Jana", "petr", "JANA-3"], logins.Where((_, i) => i != 2));
        Assert.Matches("^jana-3-[0-9a-f]{6}$", logins[2]);
        var kept = await db.Members.Include(m => m.Roles).SingleAsync(m => m.Login == "JANA");
        Assert.Equal(("Aktivni", "qr", true), (kept.Surname, kept.CostumeQrToken, kept.IsDancer));
        Assert.Equal(UserRole.Admin, Assert.Single(kept.Roles).Role);
        Assert.Equal(2, (await db.Attendances.SingleAsync()).MemberId);
        Assert.Empty(await db.Database.SqlQueryRaw<string>("SELECT \"table\" AS Value FROM pragma_foreign_key_check").ToListAsync());
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE Members SET Login = 'PETR' WHERE Id = 3"));
    }

    /// <summary>Přibude jen tabulka programu: ostatní tabulky mají stejnou definici i stejné řádky.</summary>
    [Fact]
    public async Task Migrace_programu_prida_jen_svoji_tabulku_a_data_necha()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DemizonContext>().UseSqlite(connection).Options;
        await using var db = new DemizonContext(options);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync("20261229171144_AddEventInstructions");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Members (Id, Name, Surname, Login, PasswordHash, Gender, IsVisible,
                                 IsAttendanceVisible, IsDancer, IsMusician, IsExternal)
            VALUES (1, 'A', 'Clen', 'clen', 'x', 'Male', 0, 1, 0, 0, 0);
            INSERT INTO Events (Id, Name, DateFrom, DateTo, IsPublic, CreatedAt, MeetingPlace)
            VALUES (1, 'Hody', '2026-06-01 18:00:00', '2026-06-01 21:00:00', 1, '2026-01-01 00:00:00', 'U sokolovny');
            INSERT INTO Dances (Id, Name, IsVisible) VALUES (1, 'Verbuňk', 1);
            INSERT INTO Attendances (MemberId, EventId, Date, Status, LastUpdated)
            VALUES (1, 1, '2026-06-01 00:00:00', 1, '2026-01-01 00:00:00');
            """);
        var schemaBefore = await SchemaAsync(db);
        Assert.DoesNotContain(schemaBefore, s => s.Contains("EventProgramItems"));

        await migrator.MigrateAsync("20261229211245_AddEventProgramItems");

        var added = (await SchemaAsync(db)).Except(schemaBefore).ToList();
        Assert.Equal(3, added.Count); // tabulka a dva indexy cizích klíčů
        Assert.All(added, s => Assert.Contains("EventProgramItems", s));
        Assert.Empty(schemaBefore.Except(await SchemaAsync(db)));

        await migrator.MigrateAsync();
        var ev = await db.Events.Include(e => e.Attendances).SingleAsync();
        Assert.Equal(("Hody", "U sokolovny"), (ev.Name, ev.MeetingPlace));
        Assert.Single(ev.Attendances);
        Assert.Equal("Verbuňk", (await db.Dances.SingleAsync()).Name);
        Assert.Empty(await db.EventProgramItems.ToListAsync());
    }

    /// <summary>Přibudou jen dvě tabulky oznámení: ostatní mají stejnou definici i stejné řádky.</summary>
    [Fact]
    public async Task Migrace_oznameni_prida_jen_svoje_tabulky_a_data_necha()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<DemizonContext>().UseSqlite(connection).Options;
        await using var db = new DemizonContext(options);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync("AddDanceNotation");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO Members (Id, Name, Surname, Login, PasswordHash, Gender, IsVisible,
                                 IsAttendanceVisible, IsDancer, IsMusician, IsExternal)
            VALUES (1, 'A', 'Clen', 'clen', 'x', 'Male', 0, 1, 0, 0, 0);
            """);
        var schemaBefore = await SchemaAsync(db);

        await migrator.MigrateAsync("AddAnnouncements");

        var added = (await SchemaAsync(db)).Except(schemaBefore).ToList();
        Assert.Equal(5, added.Count); // dvě tabulky a tři indexy
        Assert.All(added, s => Assert.Matches("\"Announcement(s|Reads)\"", s));
        Assert.Empty(schemaBefore.Except(await SchemaAsync(db)));
        Assert.Equal("clen", (await db.Members.SingleAsync()).Login);
    }

    private static Task<List<string>> SchemaAsync(DemizonContext db) =>
        db.Database.SqlQueryRaw<string>("SELECT sql AS Value FROM sqlite_master WHERE sql IS NOT NULL").ToListAsync();

    // ---------------------------------------------------------------- chování schématu

    [Fact]
    public async Task Klic_nastaveni_je_unikatni()
    {
        await using var db = _fixture.NewContext();
        // DevelopedBy je nasazený přes HasData, takže druhý záznam se stejným klíčem
        // musí narazit na unique index.
        db.Settings.Add(new Setting { Key = SettingKey.DevelopedBy, Value = "duplikat" });

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Seed_data_nastaveni_jsou_v_databazi()
    {
        await using var db = _fixture.NewContext();

        var setting = await db.Settings.SingleAsync(s => s.Key == SettingKey.DevelopedBy);
        Assert.Equal("Jack", setting.Value);
    }

    [Fact]
    public async Task Enumy_se_ukladaji_jako_text_ne_jako_cislo()
    {
        await using var db = _fixture.NewContext();
        var member = TestData.Member(role: UserRole.Admin);
        db.Members.Add(member);
        await db.SaveChangesAsync();

        await using var verify = _fixture.NewContext();
        var connection = verify.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT r.Role, m.Gender FROM Members m JOIN MemberRoles r ON r.MemberId = m.Id WHERE m.Id = $id";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$id";
        parameter.Value = member.Id;
        command.Parameters.Add(parameter);

        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("Admin", reader.GetString(0));
        Assert.Equal("Male", reader.GetString(1));
    }

    [Fact]
    public async Task Vychozi_hodnoty_z_modelu_se_uplatni()
    {
        await using var db = _fixture.NewContext();
        var dance = new Dance { Name = "Test" };
        db.Dances.Add(dance);
        var file = new Dal.Entities.File
        {
            Path = "db-stored",
            FileExtension = ".jpg",
            ContentType = "image/jpeg",
            FileSize = 1
        };
        db.Files.Add(file);
        await db.SaveChangesAsync();

        await using var verify = _fixture.NewContext();
        var storedFile = await verify.Files.SingleAsync(f => f.Id == file.Id);
        Assert.False(storedFile.IsPublic);
        Assert.Equal(FileKind.Image, storedFile.Kind);
    }

    [Fact]
    public void AuditLog_ma_index_na_Timestamp()
    {
        using var db = _fixture.NewContext();
        var entityType = db.Model.FindEntityType(typeof(AuditLog));

        Assert.NotNull(entityType);
        Assert.Contains(entityType.GetIndexes(),
            i => i.Properties.Count == 1 && i.Properties[0].Name == nameof(AuditLog.Timestamp));
    }

    [Fact]
    public async Task Globalni_filtr_soft_delete_je_na_modelu_Member()
    {
        await using var db = _fixture.NewContext();
        var entityType = db.Model.FindEntityType(typeof(Member));

        Assert.NotNull(entityType);
        Assert.NotEmpty(entityType.GetDeclaredQueryFilters());
    }

    [Fact]
    public async Task Smazani_akce_kaskadove_smaze_navazanou_dochazku()
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db);
        var ev = TestData.Event();
        db.Events.Add(ev);
        await db.SaveChangesAsync();

        db.Attendances.Add(TestData.ActionAttendance(member.Id, ev.Id,
            new DateTime(2026, 6, 1, 18, 0, 0, DateTimeKind.Utc), AttendanceStatus.Yes));
        await db.SaveChangesAsync();

        await using var delete = _fixture.NewContext();
        delete.Events.Remove(await delete.Events.SingleAsync(e => e.Id == ev.Id));
        await delete.SaveChangesAsync();

        await using var verify = _fixture.NewContext();
        Assert.Empty(await verify.Attendances.Where(a => a.EventId == ev.Id).ToListAsync());
    }

    [Fact]
    public async Task Zkouska_se_uklada_bez_navazane_akce()
    {
        await using var db = _fixture.NewContext();
        var member = await TestData.SeedMemberAsync(db);

        db.Attendances.Add(TestData.RehearsalAttendance(member.Id,
            new DateTime(2026, 5, 1, 18, 0, 0, DateTimeKind.Utc), AttendanceStatus.Yes));
        await db.SaveChangesAsync();

        await using var verify = _fixture.NewContext();
        var stored = await verify.Attendances.SingleAsync();
        Assert.Null(stored.EventId);
        Assert.Null(stored.Event);
    }
}
