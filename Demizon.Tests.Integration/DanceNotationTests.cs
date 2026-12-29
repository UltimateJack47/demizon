using Demizon.Common;
using Demizon.Core.Services.Dance;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Integration.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Demizon.Tests.Integration;

/// <summary>
/// Noty a ostatní údaje tance ukládají dvě operace a jedna nesmí přepsat druhou, ani když je sledovaná
/// entita v okruhu Blazoru zastaralá.
/// </summary>
public sealed class DanceNotationTests : IAsyncLifetime
{
    private const string Old = "X:1\nK:G\nGABc|";
    private const string New = "X:1\nK:D\nDEFG|\nw:žlu-ťouč-ký kůň";

    private readonly FileDatabase _database = new();
    private int _danceId;

    public async Task InitializeAsync()
    {
        await using var db = _database.NewContext();
        var dance = new Dance
        {
            Name = "Verbuňk", IsVisible = true, Lyrics = "text", Region = "Horňácko",
            Description = "veřejný", InternalDescription = "interní", Notation = Old,
        };
        db.Add(dance);
        await db.SaveChangesAsync();
        _danceId = dance.Id;
    }

    public Task DisposeAsync()
    {
        _database.Dispose();
        return Task.CompletedTask;
    }

    private static DanceService Dances(DemizonContext db) => new(db, NullLogger<DanceService>.Instance);

    private async Task<Dance> StoredAsync()
    {
        await using var db = _database.NewContext();
        return await db.Dances.AsNoTracking().SingleAsync(d => d.Id == _danceId);
    }

    private async Task StoreAsync(Action<Dance> change)
    {
        await using var db = _database.NewContext();
        change(await db.Dances.SingleAsync(d => d.Id == _danceId));
        await db.SaveChangesAsync();
    }

    /// <summary>Takhle vypadá tanec z formuláře: noty v něm nejsou.</summary>
    private Dance FromForm(string name = "Přejmenovaný") => new() { Id = _danceId, Name = name, Region = "Dolňácko" };

    [Fact]
    public async Task Ulozeni_not_zmeni_jen_noty_i_kdyz_se_tanec_mezitim_zmenil()
    {
        await using var circuit = _database.NewContext();
        await Dances(circuit).GetOneAsync(_danceId);
        await StoreAsync(d => (d.Name, d.Region) = ("Nový název", "Kyjovsko"));

        var saved = await Dances(circuit).UpdateNotationAsync(_danceId, New);

        Assert.True(saved.IsSuccess, saved.Error);
        var dance = await StoredAsync();
        Assert.Equal(New, dance.Notation);
        Assert.Equal(("Nový název", "Kyjovsko", "text", "veřejný", "interní", true),
            (dance.Name, dance.Region, dance.Lyrics, dance.Description, dance.InternalDescription, dance.IsVisible));
    }

    [Fact]
    public async Task Ulozeni_formulare_noty_nezmeni_ani_kdyz_se_mezitim_zmenily()
    {
        await using var circuit = _database.NewContext();
        var tracked = await Dances(circuit).GetOneAsync(_danceId);

        await Dances(circuit).UpdateAsync(_danceId, FromForm());
        Assert.Equal(Old, (await StoredAsync()).Notation);
        Assert.Equal(Old, tracked.Notation);

        await StoreAsync(d => d.Notation = New);
        await Dances(circuit).UpdateAsync(_danceId, FromForm("Podruhé"));

        var dance = await StoredAsync();
        Assert.Equal(("Podruhé", "Dolňácko", New), (dance.Name, dance.Region, dance.Notation));
    }

    [Fact]
    public async Task Vraceni_na_puvodni_noty_se_ulozi_i_se_zastaralou_entitou()
    {
        await using var circuit = _database.NewContext();
        await Dances(circuit).GetOneAsync(_danceId);
        await StoreAsync(d => d.Notation = New);

        Assert.True((await Dances(circuit).UpdateNotationAsync(_danceId, Old)).IsSuccess);

        Assert.Equal(Old, (await StoredAsync()).Notation);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \n\t ")]
    public async Task Prazdny_text_noty_smaze(string? text)
    {
        await using var db = _database.NewContext();

        Assert.True((await Dances(db).UpdateNotationAsync(_danceId, text)).IsSuccess);

        Assert.Null((await StoredAsync()).Notation);
    }

    [Fact]
    public async Task Nejdelsi_povoleny_text_projde_a_delsi_vrati_neuspech_s_textem()
    {
        await using var db = _database.NewContext();
        var longest = new string('ř', 20_000);
        Assert.True((await Dances(db).UpdateNotationAsync(_danceId, longest)).IsSuccess);

        var rejected = await Dances(db).UpdateNotationAsync(_danceId, longest + "x");

        Assert.Equal(ResultErrorKind.Rejected, rejected.ErrorKind);
        Assert.Contains("20000", rejected.Error);
        Assert.Equal(longest, (await StoredAsync()).Notation);
    }

    [Fact]
    public async Task Neexistujici_tanec_vrati_neuspech_i_kdyz_ho_kontext_jeste_sleduje()
    {
        await using var circuit = _database.NewContext();
        await Dances(circuit).GetOneAsync(_danceId);
        await using (var other = _database.NewContext())
            await other.Dances.Where(d => d.Id == _danceId).ExecuteDeleteAsync();

        foreach (var id in new[] { _danceId, 4242 })
        {
            var missing = await Dances(circuit).UpdateNotationAsync(id, New);
            Assert.Equal(ResultErrorKind.NotFound, missing.ErrorKind);
            Assert.False(string.IsNullOrWhiteSpace(missing.Error));
        }
    }

    [Fact]
    public async Task Chyba_databaze_vrati_neuspech_a_nenecha_zmenu_pro_dalsi_ulozeni()
    {
        var failure = new FailSaveInterceptor();
        await using var circuit = _database.NewContext(failure);

        var failed = await Dances(circuit).UpdateNotationAsync(_danceId, New);
        failure.Fail = false;
        await circuit.SaveChangesAsync();

        Assert.Equal(ResultErrorKind.Failure, failed.ErrorKind);
        Assert.False(string.IsNullOrWhiteSpace(failed.Error));
        Assert.Equal(Old, (await StoredAsync()).Notation);
    }

    [Fact]
    public async Task Zmena_not_je_v_auditu_a_formular_v_nem_noty_neukaze()
    {
        await using var circuit = _database.NewContext();
        await Dances(circuit).UpdateNotationAsync(_danceId, New);
        await Dances(circuit).UpdateAsync(_danceId, FromForm());

        await using var db = _database.NewContext();
        var logs = await db.AuditLogs.Where(a => a.EntityType == nameof(Dance) && a.Action == "Modified").OrderBy(a => a.Id).ToListAsync();
        Assert.Equal(2, logs.Count);
        Assert.Contains("GABc", logs[0].OldValues);
        Assert.Contains("DEFG", logs[0].NewValues);
        Assert.DoesNotContain("Region", logs[0].NewValues);
        Assert.DoesNotContain("Notation", logs[1].NewValues);
    }
}
