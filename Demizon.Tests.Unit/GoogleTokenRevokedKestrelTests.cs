using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Demizon.Dal.Entities;
using Demizon.Tests.Unit.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Demizon.Tests.Unit;

/// <summary>
/// Odvolaný token přes skutečný Kestrel: ten na rozdíl od <c>TestServer</c> odmítne hlavičku se znaky mimo ASCII,
/// takže uložená docházka skončila odpovědí 500.
/// </summary>
[Collection("WebHost")]
public class GoogleTokenRevokedKestrelTests : IDisposable
{
    private readonly CalendarApiFactory _baseFactory = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public GoogleTokenRevokedKestrelTests()
    {
        _baseFactory.State.ThrowTokenRevoked = true;
        _factory = _baseFactory.WithWebHostBuilder(_ => { });
        _factory.UseKestrel(0);
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", _baseFactory.MemberToken());
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _baseFactory.Dispose();
    }

    [Theory]
    [InlineData("PUT", false)]
    [InlineData("PUT", true)]
    [InlineData("DELETE", false)]
    [InlineData("DELETE", true)]
    public async Task Odpoved_projde_a_nese_kod_odpojeni(string method, bool rehearsal)
    {
        await using (var db = _baseFactory.NewContext())
        {
            db.Attendances.Add(new Attendance
            {
                MemberId = _baseFactory.MemberId,
                EventId = rehearsal ? null : _baseFactory.EventId,
                Date = new DateTime(2026, 6, 12),
                Status = AttendanceStatus.Yes,
                GoogleEventId = "google-id-1",
            });
            await db.SaveChangesAsync();
        }

        var url = rehearsal
            ? "/api/attendances/rehearsal?date=2026-06-12"
            : $"/api/attendances/{_baseFactory.EventId}";
        var response = method == "PUT"
            ? await _client.PutAsJsonAsync(url, new { status = "no", comment = (string?)null, activityRole = (string?)null })
            : await _client.DeleteAsync(url);

        Assert.Equal("Kestrel", response.Headers.Server.ToString());
        Assert.Equal(method == "PUT" ? HttpStatusCode.OK : HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("gcal-disconnected", Assert.Single(response.Headers.GetValues("X-GCal-Warning")));
    }
}
