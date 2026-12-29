using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Demizon.Common;
using Demizon.Common.Exceptions;
using Demizon.Contracts.Events;
using Demizon.Core.Services.Authentication;
using Demizon.Core.Services.Event;
using Demizon.Core.Services.GoogleCalendar;
using Demizon.Core.Services.Notification;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Services.Rehearsal;
using Demizon.Mvc.ViewModels;
using Demizon.Tests.Unit.Infrastructure;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Demizon.Tests.Unit;

/// <summary>
/// <c>EventsController</c>: kdo smí akci založit a měnit, co se stane s pokyny k akci, obsazení,
/// upozornění na změnu a co když při změně akce selže kalendář nebo databáze.
/// </summary>
[Collection("WebHost")]
public class EventsApiTests : IAsyncLifetime
{
    internal const string BrokenToken = "broken";
    internal const string RevokedToken = "revoked";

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

    // --------------------------------------------------------- kdo mění

    private async Task<HttpStatusCode[]> UpdateCancelPublishDeleteAsync(HttpClient client)
    {
        var url = $"/api/events/{_baseFactory.EventId}";
        return
        [
            (await client.PutAsJsonAsync(url, Update())).StatusCode,
            (await client.PatchAsync($"{url}/cancel", null)).StatusCode,
            (await client.PatchAsync($"{url}/public", null)).StatusCode,
            (await client.DeleteAsync(url)).StatusCode,
        ];
    }

    [Fact]
    public async Task Vudce_akci_upravi_zrusi_i_zverejni_ale_nesmaze()
    {
        using var client = ClientFor(_factory, "vudce", UserRole.Leader);

        var statuses = await UpdateCancelPublishDeleteAsync(client);

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.Forbidden], statuses);
        var stored = StoredEvent();
        Assert.Equal("Přejmenovaná akce", stored.Name);
        Assert.True(stored.IsCancelled);
        Assert.True(stored.IsPublic);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UserRole.ContentManager)]
    [InlineData(UserRole.CostumeKeeper)]
    public async Task Ostatni_akci_nezmeni_ani_nesmazou(UserRole? role)
    {
        using var client = ClientFor(_factory, "clen", role is { } r ? [r] : []);

        var statuses = await UpdateCancelPublishDeleteAsync(client);

        Assert.All(statuses, s => Assert.Equal(HttpStatusCode.Forbidden, s));
        Assert.Equal("Testovací vystoupení", StoredEvent().Name);
    }

    // ------------------------------------------------------ sraz a kroj

    private static CreateEventRequest CreateWithMeeting(DateTime start) => Create() with
    {
        DateFrom = start, DateTo = start.AddHours(3),
        MeetingAt = start.AddHours(-1.5), MeetingPlace = "U sokolovny", CostumeNote = "Ženy kopanický",
    };

    private static void AssertMeeting(DateTime start, EventDto? dto)
    {
        Assert.NotNull(dto);
        Assert.Equal(start.AddHours(-1.5), dto.MeetingAt);
        Assert.Equal("U sokolovny", dto.MeetingPlace);
        Assert.Equal("Ženy kopanický", dto.CostumeNote);
    }

    [Fact]
    public async Task Sraz_a_kroj_se_zalozi_a_vrati_v_detailu_mesici_i_nadchazejicich()
    {
        var start = PragueClock.Now.Date.AddDays(10).AddHours(18);

        var created = await _admin.PostAsJsonAsync("/api/events", CreateWithMeeting(start));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<EventDto>())!.Id;

        var detail = await _admin.GetStringAsync($"/api/events/{id}");
        var month = await _admin.GetFromJsonAsync<List<EventDto>>(
            $"/api/events/month?year={start.Year}&month={start.Month}");
        var upcoming = await _admin.GetFromJsonAsync<List<EventDto>>("/api/events/upcoming");

        // Místní čas bez posunu, klient ho nesmí přepočítávat.
        Assert.Contains($"\"meetingAt\":\"{start.AddHours(-1.5):yyyy-MM-ddTHH:mm:ss}\"", detail);
        AssertMeeting(start, JsonSerializer.Deserialize<EventDto>(detail, JsonSerializerOptions.Web));
        AssertMeeting(start, month!.Single(e => e.Id == id));
        AssertMeeting(start, upcoming!.Single(e => e.Id == id));
    }

    [Fact]
    public async Task Sraz_a_kroj_se_upravi_a_null_je_smaze()
    {
        await UpdateAsync(Update() with
        {
            MeetingAt = new DateTime(2026, 5, 31, 8, 0, 0), MeetingPlace = "Nádraží", CostumeNote = "Muži bez vesty",
        });
        var changed = StoredEvent();

        var response = await UpdateAsync(Update());
        var cleared = StoredEvent();

        Assert.Equal(new DateTime(2026, 5, 31, 8, 0, 0), changed.MeetingAt);
        Assert.Equal("Nádraží", changed.MeetingPlace);
        Assert.Equal("Muži bez vesty", changed.CostumeNote);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(cleared.MeetingAt);
        Assert.Null(cleared.MeetingPlace);
        Assert.Null(cleared.CostumeNote);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Prazdny_text_srazu_a_kroje_se_ulozi_jako_null(string empty)
    {
        var created = await _admin.PostAsJsonAsync("/api/events",
            Create() with { MeetingPlace = empty, CostumeNote = empty });
        var id = (await created.Content.ReadFromJsonAsync<EventDto>())!.Id;
        await UpdateAsync(Update() with { MeetingPlace = empty, CostumeNote = empty });

        await using var db = _baseFactory.NewContext();
        var stored = await db.Events.AsNoTracking()
            .Where(e => e.Id == id || e.Id == _baseFactory.EventId).ToListAsync();
        Assert.Equal(2, stored.Count);
        Assert.All(stored, e => Assert.Null(e.MeetingPlace));
        Assert.All(stored, e => Assert.Null(e.CostumeNote));
    }

    [Fact]
    public async Task Sraz_po_zacatku_akce_odmitne_zalozeni_i_upravu()
    {
        var create = Create();
        var update = Update();

        var created = await _admin.PostAsJsonAsync("/api/events",
            create with { MeetingAt = create.DateFrom.AddMinutes(1) });
        var updated = await UpdateAsync(update with { MeetingAt = update.DateFrom.AddMinutes(1) });

        foreach (var response in new[] { created, updated })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Sraz nemůže být po začátku akce.", body.GetProperty("error").GetString());
        }

        Assert.Equal("Testovací vystoupení", StoredEvent().Name);
    }

    [Fact]
    public async Task Sraz_presne_na_zacatku_akce_projde()
    {
        var update = Update();

        var response = await UpdateAsync(update with { MeetingAt = update.DateFrom });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Webový formulář posílá zpátky celou akci, takže co ViewModel nenese, to uložení smaže.</summary>
    [Fact]
    public async Task Ulozeni_z_weboveho_formulare_sraz_a_kroj_nesmaze()
    {
        var update = Update();
        await UpdateAsync(update with
        {
            MeetingAt = update.DateFrom.AddHours(-1), MeetingPlace = "Nádraží", CostumeNote = "Muži bez vesty",
        });

        var form = StoredEvent().ToViewModel();
        form.Name = "Z formuláře";
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IEventService>()
                .UpdateAsync(_baseFactory.EventId, form.ToEntity());
        }

        var stored = StoredEvent();
        Assert.Equal("Z formuláře", stored.Name);
        Assert.Equal(update.DateFrom.AddHours(-1), stored.MeetingAt);
        Assert.Equal("Nádraží", stored.MeetingPlace);
        Assert.Equal("Muži bez vesty", stored.CostumeNote);
    }

    // ------------------------------------------------------------- obsazení

    [Fact]
    public async Task Obsazeni_vidi_bezny_clen_v_novem_tvaru()
    {
        var attendee = SeedAttendee("alena", "ok");
        using var client = ClientFor(_factory, "clen");

        var body = await client.GetFromJsonAsync<JsonElement>($"/api/events/{_baseFactory.EventId}/attendees");

        var members = body.GetProperty("members").EnumerateArray().ToList();
        var answered = members.Single(m => m.GetProperty("memberId").GetInt32() == attendee);
        Assert.Equal("alena Test", answered.GetProperty("fullName").GetString());
        Assert.Equal("women", answered.GetProperty("section").GetString());
        Assert.Equal("yes", answered.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, answered.GetProperty("comment").ValueKind);

        var silent = members.Single(m => m.GetProperty("memberId").GetInt32() == _baseFactory.MemberId);
        Assert.Equal("men", silent.GetProperty("section").GetString());
        Assert.Equal(JsonValueKind.Null, silent.GetProperty("status").ValueKind);
    }

    [Fact]
    public async Task Obsazeni_neexistujici_akce_je_404()
    {
        var response = await _admin.GetAsync("/api/events/9999/attendees");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // -------------------------------------------------- upozornění na změnu

    private int SeedAnswer(string login, AttendanceStatus? status)
    {
        using var db = _baseFactory.NewContext();
        var member = NewMember(login);
        if (status is { } s)
            member.Attendances.Add(new Attendance { EventId = _baseFactory.EventId, Date = DateTime.Today, Status = s });
        db.Members.Add(member);
        db.SaveChanges();
        return member.Id;
    }

    private async Task<List<SentNotification>> SentAsync()
    {
        await using var db = _baseFactory.NewContext();
        return await db.SentNotifications.AsNoTracking().ToListAsync();
    }

    private static UpdateEventRequest UpdateStartingAt(DateTime start) =>
        Update() with { DateFrom = start, DateTo = start.AddHours(3) };

    private static Task<HttpResponseMessage> UpdateAndNotifyAsync(HttpClient client, int eventId, UpdateEventRequest body) =>
        client.PutAsJsonAsync($"/api/events/{eventId}?notify=true", body);

    [Fact]
    public async Task Uprava_s_notify_upozorni_vsechny_krome_neprijdu()
    {
        var yes = SeedAnswer("jde", AttendanceStatus.Yes);
        var maybe = SeedAnswer("nevi", AttendanceStatus.Maybe);
        var silent = SeedAnswer("mlci", null);
        var no = SeedAnswer("nejde", AttendanceStatus.No);

        var response = await UpdateAndNotifyAsync(_admin, _baseFactory.EventId,
            UpdateStartingAt(PragueClock.Now.AddMinutes(30)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sent = await SentAsync();
        Assert.All(sent, n => Assert.Equal(NotificationType.EventChanged, n.NotificationType));
        Assert.All(sent, n => Assert.Equal(_baseFactory.EventId, n.EventId));
        var recipients = sent.Select(n => n.MemberId).ToList();
        Assert.Equal(recipients.Distinct().Count(), recipients.Count);
        Assert.Contains(yes, recipients);
        Assert.Contains(maybe, recipients);
        Assert.Contains(silent, recipients);
        Assert.Contains(_baseFactory.MemberId, recipients);
        Assert.DoesNotContain(no, recipients);
    }

    [Fact]
    public async Task Uprava_bez_notify_nikoho_neupozorni()
    {
        await UpdateAsync(UpdateStartingAt(PragueClock.Now.AddDays(10)));

        Assert.Empty(await SentAsync());
    }

    [Fact]
    public async Task Zrusena_akce_o_zmene_neupozorni()
    {
        var response = await UpdateAndNotifyAsync(_admin, _baseFactory.EventId,
            UpdateStartingAt(PragueClock.Now.AddDays(10)) with { IsCancelled = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await SentAsync());
    }

    /// <summary>Začátek akce je místní čas, v UTC by akce vypadala jako budoucí ještě hodinu nebo dvě.</summary>
    [Fact]
    public async Task Probehla_akce_o_zmene_neupozorni()
    {
        var response = await UpdateAndNotifyAsync(_admin, _baseFactory.EventId,
            UpdateStartingAt(PragueClock.Now.AddMinutes(-30)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await SentAsync());
    }

    [Fact]
    public async Task Selhani_odeslani_neshodi_ulozenou_upravu()
    {
        await using var failing = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPushSubscriptionService>();
            services.AddSingleton<IPushSubscriptionService, FailingSubscriptions>();
        }));
        using var client = ClientFor(failing, "admin-push", UserRole.Admin);

        var response = await UpdateAndNotifyAsync(client, _baseFactory.EventId,
            UpdateStartingAt(PragueClock.Now.AddDays(10)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Přejmenovaná akce", StoredEvent().Name);
        Assert.Contains(_log.Messages, m => m.Contains("Změna akce"));
        Assert.Empty(await SentAsync());
    }

    /// <summary>Jde až na HTTP vrstvu Firebase, takže hlídá i titulek a to, že se text opravdu odešle.</summary>
    [Fact]
    public async Task Uprava_s_notify_odesle_push_s_nazvem_datem_a_srazem()
    {
        var yes = SeedAnswer("jde", AttendanceStatus.Yes);
        var no = SeedAnswer("nejde", AttendanceStatus.No);
        await using (var db = _baseFactory.NewContext())
        {
            db.DeviceTokens.AddRange(
                new DeviceToken { MemberId = yes, Token = "mobil-jde" },
                new DeviceToken { MemberId = no, Token = "mobil-nejde" });
            await db.SaveChangesAsync();
        }

        var start = PragueClock.Now.Date.AddDays(10).AddHours(18);
        var meetingAt = start.AddHours(-2);
        var http = new RecordingFirebaseHttp();
        // Výchozí aplikace je jedna na proces, host si ji při startu mohl založit podle konfigurace.
        FirebaseApp.DefaultInstance?.Delete();
        var firebase = FirebaseApp.Create(new AppOptions
        {
            Credential = GoogleCredential.FromAccessToken("test"),
            ProjectId = "test",
            HttpClientFactory = http,
        });
        try
        {
            var response = await UpdateAndNotifyAsync(_admin, _baseFactory.EventId,
                UpdateStartingAt(start) with { MeetingAt = meetingAt, MeetingPlace = "Nádraží" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            firebase.Delete();
        }

        var message = JsonDocument.Parse(Assert.Single(http.Bodies)).RootElement.GetProperty("message");
        Assert.Equal("mobil-jde", message.GetProperty("token").GetString());
        var notification = message.GetProperty("notification");
        Assert.Equal("Změna akce", notification.GetProperty("title").GetString());
        Assert.Equal(
            $"Přejmenovaná akce – {start:d. M. yyyy}. Sraz {meetingAt:d. M.} v 16:00, Nádraží",
            notification.GetProperty("body").GetString());
    }

    [Theory]
    [InlineData(true, "Nádraží", "Hody – 1. 6. 2026. Sraz 31. 5. v 8:05, Nádraží")]
    [InlineData(true, null, "Hody – 1. 6. 2026. Sraz 31. 5. v 8:05")]
    [InlineData(false, "Nádraží", "Hody – 1. 6. 2026. Sraz: Nádraží")]
    [InlineData(false, null, "Hody – 1. 6. 2026")]
    public void Text_upozorneni_nese_nazev_datum_a_sraz(bool hasMeetingTime, string? place, string expected)
    {
        var ev = new Event
        {
            Name = "Hody",
            DateFrom = new DateTime(2026, 6, 1, 18, 0, 0),
            MeetingAt = hasMeetingTime ? new DateTime(2026, 5, 31, 8, 5, 0) : null,
            MeetingPlace = place,
        };

        Assert.Equal(expected, RehearsalWorkflow.EventChangedBody(ev));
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

    // ------------------------------------------------------ nadcházející akce

    /// <summary>Po pražské půlnoci je v UTC ještě včera a včerejší akce by v seznamu zůstala.</summary>
    [Theory]
    [InlineData("2026-07-14T21:59:00Z", 14)]
    [InlineData("2026-07-14T22:01:00Z", 15)]
    [InlineData("2026-12-14T22:59:00Z", 14)]
    [InlineData("2026-12-14T23:01:00Z", 15)]
    public async Task Nadchazejici_akce_zacinaji_prazskym_dnem(string utcNow, int firstDay)
    {
        var now = DateTimeOffset.Parse(utcNow, CultureInfo.InvariantCulture);
        await using (var db = _baseFactory.NewContext())
        {
            for (var day = 13; day <= 15; day++)
            {
                var start = new DateTime(now.Year, now.Month, day, 18, 0, 0);
                db.Events.Add(new Event { Name = $"Den {day}", DateFrom = start, DateTo = start.AddHours(2) });
            }

            await db.SaveChangesAsync();
        }

        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<TimeProvider>(new FixedTime(now))));
        using var client = ClientFor(factory, "clen-pulnoc");

        var events = await client.GetFromJsonAsync<List<EventDto>>("/api/events/upcoming");

        Assert.Equal(new DateTime(now.Year, now.Month, firstDay, 18, 0, 0), events![0].DateFrom);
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
    internal sealed class RecordingCalendar : IGoogleCalendarService
    {
        public List<string> Updated { get; } = [];
        public List<string> Deleted { get; } = [];
        public List<DateTime> UpdatedDates { get; } = [];

        public Task<string?> ExchangeCodeForRefreshTokenAsync(string authorizationCode, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<string?> CreateEventAsync(string refreshToken, string calendarId, DateTime dateFrom,
            DateTime? dateTo, string? eventTitle, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task<bool> UpdateEventAsync(string refreshToken, string calendarId, string googleEventId,
            DateTime dateFrom, DateTime? dateTo, string? eventTitle, CancellationToken ct = default)
        {
            UpdatedDates.Add(dateFrom);
            return Record(Updated, refreshToken, googleEventId);
        }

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

    internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Podvržená HTTP vrstva pod skutečným Firebase klientem.</summary>
    internal sealed class RecordingFirebaseHttp : Google.Apis.Http.HttpClientFactory
    {
        public List<string> Bodies { get; } = [];

        /// <summary>Zavolá se před odpovědí na každou zprávu.</summary>
        public Func<Task> OnSend { get; init; } = () => Task.CompletedTask;

        protected override HttpMessageHandler CreateHandler(Google.Apis.Http.CreateHttpClientArgs args) => new Handler(Bodies, OnSend);

        private sealed class Handler(List<string> bodies, Func<Task> onSend) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                await onSend();
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = JsonContent.Create(new { name = "projects/test/messages/1" }),
                };
            }
        }
    }

    private sealed class FailingSubscriptions : IPushSubscriptionService
    {
        public Task<List<PushSubscription>> GetByMemberAsync(int memberId) =>
            throw new InvalidOperationException("Push nejde odeslat (dvojník).");

        public Task<PushSubscription?> FindAsync(int memberId, string endpoint) => throw new NotSupportedException();
        public Task AddAsync(PushSubscription subscription) => throw new NotSupportedException();
        public Task RemoveAsync(int memberId, string endpoint) => throw new NotSupportedException();
        public Task<List<PushSubscription>> GetAllAsync() => throw new NotSupportedException();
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
