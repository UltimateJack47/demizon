using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Demizon.Common;
using Demizon.Common.Exceptions;
using Demizon.Contracts.Events;
using Demizon.Core.Services.Authentication;
using Demizon.Core.Services.Event;
using Demizon.Core.Services.GoogleCalendar;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Unit.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Demizon.Tests.Unit;

/// <summary>
/// <c>EventsController</c>: kdo smí akci založit, co se stane s pokyny k akci a co když
/// při změně akce selže kalendář nebo databáze.
/// </summary>
[Collection("WebHost")]
public class EventsApiTests : IAsyncLifetime
{
    private const string BrokenToken = "broken";
    private const string RevokedToken = "revoked";

    private readonly RecordingCalendar _calendar = new();
    private readonly WarningLog _log = new();
    private CalendarApiFactory _baseFactory = null!;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _admin = null!;

    public Task InitializeAsync()
    {
        _baseFactory = new CalendarApiFactory();
        _factory = _baseFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGoogleCalendarService>();
            services.AddSingleton<IGoogleCalendarService>(_calendar);
            services.AddSingleton<ILoggerProvider>(_log);
        }));
        _admin = ClientFor(_factory, "admin-akci", UserRole.Admin);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _admin.Dispose();
        await _factory.DisposeAsync();
        await _baseFactory.DisposeAsync();
    }

    // -------------------------------------------------------------- pomůcky

    private static HttpClient ClientFor(WebApplicationFactory<Program> factory, string login, params UserRole[] roles)
    {
        using var scope = factory.Services.CreateScope();
        var member = NewMember(login);
        member.Roles = roles.Select(r => new MemberRole { Role = r }).ToList();
        var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
        db.Members.Add(member);
        db.SaveChanges();

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", scope.ServiceProvider.GetRequiredService<TokenService>().GenerateToken(member));
        return client;
    }

    private static Member NewMember(string login, string? googleToken = null) => new()
    {
        Name = login, Surname = "Test", Login = login, Email = $"{login}@demizon.test",
        PasswordHash = "x", Gender = Gender.Female,
        GoogleRefreshToken = googleToken,
        GoogleCalendarId = googleToken is null ? null : "primary",
    };

    /// <summary>Člen s propojeným kalendářem, který na akci jde a má v kalendáři její událost.</summary>
    private int SeedAttendee(string login, string googleToken)
    {
        using var db = _baseFactory.NewContext();
        var attendance = new Attendance
        {
            Member = NewMember(login, googleToken),
            EventId = _baseFactory.EventId,
            Date = new DateTime(2026, 6, 1),
            Status = AttendanceStatus.Yes,
            GoogleEventId = $"gcal-{login}",
        };
        db.Attendances.Add(attendance);
        db.SaveChanges();
        return attendance.MemberId;
    }

    private Event StoredEvent()
    {
        using var db = _baseFactory.NewContext();
        return db.Events.AsNoTracking().Single(e => e.Id == _baseFactory.EventId);
    }

    private void StoreInformation(string information)
    {
        using var db = _baseFactory.NewContext();
        db.Events.Single(e => e.Id == _baseFactory.EventId).Information = information;
        db.SaveChanges();
    }

    private Task<HttpResponseMessage> UpdateAsync(object body) =>
        _admin.PutAsJsonAsync($"/api/events/{_baseFactory.EventId}", body);

    private static UpdateEventRequest Update(string? information = null) => new(
        "Přejmenovaná akce", new DateTime(2026, 6, 1, 18, 0, 0), new DateTime(2026, 6, 1, 21, 0, 0),
        null, "None", IsPublic: false, IsCancelled: false, Information: information);

    private static CreateEventRequest Create(string? information = null) => new(
        "Nová akce", new DateTime(2026, 6, 3, 18, 0, 0), new DateTime(2026, 6, 3, 21, 0, 0),
        null, "None", information);

    // ------------------------------------------------------- kdo zakládá

    [Theory]
    [InlineData(UserRole.Admin)]
    [InlineData(UserRole.Leader)]
    public async Task Admin_a_vudce_akci_zalozi(UserRole role)
    {
        using var client = ClientFor(_factory, "zakladatel", role);

        var response = await client.PostAsJsonAsync("/api/events", Create());

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UserRole.ContentManager)]
    [InlineData(UserRole.CostumeKeeper)]
    public async Task Ostatni_akci_nezalozi(UserRole? role)
    {
        using var client = ClientFor(_factory, "clen", role is { } r ? [r] : []);

        var response = await client.PostAsJsonAsync("/api/events", Create());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // ---------------------------------------------------- pokyny k akci

    [Fact]
    public async Task Pokyny_projdou_zalozenim_i_ctenim()
    {
        var created = await _admin.PostAsJsonAsync("/api/events", Create("Sraz v 17:00\nKroje s sebou"));
        var id = (await created.Content.ReadFromJsonAsync<EventDto>())!.Id;

        var detail = await _admin.GetFromJsonAsync<EventDto>($"/api/events/{id}");

        Assert.Equal("Sraz v 17:00\nKroje s sebou", detail!.Information);
    }

    [Fact]
    public async Task Uprava_pokyny_zmeni()
    {
        StoreInformation("Staré pokyny");

        var response = await UpdateAsync(Update("Nové pokyny"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Nové pokyny", (await response.Content.ReadFromJsonAsync<EventDto>())!.Information);
        Assert.Equal("Nové pokyny", StoredEvent().Information);
    }

    /// <summary>Tělo z verze aplikace, která pole ještě nezná.</summary>
    [Fact]
    public async Task Uprava_od_klienta_bez_pole_pokyny_nesmaze()
    {
        StoreInformation("Sraz v 17:00");

        var response = await UpdateAsync(new
        {
            name = "Přejmenovaná akce",
            dateFrom = "2026-06-01T18:00:00",
            dateTo = "2026-06-01T21:00:00",
            place = (string?)null,
            recurrence = "None",
            isPublic = false,
            isCancelled = false,
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Přejmenovaná akce", StoredEvent().Name);
        Assert.Equal("Sraz v 17:00", StoredEvent().Information);
    }

    [Fact]
    public async Task Prazdne_pokyny_se_smazou()
    {
        StoreInformation("Sraz v 17:00");

        await UpdateAsync(Update(""));

        Assert.Null(StoredEvent().Information);
    }

    // -------------------------------------------------------------- měsíc

    [Theory]
    [InlineData("year=2026&month=13")]
    [InlineData("year=2026&month=0")]
    [InlineData("year=0&month=5")]
    [InlineData("year=9999&month=12")]
    [InlineData("year=-1&month=5")]
    [InlineData("year=10000&month=1")]
    [InlineData("")]
    public async Task Neplatny_mesic_je_400(string query)
    {
        var response = await _admin.GetAsync($"/api/events/month?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("year=2026&month=12")]
    [InlineData("year=1&month=1")]
    [InlineData("year=9998&month=12")]
    public async Task Platny_mesic_projde(string query)
    {
        var response = await _admin.GetAsync($"/api/events/month?{query}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ----------------------------------------------------------- kalendář

    [Theory]
    [InlineData(BrokenToken)]
    [InlineData(RevokedToken)]
    public async Task Chyba_kalendare_jednoho_clena_neshodi_upravu_ani_ostatni(string failingToken)
    {
        var failing = SeedAttendee("prvni", failingToken);
        SeedAttendee("druhy", "ok");

        var response = await UpdateAsync(Update());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Přejmenovaná akce", StoredEvent().Name);
        Assert.Equal(["gcal-druhy"], _calendar.Updated);
        Assert.Contains(_log.Messages, m => m.Contains($"člena {failing}"));
        Assert.Equal(failingToken == RevokedToken, IsDisconnected(failing));
    }

    [Theory]
    [InlineData(BrokenToken)]
    [InlineData(RevokedToken)]
    public async Task Chyba_kalendare_jednoho_clena_neshodi_smazani_ani_ostatni(string failingToken)
    {
        var failing = SeedAttendee("prvni", failingToken);
        SeedAttendee("druhy", "ok");

        var response = await _admin.DeleteAsync($"/api/events/{_baseFactory.EventId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(["gcal-druhy"], _calendar.Deleted);
        Assert.Contains(_log.Messages, m => m.Contains($"člena {failing}"));
        Assert.Equal(failingToken == RevokedToken, IsDisconnected(failing));

        await using var db = _baseFactory.NewContext();
        Assert.False(await db.Events.AnyAsync(e => e.Id == _baseFactory.EventId));
        Assert.False(await db.Attendances.AnyAsync(a => a.EventId == _baseFactory.EventId));
    }

    /// <summary>Akce na pátek ruší zkoušku, takže se při založení mažou její události členům.</summary>
    [Fact]
    public async Task Selhane_odpojeni_kalendare_neshodi_zalozeni_akce_ani_ostatni()
    {
        var friday = new DateTime(2026, 6, 12);
        var failing = SeedAttendee("prvni", RevokedToken);
        SeedAttendee("druhy", "ok");
        await using (var db = _baseFactory.NewContext())
        {
            await db.Attendances.ExecuteUpdateAsync(s => s
                .SetProperty(a => a.EventId, (int?)null)
                .SetProperty(a => a.Date, friday));
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_disconnect BEFORE UPDATE ON Members BEGIN SELECT RAISE(ABORT, 'test'); END;");
        }

        var response = await _admin.PostAsJsonAsync("/api/events",
            Create() with { DateFrom = friday.AddHours(18), DateTo = friday.AddHours(21) });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(["gcal-druhy"], _calendar.Deleted);
        Assert.Contains(_log.Messages, m => m.Contains($"Odpojení Google Calendar člena {failing} selhalo"));
    }

    // --------------------------------------------------- ruční připomínka

    /// <summary>Začátek akce je místní čas, v UTC by akce vypadala jako budoucí ještě hodinu nebo dvě.</summary>
    [Theory]
    [InlineData(-30, HttpStatusCode.BadRequest)]
    [InlineData(30, HttpStatusCode.OK)]
    public async Task Rucni_pripominka_akce_jde_poslat_jen_do_zacatku(int minutesToStart, HttpStatusCode expected)
    {
        var start = PragueClock.Now.AddMinutes(minutesToStart);
        await using (var db = _baseFactory.NewContext())
        {
            await db.Events.ExecuteUpdateAsync(s => s
                .SetProperty(e => e.DateFrom, start)
                .SetProperty(e => e.DateTo, start.AddHours(3)));
        }

        var response = await _admin.PostAsync($"/api/events/{_baseFactory.EventId}/notify-missing-attendance", null);

        Assert.Equal(expected, response.StatusCode);
    }

    private bool IsDisconnected(int memberId)
    {
        using var db = _baseFactory.NewContext();
        return db.Members.AsNoTracking().Single(m => m.Id == memberId).GoogleRefreshToken is null;
    }

    // ----------------------------------------------------- neúspěšné smazání

    /// <summary>
    /// Docházka se dřív smazala a uložila zvlášť před akcí, takže po neúspěchu zůstala akce bez ní.
    /// </summary>
    [Fact]
    public async Task Neuspesne_smazani_akce_necha_dochazku_i_udalosti_v_kalendari()
    {
        SeedAttendee("prvni", "ok");
        await using var failing = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEventService>();
            services.AddScoped<IEventService>(sp =>
                new DeleteFailingEventService(ActivatorUtilities.CreateInstance<EventService>(sp)));
        }));
        using var client = ClientFor(failing, "admin-smazani", UserRole.Admin);

        var response = await client.DeleteAsync($"/api/events/{_baseFactory.EventId}");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(_calendar.Deleted);

        await using var db = _baseFactory.NewContext();
        Assert.True(await db.Events.AnyAsync(e => e.Id == _baseFactory.EventId));
        var attendance = await db.Attendances.SingleAsync(a => a.EventId == _baseFactory.EventId);
        Assert.Equal("gcal-prvni", attendance.GoogleEventId);
    }

    // ------------------------------------------------------------ dvojníci

    /// <summary>O chybě rozhoduje token člena, takže v jednom testu jeden selže a druhý projde.</summary>
    private sealed class RecordingCalendar : IGoogleCalendarService
    {
        public List<string> Updated { get; } = [];
        public List<string> Deleted { get; } = [];

        public Task<string?> ExchangeCodeForRefreshTokenAsync(string authorizationCode, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<string?> CreateEventAsync(string refreshToken, string calendarId, DateTime dateFrom,
            DateTime? dateTo, string? eventTitle, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task<bool> UpdateEventAsync(string refreshToken, string calendarId, string googleEventId,
            DateTime dateFrom, DateTime? dateTo, string? eventTitle, CancellationToken ct = default) =>
            Record(Updated, refreshToken, googleEventId);

        public Task<bool> DeleteEventAsync(string refreshToken, string calendarId, string googleEventId,
            CancellationToken ct = default) => Record(Deleted, refreshToken, googleEventId);

        private static Task<bool> Record(List<string> log, string refreshToken, string googleEventId)
        {
            switch (refreshToken)
            {
                case RevokedToken: throw new GoogleTokenRevokedException();
                case BrokenToken: throw new HttpRequestException("Google neodpovídá (dvojník).");
            }

            log.Add(googleEventId);
            return Task.FromResult(true);
        }
    }

    private sealed class DeleteFailingEventService(IEventService inner) : IEventService
    {
        public Task<Event> GetOneAsync(int id) => inner.GetOneAsync(id);
        public IQueryable<Event> GetAll() => inner.GetAll();
        public Task UpdateAsync(int id, Event updatedEvent) => inner.UpdateAsync(id, updatedEvent);
        public Task<Result<int>> CreateAsync(Event newEvent) => inner.CreateAsync(newEvent);
        public Task<Result> DeleteAsync(int id) => Task.FromResult(Result.Fail("Smazání akce selhalo (dvojník)."));
        public Task SetCancelledAsync(int id, bool isCancelled) => inner.SetCancelledAsync(id, isCancelled);
    }

    private sealed class WarningLog : ILoggerProvider, ILogger
    {
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages { get { lock (_messages) return _messages.ToList(); } }

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            lock (_messages) _messages.Add(formatter(state, exception));
        }

        public void Dispose() { }
    }
}
