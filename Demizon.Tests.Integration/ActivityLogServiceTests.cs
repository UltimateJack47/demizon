using System.Data.Common;
using Demizon.Core.Services.Activity;
using Demizon.Core.Services.Storage;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Integration;

/// <summary>Čtení deníku pilotu: filtry, stránkování, časy v UTC a úklid.</summary>
public class ActivityLogServiceTests : IAsyncDisposable
{
    private static readonly DateTime Noon = new(2027, 1, 10, 12, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseFixture _fixture = new();
    private readonly CommandRecorder _commands = new();

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private static ActivityEntry Entry(string name, int minutes = 0, int? memberId = null,
        ActivityKind kind = ActivityKind.Page, string? errorCode = null, string? session = null) => new()
    {
        At = Noon.AddMinutes(minutes), Name = name, MemberId = memberId, Kind = kind, ErrorCode = errorCode, Session = session,
    };

    private async Task SeedAsync(params ActivityEntry[] entries)
    {
        await using var db = _fixture.NewContext(_commands);
        db.ActivityEntries.AddRange(entries);
        await db.SaveChangesAsync();
    }

    private async Task<(string[] Names, int Total)> ReadAsync(ActivityFilter filter, int page = 0, int pageSize = 50)
    {
        await using var db = _fixture.NewContext(_commands);
        var (items, total) = await new ActivityLogService(db).GetPageAsync(filter, page, pageSize);
        return (items.Select(i => i.Name).ToArray(), total);
    }

    [Fact]
    public async Task Filtry_vyberou_jen_to_co_maji()
    {
        await SeedAsync(
            Entry("první", 0, memberId: 1, session: "AAA222"),
            Entry("druhý", 1, memberId: 2),
            Entry("chyba", 2, memberId: 1, kind: ActivityKind.Error, errorCode: "BBB333"),
            Entry("bez člena", 3, kind: ActivityKind.Error));

        Assert.Equal(["bez člena", "chyba", "druhý", "první"], (await ReadAsync(new ActivityFilter())).Names);
        Assert.Equal(["chyba", "první"], (await ReadAsync(new ActivityFilter(MemberId: 1))).Names);
        Assert.Equal(["bez člena", "chyba"], (await ReadAsync(new ActivityFilter(ErrorsOnly: true))).Names);
        Assert.Equal(["chyba"], (await ReadAsync(new ActivityFilter(MemberId: 1, ErrorsOnly: true))).Names);
        Assert.Equal(["první"], (await ReadAsync(new ActivityFilter(Code: " aaa222 "))).Names);
        Assert.Equal(["chyba"], (await ReadAsync(new ActivityFilter(Code: "BBB333"))).Names);
        // Od včetně, do bez koncové hodnoty.
        Assert.Equal(["chyba", "druhý"],
            (await ReadAsync(new ActivityFilter(FromUtc: Noon.AddMinutes(1), ToUtc: Noon.AddMinutes(3)))).Names);
    }

    [Fact]
    public async Task Strankuje_databaze_a_ne_pamet()
    {
        // Stejný čas: o pořadí rozhoduje Id, jinak by se řádek mohl objevit na dvou stránkách.
        await SeedAsync(Enumerable.Range(1, 7).Select(i => Entry($"{i}")).ToArray());

        _commands.Texts.Clear();
        var (names, total) = await ReadAsync(new ActivityFilter(), page: 1, pageSize: 3);

        Assert.Equal(["4", "3", "2"], names);
        Assert.Equal(7, total);
        Assert.Equal(2, _commands.Texts.Count);
        Assert.Contains("COUNT(*)", _commands.Texts[0]);
        Assert.Contains("LIMIT", _commands.Texts[1]);
    }

    [Fact]
    public async Task Jmena_obsahuji_i_byvale_cleny()
    {
        await using (var db = _fixture.NewContext())
        {
            var member = await TestData.SeedMemberAsync(db);
            member.DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        await using var read = _fixture.NewContext();
        Assert.Single(await new ActivityLogService(read).GetMembersAsync());
    }

    /// <summary>AC-7.</summary>
    [Fact]
    public async Task Uklid_smaze_zaznamy_starsi_30_dni_a_mladsi_necha()
    {
        var old = Entry("starý");
        old.At = DateTime.UtcNow.AddDays(-30).AddMinutes(-5);
        var recent = Entry("mladší");
        recent.At = DateTime.UtcNow.AddDays(-30).AddMinutes(5);
        await SeedAsync(old, recent);

        await using (var db = _fixture.NewContext(_commands))
            await new DiskMaintenanceService(db, NullLogger<DiskMaintenanceService>.Instance).RunCycleAsync();

        Assert.Equal(["mladší"], (await ReadAsync(new ActivityFilter())).Names);
        _commands.AssertDatesAreUtc();
    }

    [Fact]
    public async Task Zaznam_deniku_se_neaudituje()
    {
        await SeedAsync(Entry("klik"));

        await using var db = _fixture.NewContext();
        Assert.Empty(await db.AuditLogs.ToListAsync());
    }

    /// <summary>AC-10. PostgreSQL odmítne do <c>timestamptz</c> zapsat čas bez <c>DateTimeKind.Utc</c>, SQLite mlčí.</summary>
    [Fact]
    public async Task Casy_jsou_v_UTC_pri_zapisu_cteni_i_filtrovani()
    {
        await SeedAsync(Entry("klik"));
        await ReadAsync(new ActivityFilter(FromUtc: Noon, ToUtc: Noon.AddDays(1)));

        _commands.AssertDatesAreUtc();
        await using var db = _fixture.NewContext();
        var stored = await db.ActivityEntries.SingleAsync();
        Assert.Equal((Noon, DateTimeKind.Utc), (stored.At, stored.At.Kind));
    }

    /// <summary>AC-10. Model a dotazy deníku nemají nic, co by druhá databáze neuměla.</summary>
    [Fact]
    public void Tabulka_nema_nic_jen_pro_SQLite_ani_cizi_klic()
    {
        using var db = _fixture.NewContext();
        var entity = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(ActivityEntry))!;

        Assert.Empty(entity.GetForeignKeys());
        Assert.Empty(entity.GetNavigations());
        Assert.All(entity.GetProperties(), p =>
        {
            Assert.Null(p.GetCollation());
            Assert.Null(p.GetDefaultValueSql());
            Assert.Null(p.FindAnnotation(RelationalAnnotationNames.ColumnType));
        });
    }

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        private readonly List<DateTime> _dates = [];

        public List<string> Texts { get; } = [];

        public void AssertDatesAreUtc()
        {
            Assert.NotEmpty(_dates);
            Assert.All(_dates, d => Assert.Equal(DateTimeKind.Utc, d.Kind));
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Remember(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            // Úklid ostatních tabulek má svoje pravidla, tady jde jen o deník.
            if (command.CommandText.Contains("ActivityEntries"))
                Remember(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Remember(DbCommand command)
        {
            Texts.Add(command.CommandText);
            _dates.AddRange(command.Parameters.Cast<DbParameter>().Select(p => p.Value).OfType<DateTime>());
        }
    }
}
