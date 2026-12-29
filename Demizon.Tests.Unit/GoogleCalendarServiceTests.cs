using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Demizon.Common.Exceptions;
using Demizon.Core.Services.GoogleCalendar;
using Demizon.Dal.Entities;
using Demizon.Mvc.Controllers.Api;
using Demizon.Tests.Unit.Fakes;
using Demizon.Tests.Unit.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Demizon.Tests.Unit;

/// <summary>
/// Skutečná <see cref="GoogleCalendarService"/> nad podvrženou HTTP vrstvou. Dvojník
/// celé služby odvolaný token vždycky házel, takže nepoznal, že ho ta skutečná spolkla.
/// </summary>
public class GoogleCalendarServiceTests
{
    private static readonly DateTime Day = new(2026, 6, 12);

    private static Task<string?> CreateAsync(GoogleCalendarService s) =>
        s.CreateEventAsync("refresh", "primary", Day, null, "Zkouška");

    private static Task<bool> UpdateAsync(GoogleCalendarService s) =>
        s.UpdateEventAsync("refresh", "primary", "id", Day, null, "Zkouška");

    private static Task<bool> DeleteAsync(GoogleCalendarService s) =>
        s.DeleteEventAsync("refresh", "primary", "id");

    [Fact]
    public async Task Odvolany_token_projde_k_volajicimu_z_create_update_i_delete()
    {
        var http = new FakeGoogleHttp { TokenRevoked = true };
        using var service = http.CreateService();

        await Assert.ThrowsAsync<GoogleTokenRevokedException>(() => CreateAsync(service));
        await Assert.ThrowsAsync<GoogleTokenRevokedException>(() => UpdateAsync(service));
        await Assert.ThrowsAsync<GoogleTokenRevokedException>(() => DeleteAsync(service));
        Assert.Empty(http.CalendarCalls);
    }

    [Fact]
    public async Task Jina_chyba_Google_vraci_null_nebo_false()
    {
        var http = new FakeGoogleHttp { CalendarStatus = HttpStatusCode.InternalServerError };
        using var service = http.CreateService();

        Assert.Null(await CreateAsync(service));
        Assert.False(await UpdateAsync(service));
        Assert.False(await DeleteAsync(service));
        Assert.Equal(["POST", "PATCH", "DELETE"], http.CalendarCalls);
    }

    [Fact]
    public async Task Uspech_vraci_ID_a_true()
    {
        using var service = new FakeGoogleHttp().CreateService();

        Assert.Equal("google-id-1", await CreateAsync(service));
        Assert.True(await UpdateAsync(service));
        Assert.True(await DeleteAsync(service));
    }

    [Fact]
    public async Task Smazani_uz_neexistujici_udalosti_je_uspech()
    {
        using var service = new FakeGoogleHttp { CalendarStatus = HttpStatusCode.NotFound }.CreateService();

        Assert.True(await DeleteAsync(service));
    }
}

/// <summary>Odvolaný token přes celý host: docházka se uloží nebo smaže a člen se odpojí.</summary>
[Collection("WebHost")]
public class GoogleTokenRevokedApiTests : IDisposable
{
    private readonly FakeGoogleHttp _http = new() { TokenRevoked = true };
    private readonly RecordingLogger<AttendancesController> _log = new();
    private readonly CalendarApiFactory _factory = new();
    private readonly HttpClient _client;

    public GoogleTokenRevokedApiTests()
    {
        _client = _factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<IGoogleCalendarService>();
            services.AddTransient<IGoogleCalendarService>(_ => _http.CreateService());
            services.AddSingleton<ILogger<AttendancesController>>(_log);
        })).CreateClient();
        _client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _factory.MemberToken());
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private async Task SeedAttendanceWithEventAsync()
    {
        await using var db = _factory.NewContext();
        db.Attendances.Add(new Attendance
        {
            MemberId = _factory.MemberId,
            EventId = _factory.EventId,
            Date = new DateTime(2026, 6, 1, 18, 0, 0),
            Status = AttendanceStatus.Yes,
            GoogleEventId = "google-id-1",
        });
        await db.SaveChangesAsync();
    }

    private async Task FailDisconnectAsync()
    {
        await using var db = _factory.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER fail_disconnect BEFORE UPDATE ON Members BEGIN SELECT RAISE(ABORT, 'test'); END;");
    }

    private async Task<Attendance?> StoredAsync()
    {
        await using var db = _factory.NewContext();
        return await db.Attendances.AsNoTracking().SingleOrDefaultAsync(a => a.EventId == _factory.EventId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/member/{0}")]
    public async Task Ulozeni_dochazky_projde_a_clen_se_odpoji(string suffix)
    {
        await SeedAttendanceWithEventAsync();

        var response = await _client.PutAsJsonAsync(
            $"/api/attendances/{_factory.EventId}{string.Format(suffix, _factory.MemberId)}",
            new { status = "no", comment = (string?)null, activityRole = (string?)null });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var stored = await StoredAsync();
        Assert.Equal(AttendanceStatus.No, stored!.Status);
        // Událost v kalendáři zůstala, po novém propojení se podle ID dá smazat.
        Assert.Equal("google-id-1", stored.GoogleEventId);

        await using var db = _factory.NewContext();
        Assert.Null((await db.Members.SingleAsync(m => m.Id == _factory.MemberId)).GoogleRefreshToken);
    }

    /// <summary>
    /// Neúspěšné odpojení zahodí rozpracované změny v kontextu, takže se docházka nesmí ukládat až po něm.
    /// </summary>
    [Theory]
    [InlineData("/api/attendances/{0}")]
    [InlineData("/api/attendances/{0}/member/{1}")]
    [InlineData("/api/attendances/rehearsal?date=2026-06-12")]
    public async Task Selhane_odpojeni_ulozeni_dochazky_neshodi_a_zaloguje_se(string url)
    {
        await SeedAttendanceWithEventAsync();
        if (url.Contains("rehearsal"))
        {
            await using var db = _factory.NewContext();
            await db.Attendances.ExecuteUpdateAsync(s => s
                .SetProperty(a => a.EventId, (int?)null)
                .SetProperty(a => a.Date, new DateTime(2026, 6, 12)));
        }

        await FailDisconnectAsync();

        var response = await _client.PutAsJsonAsync(string.Format(url, _factory.EventId, _factory.MemberId),
            new { status = "no", comment = "Nemůžu", activityRole = (string?)null });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("X-GCal-Warning"));
        await using var verify = _factory.NewContext();
        var stored = await verify.Attendances.SingleAsync();
        Assert.Equal(AttendanceStatus.No, stored.Status);
        Assert.Equal("Nemůžu", stored.Comment);
        Assert.Contains(_log.Messages, m => m.Level == LogLevel.Error && m.Text.Contains("Odpojení Google Calendar"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Smazani_dochazky_zaloguje_osirelou_udalost_kdyz_ji_Google_nesmazal(bool deleteFails)
    {
        await SeedAttendanceWithEventAsync();
        _http.TokenRevoked = false;
        _http.DeleteStatus = deleteFails ? HttpStatusCode.InternalServerError : null;

        var response = await _client.DeleteAsync($"/api/attendances/{_factory.EventId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(await StoredAsync());
        Assert.Equal(deleteFails, _log.Messages.Any(m =>
            m.Level == LogLevel.Error && m.Text.Contains("google-id-1") && m.Text.Contains("osiřelá")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Smazani_dochazky_projde_a_clen_se_odpoji(bool rehearsal, bool disconnectFails)
    {
        await SeedAttendanceWithEventAsync();
        await using (var db = _factory.NewContext())
        {
            if (rehearsal)
            {
                await db.Attendances.ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.EventId, (int?)null)
                    .SetProperty(a => a.Date, new DateTime(2026, 6, 12)));
            }

        }

        if (disconnectFails)
            await FailDisconnectAsync();

        var response = await _client.DeleteAsync(rehearsal
            ? "/api/attendances/rehearsal?date=2026-06-12"
            : $"/api/attendances/{_factory.EventId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var verify = _factory.NewContext();
        Assert.Empty(await verify.Attendances.ToListAsync());
        var member = await verify.Members.SingleAsync(m => m.Id == _factory.MemberId);
        Assert.Equal(disconnectFails, member.GoogleRefreshToken is not null);
        Assert.Equal(!disconnectFails, response.Headers.Contains("X-GCal-Warning"));
        // Selhané odpojení nesmí zmizet beze stopy.
        Assert.Equal(disconnectFails, !_log.Exceptions.IsEmpty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Log_o_zruseni_neulozene_udalosti_odpovida_skutecnosti(bool deleteFails)
    {
        _http.TokenRevoked = false;
        _http.DeleteStatus = deleteFails ? HttpStatusCode.InternalServerError : null;
        _factory.State.FailAttendanceWrites = true;

        await _client.PutAsJsonAsync($"/api/attendances/{_factory.EventId}",
            new { status = "yes", comment = (string?)null, activityRole = (string?)null });

        Assert.Equal(["POST", "DELETE"], _http.CalendarCalls);
        Assert.Equal(!deleteFails, _log.Messages.Any(m => m.Text.Contains("zrušena právě vytvořená")));
        Assert.Equal(deleteFails, _log.Messages.Any(m =>
            m.Level == LogLevel.Error && m.Text.Contains("nepodařilo zrušit")));
    }
}
