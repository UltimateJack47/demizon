using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Demizon.Common.Configuration;
using Demizon.Contracts.Events;
using Demizon.Core.Services.Authentication;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Tests.Unit.Fakes;
using Demizon.Tests.Unit.Infrastructure;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Demizon.Tests.Unit;

/// <summary>
/// <c>/api/events/{id}/program</c>: kdo smí co, stavové kódy, smazání akce s programem a upozornění členům.
/// Pravidla ukládání a souběh hlídá <c>EventProgramServiceTests</c>.
/// </summary>
[Collection("WebHost")]
public class EventProgramApiTests : IAsyncLifetime
{
    private readonly CalendarApiFactory _factory = new();
    private HttpClient _leader = null!;
    private int _danceId;

    private string Url => $"/api/events/{_factory.EventId}/program";

    public async Task InitializeAsync()
    {
        _leader = ClientFor(_factory, "vudce-programu", UserRole.Leader);
        await using var db = _factory.NewContext();
        var dance = new Dance { Name = "Verbuňk" };
        db.Dances.Add(dance);
        await db.SaveChangesAsync();
        _danceId = dance.Id;
    }

    public Task DisposeAsync()
    {
        _leader.Dispose();
        _factory.Dispose();
        return Task.CompletedTask;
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

    private static Member NewMember(string login) => new()
    {
        Name = login, Surname = "Test", Login = login, Email = $"{login}@demizon.test", PasswordHash = "x",
    };

    private static EventProgramItemDto Text(string title, int? minutes = null) => new("text", null, title, null, minutes);

    private async Task<EventProgramDto> GetAsync() => (await _leader.GetFromJsonAsync<EventProgramDto>(Url))!;

    private async Task<EventProgramDto> SaveAsync(params EventProgramItemDto[] items)
    {
        var response = await _leader.PutAsJsonAsync(
            Url, new UpdateEventProgramRequest((await GetAsync()).Version, [.. items]));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<EventProgramDto>())!;
    }

    private static async Task<string?> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();

    private async Task MoveEventAsync(DateTime from, DateTime to, bool isCancelled = false)
    {
        await using var db = _factory.NewContext();
        await db.Events.Where(e => e.Id == _factory.EventId).ExecuteUpdateAsync(s => s
            .SetProperty(e => e.DateFrom, from)
            .SetProperty(e => e.DateTo, to)
            .SetProperty(e => e.IsCancelled, isCancelled));
    }

    private Task MoveEventToFutureAsync()
    {
        var start = PragueClock.Now.Date.AddDays(10).AddHours(18);
        return MoveEventAsync(start, start.AddHours(3));
    }

    // ------------------------------------------------------ čtení a uložení

    [Fact]
    public async Task Program_se_ulozi_a_vrati_v_dohodnutem_tvaru()
    {
        var saved = await SaveAsync(
            new EventProgramItemDto("heading", null, "Sobota 14:00", null, null),
            new EventProgramItemDto("dance", _danceId, "", "sólo Petr", 5),
            Text("Slovo"));

        var body = await _leader.GetFromJsonAsync<JsonElement>(Url);
        Assert.Equal(saved.Version, body.GetProperty("version").GetString());
        Assert.Equal(5, body.GetProperty("totalMinutes").GetInt32());
        Assert.Equal(1, body.GetProperty("itemsWithoutMinutes").GetInt32());
        var expected = new[]
        {
            new EventProgramItemDto("heading", null, "Sobota 14:00", null, null),
            new EventProgramItemDto("dance", _danceId, "Verbuňk", "sólo Petr", 5),
            Text("Slovo"),
        };
        Assert.Equal(expected, body.GetProperty("items").Deserialize<EventProgramItemDto[]>(JsonSerializerOptions.Web));
        Assert.Equal(expected, saved.Items);
    }

    [Fact]
    public async Task Akce_bez_programu_vrati_prazdny_seznam_a_neexistujici_404()
    {
        Assert.Empty((await GetAsync()).Items);

        const string missing = "/api/events/99999/program";
        Assert.Equal(HttpStatusCode.NotFound, (await _leader.GetAsync(missing)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _leader.PutAsJsonAsync(missing, new UpdateEventProgramRequest("x", [Text("A")]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _leader.PostAsync($"{missing}/notify", null)).StatusCode);
    }

    [Theory]
    [InlineData("text", "", null, "Položka 1: chybí název.")]
    [InlineData("heading", "Blok", 5, "Položka 1: nadpis nemá minuty.")]
    [InlineData("text", "A", 601, "Položka 1: minuty musí být od 1 do 600.")]
    [InlineData("dance", "A", null, "Položka 1: tanec v katalogu není.")]
    [InlineData("song", "A", null, "Položka 1: neplatný druh.")]
    [InlineData("0", "A", null, "Položka 1: neplatný druh.")]
    public async Task Neplatna_polozka_je_400_s_ceskym_textem(string kind, string title, int? minutes, string error)
    {
        var response = await _leader.PutAsJsonAsync(Url, new UpdateEventProgramRequest(
            (await GetAsync()).Version, [new EventProgramItemDto(kind, null, title, null, minutes)]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(error, await ErrorAsync(response));
        Assert.Empty((await GetAsync()).Items);
    }

    [Theory]
    [InlineData("""{"version":"x"}""")]
    [InlineData("""{"items":[]}""")]
    [InlineData("""{"version":"x","items":[null]}""")]
    [InlineData("""{"version":"x","items":[{"kind":"text"}]}""")]
    public async Task Neuplny_pozadavek_je_400(string json)
    {
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        Assert.Equal(HttpStatusCode.BadRequest, (await _leader.PutAsync(Url, content)).StatusCode);
    }

    [Fact]
    public async Task Ulozeni_se_starou_verzi_je_409_a_nic_nezmeni()
    {
        var empty = await GetAsync();
        await SaveAsync(Text("První"));

        var response = await _leader.PutAsJsonAsync(Url, new UpdateEventProgramRequest(empty.Version, [Text("Druhý")]));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.False(string.IsNullOrWhiteSpace(await ErrorAsync(response)));
        Assert.Equal("První", Assert.Single((await GetAsync()).Items).Title);
    }

    // ------------------------------------------------------------ oprávnění

    [Fact]
    public async Task Neprihlaseny_dostane_401_na_vsechno()
    {
        using var client = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Url)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await client.PutAsJsonAsync(Url, new UpdateEventProgramRequest("x", []))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync($"{Url}/notify", null)).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UserRole.ContentManager)]
    [InlineData(UserRole.CostumeKeeper)]
    public async Task Ostatni_program_jen_ctou(UserRole? role)
    {
        await MoveEventToFutureAsync();
        var saved = await SaveAsync(Text("Příchod"));
        using var client = ClientFor(_factory, "clen", role is { } r ? [r] : []);

        Assert.Equal("Příchod", Assert.Single((await client.GetFromJsonAsync<EventProgramDto>(Url))!.Items).Title);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await client.PutAsJsonAsync(Url, new UpdateEventProgramRequest(saved.Version, []))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Url}/notify", null)).StatusCode);
        Assert.Equal(saved.Version, (await GetAsync()).Version);
        Assert.Empty(await SentAsync());
    }

    [Theory]
    [InlineData(UserRole.Admin)]
    [InlineData(UserRole.Leader)]
    public async Task Admin_a_vudce_ulozi_i_upozorni(UserRole role)
    {
        await MoveEventToFutureAsync();
        using var client = ClientFor(_factory, "spravce", role);

        var saved = await client.PutAsJsonAsync(
            Url, new UpdateEventProgramRequest((await GetAsync()).Version, [Text("Příchod")]));

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{Url}/notify", null)).StatusCode);
    }

    // --------------------------------------------------------- smazání akce

    [Fact]
    public async Task Smazani_akce_smaze_i_program()
    {
        await SaveAsync(Text("Příchod"), new EventProgramItemDto("dance", _danceId, "", null, null));
        using var admin = ClientFor(_factory, "admin-mazani", UserRole.Admin);

        var response = await admin.DeleteAsync($"/api/events/{_factory.EventId}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await using var db = _factory.NewContext();
        Assert.False(await db.EventProgramItems.AnyAsync());
        Assert.True(await db.Dances.AnyAsync(d => d.Id == _danceId));
    }

    // ----------------------------------------------------------- upozornění

    private async Task<List<SentNotification>> SentAsync()
    {
        await using var db = _factory.NewContext();
        return await db.SentNotifications.AsNoTracking().ToListAsync();
    }

    private async Task<int> SeedMemberAsync(string login, AttendanceStatus? status, PushSubscription? subscription = null)
    {
        await using var db = _factory.NewContext();
        var member = NewMember(login);
        member.DeviceTokens.Add(new DeviceToken { Token = $"mobil-{login}" });
        if (status is { } s)
            member.Attendances.Add(new Attendance { EventId = _factory.EventId, Date = DateTime.Today, Status = s });
        if (subscription is not null)
            member.PushSubscriptions.Add(subscription);
        db.Members.Add(member);
        await db.SaveChangesAsync();
        return member.Id;
    }

    /// <summary>Zprávy, které by odešly do Firebase, podle zařízení.</summary>
    private static async Task<Dictionary<string, JsonElement>> CaptureFirebaseAsync(
        Func<Task> send, Func<Task>? onSend = null)
    {
        var http = new EventsApiTests.RecordingFirebaseHttp { OnSend = onSend ?? (() => Task.CompletedTask) };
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
            await send();
        }
        finally
        {
            firebase.Delete();
        }

        return http.Bodies
            .Select(b => JsonDocument.Parse(b).RootElement.GetProperty("message"))
            .ToDictionary(m => m.GetProperty("token").GetString()!);
    }

    private static Dictionary<string, string> Data(JsonElement message) =>
        message.GetProperty("data").Deserialize<Dictionary<string, string>>()!;

    [Fact]
    public async Task Upozorneni_dostanou_vsichni_krome_neprijdu_a_vede_na_program()
    {
        await using var browser = await LocalPushReceiver.StartAsync();
        await using var factory = WithVapidKeys();
        using var leader = ClientFor(factory, "vudce-push", UserRole.Leader);
        await MoveEventToFutureAsync();
        await SaveAsync(Text("Příchod"));
        var yes = await SeedMemberAsync("jde", AttendanceStatus.Yes, browser.NewSubscription("jde"));
        var maybe = await SeedMemberAsync("nevi", AttendanceStatus.Maybe);
        var silent = await SeedMemberAsync("mlci", null);
        var no = await SeedMemberAsync("nejde", AttendanceStatus.No, browser.NewSubscription("nejde"));

        var messages = await CaptureFirebaseAsync(async () =>
            Assert.Equal(HttpStatusCode.NoContent, (await leader.PostAsync($"{Url}/notify", null)).StatusCode));

        Assert.Equal(["mobil-jde", "mobil-mlci", "mobil-nevi"], messages.Keys.Order(StringComparer.Ordinal));
        Assert.All(messages.Values, m => Assert.Equal(
            new Dictionary<string, string> { ["eventId"] = $"{_factory.EventId}", ["program"] = "true" }, Data(m)));
        var notification = messages["mobil-jde"].GetProperty("notification");
        Assert.Equal("Program akce", notification.GetProperty("title").GetString());
        Assert.Equal($"Testovací vystoupení – {PragueClock.Now.Date.AddDays(10):d. M. yyyy}",
            notification.GetProperty("body").GetString());

        Assert.Equal($"/Events/Detail/{_factory.EventId}/Program",
            Assert.Single(browser.Payloads).GetProperty("url").GetString());

        var sent = await SentAsync();
        Assert.All(sent, n => Assert.Equal(_factory.EventId, n.EventId));
        var recipients = sent.Select(n => n.MemberId!.Value).ToList();
        Assert.Equal(recipients.Count, recipients.Distinct().Count());
        Assert.Superset(new HashSet<int> { yes, maybe, silent, _factory.MemberId }, recipients.ToHashSet());
        Assert.DoesNotContain(no, recipients);
    }

    /// <summary>Mobil request po 30 s ukončí, ale upozornění musí dostat i zbytek členů.</summary>
    [Fact]
    public async Task Zruseny_request_rozesilani_neprerusi()
    {
        await MoveEventToFutureAsync();
        await SaveAsync(Text("Příchod"));
        foreach (var login in new[] { "prvni", "druhy", "treti" })
            await SeedMemberAsync(login, AttendanceStatus.Yes);

        var firstSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clientGone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var messages = await CaptureFirebaseAsync(async () =>
        {
            using var cancellation = new CancellationTokenSource();
            var request = _leader.PostAsync($"{Url}/notify", null, cancellation.Token);
            await firstSent.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await cancellation.CancelAsync();
            clientGone.SetResult();
            // Testovací server drží zrušený request do konce zpracování, výsledek už nikoho nezajímá.
            await Task.WhenAny(request).WaitAsync(TimeSpan.FromSeconds(30));
        }, onSend: () =>
        {
            firstSent.TrySetResult();
            return clientGone.Task;
        });

        Assert.Equal(["mobil-druhy", "mobil-prvni", "mobil-treti"], messages.Keys.Order(StringComparer.Ordinal));
        await using var db = _factory.NewContext();
        Assert.Equal(await db.Members.CountAsync(), (await SentAsync()).Count);
    }

    /// <summary>Změna akce jde stejnou cestou, její cíl a data se kvůli programu nesmí změnit.</summary>
    [Fact]
    public async Task Upozorneni_na_zmenu_akce_vede_dal_na_dochazku()
    {
        await using var browser = await LocalPushReceiver.StartAsync();
        await using var factory = WithVapidKeys();
        using var leader = ClientFor(factory, "vudce-push", UserRole.Leader);
        await SaveAsync(Text("Příchod"));
        await SeedMemberAsync("jde", AttendanceStatus.Yes, browser.NewSubscription("jde"));
        var start = PragueClock.Now.Date.AddDays(10).AddHours(18);

        var messages = await CaptureFirebaseAsync(async () =>
        {
            var response = await leader.PutAsJsonAsync($"/api/events/{_factory.EventId}?notify=true", new UpdateEventRequest(
                "Slavnosti", start, start.AddHours(3), null, "None", IsPublic: false, IsCancelled: false));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        });

        var message = Assert.Single(messages).Value;
        Assert.Equal(new Dictionary<string, string> { ["eventId"] = $"{_factory.EventId}" }, Data(message));
        Assert.Equal("/Admin/MemberAttendance/", Assert.Single(browser.Payloads).GetProperty("url").GetString());
    }

    /// <summary>Klíče z prostředí testů nejsou platné, web push by s nimi skončil ještě před odesláním.</summary>
    private WebApplicationFactory<Program> WithVapidKeys()
    {
        var keys = WebPush.VapidHelper.GenerateVapidKeys();
        return _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.PostConfigure<VapidSettings>(o => (o.PublicKey, o.PrivateKey) = (keys.PublicKey, keys.PrivateKey))));
    }

    [Fact]
    public async Task Prazdny_program_a_zrusena_akce_neupozorni()
    {
        await MoveEventToFutureAsync();
        await AssertNotifyRejectedAsync("Program je prázdný.");

        await SaveAsync(Text("Příchod"));
        var start = PragueClock.Now.AddDays(10);
        await MoveEventAsync(start, start.AddHours(3), isCancelled: true);
        await AssertNotifyRejectedAsync("Akce je zrušená.");
    }

    private async Task AssertNotifyRejectedAsync(string error)
    {
        var response = await _leader.PostAsync($"{Url}/notify", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(error, await ErrorAsync(response));
        Assert.Empty(await SentAsync());
    }

    /// <summary>Konec akce je pražský čas. Akce bez času trvá do konce svého posledního dne.</summary>
    [Theory]
    [InlineData("2026-07-15T18:00", "2026-07-15T21:00", "2026-07-15T18:59:00Z", HttpStatusCode.NoContent)]
    [InlineData("2026-07-15T18:00", "2026-07-15T21:00", "2026-07-15T19:00:00Z", HttpStatusCode.BadRequest)]
    [InlineData("2026-12-15T18:00", "2026-12-15T21:00", "2026-12-15T19:59:00Z", HttpStatusCode.NoContent)]
    [InlineData("2026-12-15T18:00", "2026-12-15T21:00", "2026-12-15T20:00:00Z", HttpStatusCode.BadRequest)]
    [InlineData("2026-07-14T00:00", "2026-07-15T00:00", "2026-07-15T21:59:00Z", HttpStatusCode.NoContent)]
    [InlineData("2026-07-14T00:00", "2026-07-15T00:00", "2026-07-15T22:00:00Z", HttpStatusCode.BadRequest)]
    public async Task Upozornit_jde_do_konce_akce(string from, string to, string utcNow, HttpStatusCode expected)
    {
        await SaveAsync(Text("Příchod"));
        await MoveEventAsync(DateTime.Parse(from, CultureInfo.InvariantCulture), DateTime.Parse(to, CultureInfo.InvariantCulture));
        var now = DateTimeOffset.Parse(utcNow, CultureInfo.InvariantCulture);
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<TimeProvider>(new EventsApiTests.FixedTime(now))));
        using var leader = ClientFor(factory, "vudce-cas", UserRole.Leader);

        var response = await leader.PostAsync($"{Url}/notify", null);

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.BadRequest)
            Assert.Equal("Akce už proběhla.", await ErrorAsync(response));
    }
}
