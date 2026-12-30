using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Demizon.Common.Configuration;
using Demizon.Contracts.Announcements;
using Demizon.Core.Services.Authentication;
using Demizon.Core.Services.Notification;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Services.Announcements;
using Demizon.Tests.Unit.Fakes;
using Demizon.Tests.Unit.Infrastructure;
using FirebaseAdmin;
using Google.Apis.Auth.OAuth2;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Demizon.Tests.Unit;

/// <summary>
/// <c>/api/announcements</c>: tvar odpovědí, stavové kódy, oprávnění a rozeslání upozornění na pozadí.
/// Pravidla ukládání, řazení a souběh hlídá <c>AnnouncementServiceTests</c>.
/// </summary>
[Collection("WebHost")]
public class AnnouncementsApiTests : IAsyncLifetime
{
    private const string Url = "/api/announcements";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly CalendarApiFactory _factory = new();
    private HttpClient _leader = null!;
    private HttpClient _member = null!;

    public Task InitializeAsync()
    {
        _leader = ClientFor(_factory, "vudce", UserRole.Leader);
        _member = ClientFor(_factory, "clen");
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        _leader.Dispose();
        _member.Dispose();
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
        Name = "Test", Surname = login, Login = login, Email = $"{login}@demizon.test", PasswordHash = "x",
        DeviceTokens = [new DeviceToken { Token = $"mobil-{login}" }],
    };

    private async Task SeedMemberAsync(string login, bool isExternal = false, bool isAttendanceVisible = true,
        DateTime? deletedAt = null, PushSubscription? subscription = null)
    {
        await using var db = _factory.NewContext();
        var member = NewMember(login);
        member.IsExternal = isExternal;
        member.IsAttendanceVisible = isAttendanceVisible;
        member.DeletedAt = deletedAt;
        if (subscription is not null)
            member.PushSubscriptions.Add(subscription);
        db.Members.Add(member);
        await db.SaveChangesAsync();
    }

    private static CreateAnnouncementRequest NewRequest(string title = "Zájezd", string body = "Odjezd v 8.",
        bool isPinned = false, bool notify = false) => new(title, body, isPinned, notify);

    private static async Task<AnnouncementDto> CreateAsync(HttpClient client, CreateAnnouncementRequest request)
    {
        var response = await client.PostAsJsonAsync(Url, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AnnouncementDto>())!;
    }

    private static async Task<string?> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString();

    private static Task WaitForSendAsync(WebApplicationFactory<Program> factory) =>
        factory.Services.GetRequiredService<AnnouncementNotifier>().LastSend.WaitAsync(Patience);

    // --------------------------------------------------------- AC-A1 až AC-A4

    [Fact]
    public async Task Oznameni_jde_zalozit_upravit_a_smazat()
    {
        var response = await _leader.PostAsJsonAsync(Url, NewRequest(isPinned: true));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<AnnouncementDto>())!;
        Assert.EndsWith($"{Url}/{created.Id}", response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(("Zájezd", "Odjezd v 8.", true, "Test vudce", null, true),
            (created.Title, created.Body, created.IsPinned, created.AuthorName, created.UpdatedAt, created.IsRead));

        var put = await _leader.PutAsJsonAsync($"{Url}/{created.Id}", new UpdateAnnouncementRequest("Zájezd", "V 9.", false));

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var updated = (await put.Content.ReadFromJsonAsync<AnnouncementDto>())!;
        Assert.Equal(("V 9.", false), (updated.Body, updated.IsPinned));
        Assert.NotNull(updated.UpdatedAt);
        Assert.Equal(updated, await _leader.GetFromJsonAsync<AnnouncementDto>($"{Url}/{created.Id}"));

        Assert.Equal(HttpStatusCode.NoContent, (await _leader.DeleteAsync($"{Url}/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _leader.GetAsync($"{Url}/{created.Id}")).StatusCode);
    }

    [Theory]
    [InlineData("", 4, "Nadpis je povinný.")]
    [InlineData("   ", 4, "Nadpis je povinný.")]
    [InlineData("Nadpis", 0, "Text je povinný.")]
    [InlineData("Nadpis", 4001, "Text může mít nejvýš 4000 znaků.")]
    public async Task Neplatny_nadpis_nebo_text_je_400_s_ceskym_textem(string title, int bodyLength, string error)
    {
        var stored = await CreateAsync(_leader, NewRequest());
        var body = new string('a', bodyLength);

        var post = await _leader.PostAsJsonAsync(Url, NewRequest(title, body, notify: true));
        var put = await _leader.PutAsJsonAsync($"{Url}/{stored.Id}", new UpdateAnnouncementRequest(title, body, false));

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (post.StatusCode, put.StatusCode));
        Assert.Equal((error, error), (await ErrorAsync(post), await ErrorAsync(put)));
        Assert.Equal(stored.Id, Assert.Single((await _leader.GetFromJsonAsync<List<AnnouncementListItemDto>>(Url))!).Id);
    }

    [Fact]
    public async Task Seznam_a_detail_maji_dohodnuty_tvar_a_casy_v_UTC()
    {
        var created = await CreateAsync(_leader, NewRequest(body: new string('a', 250)));
        await _leader.PutAsJsonAsync($"{Url}/{created.Id}", new UpdateAnnouncementRequest("Zájezd", new string('b', 250), false));

        var item = Assert.Single((await _member.GetFromJsonAsync<JsonElement>(Url)).EnumerateArray());
        var detail = await _member.GetFromJsonAsync<JsonElement>($"{Url}/{created.Id}");

        string[] common = ["id", "title", "isPinned", "authorName", "createdAt", "updatedAt", "isRead"];
        Assert.Equal(common.Append("preview").Order(), item.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(common.Append("body").Order(), detail.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(new string('b', 200), item.GetProperty("preview").GetString());
        Assert.Equal(new string('b', 250), detail.GetProperty("body").GetString());
        foreach (var time in new[] { "createdAt", "updatedAt" })
        {
            Assert.EndsWith("Z", item.GetProperty(time).GetString());
            Assert.EndsWith("Z", detail.GetProperty(time).GetString());
        }
    }

    [Fact]
    public async Task Neprectena_ubyvaji_az_po_oznaceni_a_opakovani_nevadi()
    {
        var first = await CreateAsync(_leader, NewRequest("První"));
        await CreateAsync(_leader, NewRequest("Druhé"));

        await _member.GetAsync(Url);
        await _member.GetAsync($"{Url}/{first.Id}");
        Assert.Equal(2, await UnreadAsync(_member));
        Assert.Equal(0, await UnreadAsync(_leader));

        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await _member.PostAsync($"{Url}/{first.Id}/read", null)).StatusCode);
        Assert.Equal(1, await UnreadAsync(_member));
        Assert.True((await _member.GetFromJsonAsync<AnnouncementDto>($"{Url}/{first.Id}"))!.IsRead);

        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await _member.PostAsync($"{Url}/read-all", null)).StatusCode);
        Assert.Equal(0, await UnreadAsync(_member));
    }

    private static async Task<int> UnreadAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<UnreadAnnouncementsDto>($"{Url}/unread-count"))!.Count;

    [Fact]
    public async Task Kdo_necetl_vrati_pocet_a_jmena()
    {
        var created = await CreateAsync(_leader, NewRequest());
        await _member.PostAsync($"{Url}/{created.Id}/read", null);
        await SeedMemberAsync("skryty", isAttendanceVisible: false);
        await SeedMemberAsync("externi", isExternal: true);

        var readers = (await _leader.GetFromJsonAsync<AnnouncementReadersDto>($"{Url}/{created.Id}/readers"))!;

        Assert.Equal(2, readers.ReadCount);
        // „GCal Clen“ je člen, kterého zakládá továrna.
        Assert.Equal(["GCal Clen", "Test skryty"], readers.Unread.Select(m => m.FullName));
        Assert.All(readers.Unread, m => Assert.True(m.MemberId > 0));
    }

    [Fact]
    public async Task Neexistujici_oznameni_je_404()
    {
        const string missing = $"{Url}/99999";

        Assert.Equal(HttpStatusCode.NotFound, (await _leader.GetAsync(missing)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _leader.GetAsync($"{missing}/readers")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _leader.PostAsync($"{missing}/read", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _leader.PutAsJsonAsync(missing, new UpdateAnnouncementRequest("A", "B", false))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _leader.DeleteAsync(missing)).StatusCode);
    }

    // ------------------------------------------------------- AC-A5 oprávnění

    [Fact]
    public async Task Neprihlaseny_dostane_401_na_vsechno()
    {
        using var client = _factory.CreateClient();
        var id = (await CreateAsync(_leader, NewRequest())).Id;

        HttpResponseMessage[] responses =
        [
            await client.GetAsync(Url),
            await client.GetAsync($"{Url}/unread-count"),
            await client.GetAsync($"{Url}/{id}"),
            await client.GetAsync($"{Url}/{id}/readers"),
            await client.PostAsync($"{Url}/{id}/read", null),
            await client.PostAsync($"{Url}/read-all", null),
            await client.PostAsJsonAsync(Url, NewRequest()),
            await client.PutAsJsonAsync($"{Url}/{id}", new UpdateAnnouncementRequest("A", "B", false)),
            await client.DeleteAsync($"{Url}/{id}"),
        ];

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UserRole.ContentManager)]
    [InlineData(UserRole.CostumeKeeper)]
    public async Task Ostatni_jen_ctou(UserRole? role)
    {
        var stored = await CreateAsync(_leader, NewRequest());
        using var client = ClientFor(_factory, "ctenar", role is { } r ? [r] : []);

        HttpResponseMessage[] forbidden =
        [
            await client.PostAsJsonAsync(Url, NewRequest("Cizí")),
            await client.PutAsJsonAsync($"{Url}/{stored.Id}", new UpdateAnnouncementRequest("Cizí", "B", false)),
            await client.DeleteAsync($"{Url}/{stored.Id}"),
            await client.GetAsync($"{Url}/{stored.Id}/readers"),
        ];

        Assert.All(forbidden, f => Assert.Equal(HttpStatusCode.Forbidden, f.StatusCode));
        Assert.Equal("Zájezd", Assert.Single((await client.GetFromJsonAsync<List<AnnouncementListItemDto>>(Url))!).Title);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Url}/{stored.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{Url}/{stored.Id}/read", null)).StatusCode);
    }

    /// <summary>Upravit a smazat jde i oznámení, které napsal někdo jiný.</summary>
    [Theory]
    [InlineData(UserRole.Admin)]
    [InlineData(UserRole.Leader)]
    public async Task Admin_a_vudce_spravuji_i_cizi_oznameni(UserRole role)
    {
        var foreign = await CreateAsync(_leader, NewRequest());
        using var client = ClientFor(_factory, "spravce", role);

        await CreateAsync(client, NewRequest("Moje"));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Url}/{foreign.Id}/readers")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync(
            $"{Url}/{foreign.Id}", new UpdateAnnouncementRequest("Opraveno", "B", false))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"{Url}/{foreign.Id}")).StatusCode);
    }

    // ------------------------------------------------ AC-A6 a AC-A7 upozornění

    /// <summary>Zachytí zprávy, které by odešly do Firebase. <paramref name="send"/> musí na rozeslání počkat.</summary>
    private static async Task<List<JsonElement>> CaptureFirebaseAsync(Func<Task> send, Func<Task>? onSend = null)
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

        return http.Bodies.Select(b => JsonDocument.Parse(b).RootElement.GetProperty("message")).ToList();
    }

    private static string[] Devices(IEnumerable<JsonElement> messages) =>
        messages.Select(m => m.GetProperty("token").GetString()!).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Upozorneni_dostanou_vsichni_krome_autora_a_vede_na_oznameni()
    {
        await using var browser = await LocalPushReceiver.StartAsync();
        var keys = WebPush.VapidHelper.GenerateVapidKeys();
        // Klíče z prostředí testů nejsou platné, web push by s nimi skončil ještě před odesláním.
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.PostConfigure<VapidSettings>(o => (o.PublicKey, o.PrivateKey) = (keys.PublicKey, keys.PrivateKey))));
        using var author = ClientFor(factory, "autor", UserRole.Leader);
        await SeedMemberAsync("skryty", isAttendanceVisible: false, subscription: browser.NewSubscription("skryty"));
        await SeedMemberAsync("externi", isExternal: true);
        await SeedMemberAsync("byvaly", deletedAt: DateTime.UtcNow);
        var id = 0;

        var messages = await CaptureFirebaseAsync(async () =>
        {
            id = (await CreateAsync(author, NewRequest(body: new string('a', 201), notify: true))).Id;
            await WaitForSendAsync(factory);
        });

        Assert.Equal(["mobil-clen", "mobil-externi", "mobil-skryty", "mobil-vudce"], Devices(messages));
        Assert.All(messages, m =>
        {
            Assert.Equal("Zájezd", m.GetProperty("notification").GetProperty("title").GetString());
            Assert.Equal(new string('a', 200), m.GetProperty("notification").GetProperty("body").GetString());
            Assert.Equal(new Dictionary<string, string> { ["announcementId"] = $"{id}" },
                m.GetProperty("data").Deserialize<Dictionary<string, string>>());
        });
        var push = Assert.Single(browser.Payloads);
        Assert.Equal(("Zájezd", $"/Admin/Announcements/{id}"),
            (push.GetProperty("title").GetString(), push.GetProperty("url").GetString()));
    }

    [Fact]
    public async Task Bez_volby_a_pri_uprave_se_nic_neposila()
    {
        var messages = await CaptureFirebaseAsync(async () =>
        {
            var created = await CreateAsync(_leader, NewRequest(notify: false));
            var updated = await _leader.PutAsJsonAsync($"{Url}/{created.Id}", new UpdateAnnouncementRequest("Jiný", "Text", true));
            updated.EnsureSuccessStatusCode();
            await WaitForSendAsync(_factory);
        });

        Assert.Empty(messages);
    }

    /// <summary>První push visí, dokud test nedostane odpověď. Zbytek se musí rozeslat i po konci requestu.</summary>
    [Fact]
    public async Task Odpoved_neceka_na_rozeslani_a_to_dobehne_po_ni()
    {
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var storedBeforePush = false;
        await SeedMemberAsync("dalsi");

        var messages = await CaptureFirebaseAsync(async () =>
        {
            try
            {
                await CreateAsync(_leader, NewRequest(notify: true)).WaitAsync(Patience);
                await sending.Task.WaitAsync(Patience);
                Assert.False(_factory.Services.GetRequiredService<AnnouncementNotifier>().LastSend.IsCompleted);
            }
            finally
            {
                answered.TrySetResult();
                await WaitForSendAsync(_factory);
            }
        }, onSend: async () =>
        {
            await using var db = _factory.NewContext();
            storedBeforePush = await db.Announcements.AnyAsync();
            sending.TrySetResult();
            await answered.Task;
        });

        Assert.Equal(["mobil-clen", "mobil-dalsi"], Devices(messages));
        Assert.True(storedBeforePush);
    }

    [Fact]
    public async Task Selhani_u_jednoho_clena_se_zaloguje_ostatni_push_dostanou_a_oznameni_zustane()
    {
        var log = new ErrorLog();
        var probe = new FailingForOneMember();
        await using var factory = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<ILoggerProvider>(log);
            services.AddTransient<IPushSubscriptionService>(sp =>
            {
                probe.HttpContext = sp.GetRequiredService<IHttpContextAccessor>();
                return probe;
            });
        }));
        using var author = ClientFor(factory, "autor", UserRole.Leader);
        await SeedMemberAsync("dalsi");
        await using (var db = _factory.NewContext())
            probe.MemberId = (await db.Members.SingleAsync(m => m.Login == "clen")).Id;

        var messages = await CaptureFirebaseAsync(async () =>
        {
            await CreateAsync(author, NewRequest(notify: true));
            await WaitForSendAsync(factory);
        });

        Assert.Equal(["mobil-dalsi", "mobil-vudce"], Devices(messages));
        Assert.Contains($"to member {probe.MemberId} failed", Assert.Single(log.Messages));
        Assert.False(probe.SawRequest, "Rozesílání na pozadí vidí HttpContext requestu.");
        Assert.Single((await author.GetFromJsonAsync<List<AnnouncementListItemDto>>(Url))!);
    }

    private sealed class FailingForOneMember : IPushSubscriptionService
    {
        public int MemberId { get; set; }
        public IHttpContextAccessor? HttpContext { get; set; }
        public bool SawRequest { get; private set; }

        public Task<List<PushSubscription>> GetByMemberAsync(int memberId)
        {
            SawRequest |= HttpContext?.HttpContext is not null;
            return memberId == MemberId
                ? throw new InvalidOperationException("Push nejde odeslat (dvojník).")
                : Task.FromResult(new List<PushSubscription>());
        }

        public Task<PushSubscription?> FindAsync(int memberId, string endpoint) => throw new NotSupportedException();
        public Task AddAsync(PushSubscription subscription) => throw new NotSupportedException();
        public Task RemoveAsync(int memberId, string endpoint) => throw new NotSupportedException();
        public Task<List<PushSubscription>> GetAllAsync() => throw new NotSupportedException();
    }

    /// <summary>Chyby, které zaloguje <see cref="AnnouncementNotifier"/>.</summary>
    private sealed class ErrorLog : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = [];

        public ILogger CreateLogger(string categoryName) =>
            categoryName == typeof(AnnouncementNotifier).FullName
                ? this
                : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
                Messages.Enqueue(formatter(state, exception));
        }

        public void Dispose()
        {
        }
    }
}
