using System.Net;
using System.Text;
using Demizon.Common.Configuration;
using Demizon.Core.Services.GoogleCalendar;
using Google.Apis.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Demizon.Tests.Unit.Fakes;

/// <summary>
/// Podvržená HTTP vrstva pod skutečnou <see cref="GoogleCalendarService"/>. Google klient
/// si přes ni postaví obě volání (obnovu tokenu i kalendář), takže se nejde na síť.
/// </summary>
public sealed class FakeGoogleHttp : HttpClientFactory
{
    public bool TokenRevoked { get; set; }

    public HttpStatusCode CalendarStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>Jiná odpověď jen pro mazání. Null = stejná jako <see cref="CalendarStatus"/>.</summary>
    public HttpStatusCode? DeleteStatus { get; set; }

    /// <summary>Metody volané na kalendáři (bez obnovy tokenu).</summary>
    public List<string> CalendarCalls { get; } = [];

    public GoogleCalendarService CreateService() => new(
        Options.Create(new GoogleCalendarSettings
        {
            ClientId = "test-client",
            ClientSecret = "test-secret",
            RedirectUri = "http://localhost",
        }),
        Options.Create(new RehearsalSettings()),
        NullLogger<GoogleCalendarService>.Instance,
        this);

    protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => new Handler(this);

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        if (request.RequestUri!.AbsolutePath.EndsWith("/token", StringComparison.Ordinal))
        {
            return TokenRevoked
                ? Json(HttpStatusCode.BadRequest,
                    """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""")
                : Json(HttpStatusCode.OK, """{"access_token":"test","expires_in":3600,"token_type":"Bearer"}""");
        }

        CalendarCalls.Add(request.Method.Method);
        var status = request.Method == HttpMethod.Delete ? DeleteStatus ?? CalendarStatus : CalendarStatus;
        return status == HttpStatusCode.OK
            ? Json(HttpStatusCode.OK, """{"id":"google-id-1"}""")
            : Json(status, """{"error":{"code":0,"message":"test"}}""");
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class Handler(FakeGoogleHttp owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = owner.Respond(request);
            response.RequestMessage = request;
            return Task.FromResult(response);
        }
    }
}
