using Demizon.Core.Services.Event;
using Demizon.Dal.Entities;
using Demizon.Tests.Integration.Infrastructure;

namespace Demizon.Tests.Integration;

/// <summary>
/// Obsazení akce: kdo do seznamu patří a do které skupiny. Pravidla jsou rozhodnutí 3 a 4
/// v <c>docs/features/pokyny-a-obsazeni/README.md</c>.
/// </summary>
public class EventLineupServiceTests : IAsyncLifetime
{
    private readonly DatabaseFixture _fixture = new();
    private int _eventId;

    public async Task InitializeAsync()
    {
        await using var db = _fixture.NewContext();
        var ev = TestData.Event();
        db.Events.Add(ev);
        await db.SaveChangesAsync();
        _eventId = ev.Id;
    }

    public async Task DisposeAsync() => await _fixture.DisposeAsync();

    private static Member Person(
        string surname, Gender gender = Gender.Male, bool dances = false, bool plays = false,
        bool visible = true, bool external = false)
    {
        var member = TestData.Member(login: surname, surname: surname, isAttendanceVisible: visible, isExternal: external);
        member.Gender = gender;
        member.IsDancer = dances;
        member.IsMusician = plays;
        return member;
    }

    private async Task SeedAsync(Member member, AttendanceStatus? status = null,
        AttendanceActivityRole? role = null, string? comment = null)
    {
        await using var db = _fixture.NewContext();
        db.Members.Add(member);
        await db.SaveChangesAsync();
        if (status is not { } answer)
            return;

        var attendance = TestData.ActionAttendance(member.Id, _eventId, new DateTime(2026, 6, 1), answer);
        attendance.ActivityRole = role;
        attendance.Comment = comment;
        db.Attendances.Add(attendance);
        await db.SaveChangesAsync();
    }

    private async Task<List<EventLineupMember>> LineupAsync()
    {
        await using var db = _fixture.NewContext();
        var lineup = await new EventLineupService(db).GetAsync(_eventId);
        Assert.NotNull(lineup);
        return lineup;
    }

    // ------------------------------------------------------------- skupina

    [Theory]
    [InlineData(Gender.Female, true, false, null, EventSection.Women)]
    [InlineData(Gender.Male, true, false, null, EventSection.Men)]
    [InlineData(Gender.Female, false, true, null, EventSection.Music)]
    [InlineData(Gender.Male, false, true, null, EventSection.Music)]
    [InlineData(Gender.Female, true, true, null, EventSection.Music)]
    [InlineData(Gender.Female, true, true, AttendanceActivityRole.Dancer, EventSection.Women)]
    [InlineData(Gender.Male, true, true, AttendanceActivityRole.Dancer, EventSection.Men)]
    [InlineData(Gender.Male, true, true, AttendanceActivityRole.Musician, EventSection.Music)]
    [InlineData(Gender.Female, true, false, AttendanceActivityRole.Musician, EventSection.Music)]
    public async Task Skupinu_urci_role_u_dochazky_pak_muzikant_pak_pohlavi(
        Gender gender, bool dances, bool plays, AttendanceActivityRole? role, EventSection expected)
    {
        await SeedAsync(Person("Novak", gender, dances, plays), AttendanceStatus.Yes, role);

        Assert.Equal(expected, Assert.Single(await LineupAsync()).Section);
    }

    // ------------------------------------------------------- kdo v něm je

    [Theory]
    [InlineData(AttendanceStatus.Yes)]
    [InlineData(AttendanceStatus.Maybe)]
    [InlineData(AttendanceStatus.No)]
    public async Task Odpoved_se_vrati_i_s_poznamkou(AttendanceStatus status)
    {
        await SeedAsync(Person("Novak"), status, comment: "Přijedu později");

        var member = Assert.Single(await LineupAsync());
        Assert.Equal("Jan Novak", member.FullName);
        Assert.Equal(status, member.Status);
        Assert.Equal("Přijedu později", member.Comment);
    }

    [Fact]
    public async Task Clen_bez_odpovedi_ma_stav_null_a_skupinu_podle_sebe()
    {
        await SeedAsync(Person("Novakova", Gender.Female, dances: true));
        await SeedAsync(Person("Hudec", plays: true));

        var lineup = await LineupAsync();

        Assert.All(lineup, m => Assert.Null(m.Status));
        Assert.Equal([EventSection.Music, EventSection.Women], lineup.Select(m => m.Section));
    }

    /// <summary>Odpověď na jinou akci ani na zkoušku tu nic neznamená.</summary>
    [Fact]
    public async Task Dochazka_jinam_se_nepocita()
    {
        var member = Person("Novak");
        await SeedAsync(member);
        await using (var db = _fixture.NewContext())
        {
            var other = TestData.Event("Jiná akce");
            db.Events.Add(other);
            await db.SaveChangesAsync();
            db.Attendances.Add(TestData.ActionAttendance(member.Id, other.Id, new DateTime(2026, 6, 1), AttendanceStatus.Yes));
            db.Attendances.Add(TestData.RehearsalAttendance(member.Id, new DateTime(2026, 6, 5), AttendanceStatus.Yes));
            await db.SaveChangesAsync();
        }

        Assert.Null(Assert.Single(await LineupAsync()).Status);
    }

    [Fact]
    public async Task Externista_a_skryty_clen_jsou_videt_jen_s_dochazkou()
    {
        await SeedAsync(Person("ExternistaMlci", external: true));
        await SeedAsync(Person("ExternistaJde", external: true), AttendanceStatus.Yes);
        await SeedAsync(Person("SkrytyMlci", visible: false));
        await SeedAsync(Person("SkrytyNejde", visible: false), AttendanceStatus.No);

        var lineup = await LineupAsync();

        Assert.Equal(["Jan ExternistaJde", "Jan SkrytyNejde"], lineup.Select(m => m.FullName));
    }

    [Fact]
    public async Task Smazany_clen_v_obsazeni_neni_ani_s_dochazkou()
    {
        var deleted = Person("Odesly");
        deleted.DeletedAt = new DateTime(2026, 1, 1);
        await SeedAsync(deleted, AttendanceStatus.Yes);
        await SeedAsync(Person("Novak"), AttendanceStatus.Yes);

        Assert.Equal("Jan Novak", Assert.Single(await LineupAsync()).FullName);
    }

    [Fact]
    public async Task Radi_se_podle_prijmeni_cesky()
    {
        foreach (var surname in new[] { "Zeman", "Chalupa", "Čapek", "Hora", "Cibulka" })
            await SeedAsync(Person(surname));

        var lineup = await LineupAsync();

        Assert.Equal(["Jan Cibulka", "Jan Čapek", "Jan Hora", "Jan Chalupa", "Jan Zeman"],
            lineup.Select(m => m.FullName));
    }

    [Fact]
    public async Task Neexistujici_akce_vrati_null()
    {
        await using var db = _fixture.NewContext();

        Assert.Null(await new EventLineupService(db).GetAsync(9999));
    }
}
