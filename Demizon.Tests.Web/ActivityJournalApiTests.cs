using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Demizon.Contracts.Auth;
using Demizon.Contracts.Events;
using Demizon.Contracts.Members;
using Demizon.Core.Services.Costume;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Services.Activity;
using Demizon.Tests.Web.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Demizon.Tests.Web;

/// <summary>Deník pilotu přes HTTP (docs/features/denik-pilotu). Okruh a kliknutí hlídá <c>ActivityJournalTests</c> v E2E.</summary>
[Collection("WebHost")]
public class ActivityJournalApiTests(ActivityJournalApiTests.Host host) : IClassFixture<ActivityJournalApiTests.Host>
{
    /// <summary>Host se staví až v prvním testu kolekce, ne v konstruktoru fixture souběžně s ostatními.</summary>
    public sealed class Host : IDisposable
    {
        private readonly Lazy<ActivityApiFactory> _factory = new(() => new ActivityApiFactory());

        public ActivityApiFactory Factory => _factory.Value;

        public void Dispose()
        {
            if (_factory.IsValueCreated)
                _factory.Value.Dispose();
        }
    }

    private ActivityApiFactory Factory => host.Factory;

    // ------------------------------------------------------------ AC-1

    [Fact]
    public async Task Pozadavek_ulozi_clena_metodu_cestu_stav_dobu_a_klienta()
    {
        var member = Factory.SeedMember();
        using var client = Factory.CreateApiClient(member);
        client.DefaultRequestHeaders.Add(ActivityMiddleware.ClientHeader, "Android 15; Pixel 8; 1.4.0; session=k7m2qx");
        var before = DateTime.UtcNow;

        using var response = await client.GetAsync("/api/events/upcoming?limit=5");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entry = await Factory.WaitForAsync(e => e.MemberId == member.Id);
        Assert.Equal(ActivityKind.Request, entry.Kind);
        Assert.Equal(ActivitySource.Api, entry.Source);
        Assert.Equal("GET /api/events/upcoming", entry.Name);
        Assert.Equal(200, entry.StatusCode);
        Assert.InRange(entry.DurationMs!.Value, 0, 60_000);
        Assert.InRange(entry.At, before, DateTime.UtcNow);
        Assert.Equal("K7M2QX", entry.Session);
        Assert.Equal("Android 15; Pixel 8; 1.4.0", entry.Client);
        Assert.Null(entry.Text);
        Assert.Null(entry.ErrorCode);
        Assert.Single(await Factory.ReadAllRecordedAsync(), e => e.MemberId == member.Id);
    }

    public static TheoryData<string, string, object?, int, string, string> Refusals => new()
    {
        { "PUT", "/api/members/me/password", new ChangePasswordRequest("spatne", "nove-heslo-1"), 400,
            "/api/members/me/password", "Aktuální heslo je nesprávné." },
        { "GET", "/api/events/month?year=0&month=1", null, 400, "/api/events/month", "Neplatný rok nebo měsíc." },
        { "GET", "/api/attendances/table?year=0&month=1", null, 400, "/api/attendances/table", "Neplatný rok nebo měsíc." },
        // Validace modelu, odpověď skládá ASP.NET. Zadaná hodnota se do deníku nepíše.
        { "GET", "/api/events/month?year=tajna-hodnota&month=1", null, 400, "/api/events/month",
            "year: The value '…' is not valid." },
        // Zákaz nemá tělo, zůstává aspoň název stavu.
        { "POST", "/api/rehearsals/cancellations", new { from = "2027-02-05", to = "2027-02-05" }, 403,
            "/api/rehearsals/cancellations", "Forbidden" },
        { "GET", "/api/costumes/items/by-code/NENI-1", null, 404, "/api/costumes/items/by-code/NENI-1",
            "Kus s tímto kódem neexistuje." },
        { "GET", "/api/events/987654", null, 404, "/api/events/987654", "Not Found" },
        // Appka pošle, co naskenovala, i QR s heslem k Wi-Fi nebo platbou.
        { "GET", "/api/costumes/items/by-code/WIFI%3AT%3AWPA%3BP%3ATajneHeslo", null, 404, "/api/costumes/items/by-code/{code}",
            "Kus s tímto kódem neexistuje." },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Odmitnuti_ulozi_text_ktery_dostal_klient(
        string method, string url, object? body, int status, string path, string text)
    {
        var member = Factory.SeedMember();
        using var client = Factory.CreateApiClient(member);
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (body is not null)
            request.Content = JsonContent.Create(body);

        using var response = await client.SendAsync(request);

        Assert.Equal(status, (int)response.StatusCode);
        var entry = await Factory.WaitForAsync(e => e.MemberId == member.Id);
        Assert.Equal($"{method} {path}", entry.Name);
        Assert.Equal(status, entry.StatusCode);
        Assert.Equal(text, entry.Text);
    }

    /// <summary>Hláška o chybě v JSON cituje kus těla.</summary>
    [Fact]
    public async Task Rozbity_JSON_neprozradi_telo()
    {
        var member = Factory.SeedMember();
        using var client = Factory.CreateApiClient(member);

        using var response = await client.PutAsync("/api/members/me/password",
            new StringContent("{\"currentPassword\":tajne", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("tajne", await response.Content.ReadAsStringAsync());
        var entry = await Factory.WaitForAsync(e => e.MemberId == member.Id);
        Assert.Contains("$.currentPassword: neplatný JSON", entry.Text);
        Assert.DoesNotContain("tajne", entry.Text);
    }

    [Fact]
    public async Task Nactene_fotky_se_neukladaji_jen_ty_nepovedene()
    {
        var member = Factory.SeedMember();
        int fileId;
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
            var photo = new Dal.Entities.File
            {
                Path = "denik.jpg", FileExtension = ".jpg", ContentType = "image/jpeg", IsPublic = true,
                Data = [1, 2, 3], FileSize = 3,
            };
            db.Files.Add(photo);
            db.SaveChanges();
            fileId = photo.Id;
        }

        using var browser = await Factory.CreateBrowserAsync(member);
        using var loaded = await browser.GetAsync($"/api/files/{fileId}/image");
        Assert.Equal(HttpStatusCode.OK, loaded.StatusCode);
        using var missing = await browser.GetAsync("/api/files/987654/image");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var requests = (await Factory.ReadAllRecordedAsync()).Where(e => e.MemberId == member.Id);
        Assert.Equal("GET /api/files/987654/image", Assert.Single(requests).Name);
    }

    [Fact]
    public async Task Konflikt_ulozi_text_ktery_dostal_klient()
    {
        var leader = Factory.SeedMember(UserRole.Leader);
        int eventId;
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
            var ev = new Event { Name = "Deník", DateFrom = new DateTime(2027, 5, 1, 18, 0, 0), DateTo = new DateTime(2027, 5, 1, 20, 0, 0) };
            db.Events.Add(ev);
            db.SaveChanges();
            eventId = ev.Id;
        }

        using var client = Factory.CreateApiClient(leader);
        using var response = await client.PutAsJsonAsync(
            $"/api/events/{eventId}/program", new UpdateEventProgramRequest("stará verze", []));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var entry = await Factory.WaitForAsync(e => e.MemberId == leader.Id);
        Assert.Equal(409, entry.StatusCode);
        Assert.Equal("Program mezitím změnil někdo jiný. Načti ho znovu.", entry.Text);
    }

    // ------------------------------------------------------------ AC-2

    [Fact]
    public async Task V_deniku_neni_heslo_token_telo_ani_query_string()
    {
        const string wrongPassword = "spatne-heslo-tajne";
        const string newPassword = "nove-heslo-tajne-2";
        const string query = "tajna-hodnota-dotazu";
        const string googleCode = "tajny-google-kod";
        const string state = "tajny-oauth-stav";
        var member = Factory.SeedMember(UserRole.ContentManager);
        string qrToken;
        using (var scope = Factory.Services.CreateScope())
        {
            var tracked = await scope.ServiceProvider.GetRequiredService<DemizonContext>().Members.FindAsync(member.Id);
            tracked!.CostumeQrToken = qrToken = "qrTokenTajny1234";
            await scope.ServiceProvider.GetRequiredService<DemizonContext>().SaveChangesAsync();
        }

        using var anonymous = Factory.CreateAnonymousClient();
        using var failed = await anonymous.PostAsJsonAsync("/api/auth/token", new TokenRequest(member.Login, wrongPassword));
        Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        using var signedIn = await anonymous.PostAsJsonAsync("/api/auth/token", new TokenRequest(member.Login, ActivityApiFactory.Password));
        var first = (await signedIn.Content.ReadFromJsonAsync<TokenResponse>())!;
        using var refreshed = await anonymous.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
        var second = (await refreshed.Content.ReadFromJsonAsync<TokenResponse>())!;
        using var refused = await anonymous.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest("neplatny-token-tajny"));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        using var client = Factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", second.Token);
        using var found = await client.GetAsync($"/api/costumes/members/by-qr/{qrToken}?q={query}");
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        using var unknown = await client.GetAsync("/api/costumes/members/by-qr/cizi-token-tajny");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        // Adresa, kterou nikdo nezná, token v cestě taky neprozradí.
        using var noRoute = await client.PostAsync($"/api/neexistuje/{qrToken}", null);

        using var browser = await Factory.CreateBrowserAsync(member);
        using var callback = new HttpRequestMessage(HttpMethod.Get, $"/google/callback?code={googleCode}&state={state}");
        callback.Headers.Add("Cookie", $"gcal_oauth_state={state}");
        using var google = await browser.SendAsync(callback);
        Assert.Equal("/Admin/Profile?gcal=error", google.Headers.Location?.OriginalString);
        using var crashed = await browser.GetAsync($"/Admin/Videos?q={query}");
        Assert.Equal(HttpStatusCode.Redirect, crashed.StatusCode);

        using var changed = await client.PutAsJsonAsync("/api/members/me/password",
            new ChangePasswordRequest(ActivityApiFactory.Password, newPassword));
        var third = (await changed.Content.ReadFromJsonAsync<TokenResponse>())!;

        var entries = await Factory.ReadAllRecordedAsync();
        Assert.Contains(entries, e => e.Name == "POST /api/auth/token" && e.StatusCode == 401);
        Assert.Contains(entries, e => e.Name == "POST /api/auth/refresh" && e.StatusCode == 401);
        Assert.Contains(entries, e => e.Name == "GET /api/costumes/members/by-qr/{token}" && e.StatusCode == 200);
        Assert.Contains(entries, e => e.Name == "GET /api/costumes/members/by-qr/{token}" && e.StatusCode == 404);
        Assert.Contains(entries, e => e.Name == "PUT /api/members/me/password" && e.StatusCode == 200);
        Assert.Contains(entries, e => e.Kind == ActivityKind.Error && e.Text!.StartsWith("Selhala výměna kódu za token", StringComparison.Ordinal));

        string[] secrets =
        [
            wrongPassword, newPassword, ActivityApiFactory.Password, query, googleCode, state, qrToken,
            "cizi-token-tajny", "neplatny-token-tajny",
            first.Token, first.RefreshToken, second.Token, second.RefreshToken, third.Token, third.RefreshToken,
        ];
        var stored = JsonSerializer.Serialize(entries, new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, stored));
    }

    // ------------------------------------------------------------ AC-4

    [Fact]
    public async Task Neprihlaseny_navstevnik_nezanecha_zaznam_dokud_nenastane_chyba()
    {
        using var factory = new ActivityApiFactory();
        using var visitor = factory.CreateAnonymousClient();
        foreach (var url in new[] { "/", "/Photos", "/Login", "/Admin/Videos", "/api/files/gallery" })
        {
            using var response = await visitor.GetAsync(url);
            Assert.True(response.IsSuccessStatusCode, $"{url}: {response.StatusCode}");
        }

        // Roboti zkoušejí adresy, to o členech nic neříká.
        foreach (var url in new[] { "/api/members/me", "/api/costumes/items/by-code/K0001" })
        {
            using var response = await visitor.GetAsync(url);
            Assert.False(response.IsSuccessStatusCode, url);
        }

        Assert.Empty(await factory.ReadAllRecordedAsync());

        factory.FailFiles = true;
        using var crashed = await visitor.GetAsync("/Photos");
        Assert.StartsWith("/Error?code=", crashed.Headers.Location?.OriginalString);
        var entry = Assert.Single(await factory.ReadAllRecordedAsync());
        Assert.Equal(ActivityKind.Error, entry.Kind);
        Assert.EndsWith($"={entry.ErrorCode}", crashed.Headers.Location!.OriginalString);
        Assert.Null(entry.MemberId);
    }

    // ------------------------------------------------------------ AC-5

    [Fact]
    public async Task Neosetrena_vyjimka_v_API_vrati_kod_a_ulozi_chybu_se_clenem_a_zasobnikem()
    {
        var member = Factory.SeedMember();
        using var client = Factory.CreateApiClient(member);

        using var response = await client.GetAsync("/api/videos");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("An unexpected error occurred.", body.GetProperty("error").GetString());
        var code = body.GetProperty("code").GetString();
        Assert.Matches("^[A-Z2-9]{6}$", code);

        await Factory.WaitForAsync(e => e.MemberId == member.Id && e.Kind == ActivityKind.Request);
        var entries = (await Factory.ReadAsync()).Where(e => e.MemberId == member.Id).ToList();
        var error = Assert.Single(entries, e => e.Kind == ActivityKind.Error);
        Assert.Equal(code, error.ErrorCode);
        Assert.Equal(nameof(InvalidOperationException), error.Name);
        Assert.Equal(ActivityApiFactory.Failure, error.Text);
        Assert.Contains("   at ", error.Details);
        Assert.Equal(ActivitySource.Api, error.Source);

        var request = Assert.Single(entries, e => e.Kind == ActivityKind.Request);
        Assert.Equal(("GET /api/videos", 500, code), (request.Name, request.StatusCode, request.ErrorCode));
    }

    [Fact]
    public async Task Vyjimka_pri_vykresleni_stranky_ukaze_kod_a_ulozi_chybu_se_clenem()
    {
        var admin = Factory.SeedMember(UserRole.Admin);
        using var browser = await Factory.CreateBrowserAsync(admin);

        using var response = await browser.GetAsync("/Admin/Videos");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var errorPage = await browser.GetStringAsync(response.Headers.Location);
        var error = await Factory.WaitForAsync(e => e.MemberId == admin.Id && e.Kind == ActivityKind.Error);
        Assert.Contains($"""<strong class="error-code">{error.ErrorCode}</strong>""", errorPage);
        Assert.Contains(ActivityApiFactory.Failure, error.Text + error.Details);
        Assert.Equal(ActivitySource.Web, error.Source);
    }

    [Theory]
    [InlineData("?code=<b>x</b>")]
    [InlineData("?code=Zavolej+na+900123456")]
    [InlineData("")]
    public async Task Stranka_chyby_neukaze_cizi_text_misto_kodu(string query)
    {
        using var client = Factory.CreateAnonymousClient();

        Assert.DoesNotContain("error-code", await client.GetStringAsync("/Error" + query));
    }

    [Fact]
    public async Task Chyba_sluzby_na_pozadi_nema_clena_ani_kod()
    {
        var logger = Factory.Services.GetRequiredService<ILogger<ActivityWriter>>();
        var text = $"úklid {Guid.NewGuid():N}";

        logger.LogError("Spadl {Text}.", text);
        logger.LogWarning("Varování {Text}.", text);

        var entry = await Factory.WaitForAsync(e => e.Text == $"Spadl {text}.");
        Assert.Equal((ActivityKind.Error, ActivitySource.Server), (entry.Kind, entry.Source));
        Assert.Equal(nameof(ActivityWriter), entry.Name);
        Assert.Null(entry.MemberId);
        Assert.Null(entry.ErrorCode);
        Assert.DoesNotContain(await Factory.ReadAllRecordedAsync(), e => e.Text == $"Varování {text}.");
    }

    [Fact]
    public async Task Hodnoty_z_textu_logu_u_vyjimky_se_neulozi()
    {
        var logger = Factory.Services.GetRequiredService<ILogger<ActivityJournalApiTests>>();
        var mark = $"push {Guid.NewGuid():N}";

        logger.LogError(new InvalidOperationException(mark), "Failed to send to token {Token}.", "tajny-token-zarizeni");

        var entry = await Factory.WaitForAsync(e => e.Text == mark);
        Assert.Contains("Failed to send to token {Token}.", entry.Details);
        Assert.DoesNotContain("tajny-token-zarizeni", entry.Details);
    }

    // ------------------------------------------------------------ AC-6

    [Fact]
    public async Task Zamcena_databaze_nezdrzi_pozadavek_a_zaznam_se_dopise()
    {
        var member = Factory.SeedMember();
        using var client = Factory.CreateApiClient(member);
        (await client.GetAsync("/api/events/upcoming")).Dispose();
        await Factory.WaitForAsync(e => e.MemberId == member.Id);

        await using (var locker = new SqliteConnection($"Data Source={Factory.DatabasePath};Pooling=False"))
        {
            await locker.OpenAsync();
            await using var begin = locker.CreateCommand();
            begin.CommandText = "BEGIN IMMEDIATE";
            await begin.ExecuteNonQueryAsync();

            for (var i = 0; i < 5; i++)
            {
                var watch = Stopwatch.StartNew();
                using var response = await client.GetAsync("/api/members/me");
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                // Zapisovač se na zámek chytí po vteřině a čeká na něj nejmíň pět.
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"Požadavek trval {watch.Elapsed}.");
                await Task.Delay(500);
            }

            Assert.DoesNotContain(await Factory.ReadAsync(), e => e.MemberId == member.Id && e.Name == "GET /api/members/me");
        }

        await Factory.WaitForAsync(e => e.MemberId == member.Id && e.Name == "GET /api/members/me");
        var entries = (await Factory.ReadAllRecordedAsync()).Where(e => e.MemberId == member.Id).ToList();
        Assert.Equal(5, entries.Count(e => e.Name == "GET /api/members/me"));
    }

    [Fact]
    public async Task Pri_vypnuti_se_fronta_dopise()
    {
        var factory = new ActivityApiFactory();
        var journal = factory.Services.GetRequiredService<ActivityJournal>();
        for (var i = 0; i < 450; i++)
            journal.Record(new ActivityEntry { Kind = ActivityKind.Click, Name = $"klik {i}" });

        await factory.Services.GetRequiredService<IHost>().StopAsync();

        // Služby hosta už nejsou, čte se přímo ze souboru.
        await using (var db = new DemizonContext(new DbContextOptionsBuilder<DemizonContext>()
                         .UseSqlite($"Data Source={factory.DatabasePath};Pooling=False").Options))
        {
            var names = await db.ActivityEntries.OrderBy(e => e.Id).Select(e => e.Name).ToListAsync();
            Assert.Equal(Enumerable.Range(0, 450).Select(i => $"klik {i}"), names);
        }

        await factory.DisposeAsync();
    }

    /// <summary>Služby se zastavují od konce. Co zalogují ostatní při vypínání, ještě má kdo zapsat.</summary>
    [Fact]
    public void Zapisovac_se_zastavuje_az_po_ostatnich_sluzbach_aplikace()
    {
        var services = Factory.Services.GetServices<IHostedService>().ToList();
        var writer = services.FindIndex(s => s is ActivityWriter);
        var server = services.FindIndex(s => s.GetType().Name == "GenericWebHostService");

        Assert.InRange(writer, 0, server - 1);
        Assert.DoesNotContain(services.Take(writer), s => s.GetType().Assembly == typeof(Program).Assembly);
    }

    // ------------------------------------------------------------ AC-9

    [Fact]
    public async Task Vypnuty_denik_nezapise_nic()
    {
        using var factory = new ActivityApiFactory(enabled: false);
        var member = factory.SeedMember();
        using var client = factory.CreateApiClient(member);

        using var ok = await client.GetAsync("/api/events/upcoming");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using var failed = await client.GetAsync("/api/videos");
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        // Kód zůstává, je i v logu aplikace.
        Assert.Matches("^[A-Z2-9]{6}$", (await failed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        Assert.Equal(0, factory.Services.GetRequiredService<ActivityJournal>().Queue.Count);
        Assert.Empty(await factory.ReadAsync());
    }
}
