using CryptoHelper;
using Demizon.Common.Configuration;
using Demizon.Core.Services.Authentication;
using Demizon.Core.Services.File;
using Demizon.Core.Services.GoogleCalendar;
using Demizon.Core.Services.VideoLink;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Services;
using Demizon.Mvc.Services.Activity;
using Demizon.Mvc.Services.Notification;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Demizon.Tests.Web.Infrastructure;

/// <summary>
/// Host pro deník pilotu. Běží jako <c>Staging</c>, protože Development nemá obsluhu výjimek a Production
/// zapisuje do <c>/data</c>. Videa vždycky spadnou neošetřenou výjimkou, v API i na stránce.
/// </summary>
public sealed class ActivityApiFactory : WebApplicationFactory<Program>
{
    public const string Failure = "simulovaná chyba videí";
    public const string Password = "denik-heslo-tajne-1";

    public string DatabasePath { get; } = TestHostEnvironment.NewDatabasePath("activity");

    /// <summary>Spadne i veřejná stránka s fotkami.</summary>
    public bool FailFiles { get; set; }

    public ActivityApiFactory(bool enabled = true)
    {
        TestHostEnvironment.Apply(DatabasePath);
        Environment.SetEnvironmentVariable("Activity__Enabled", enabled.ToString());
        _ = Server;
        Environment.SetEnvironmentVariable("Activity__Enabled", null);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Staging");
        builder.ConfigureServices(services =>
        {
            foreach (var descriptor in services
                         .Where(d => d.ImplementationType == typeof(UnifiedNotificationService)
                                     || d.ImplementationType == typeof(DiskMaintenanceHostedService))
                         .ToList())
            {
                services.Remove(descriptor);
            }
        });
        builder.ConfigureTestServices(services =>
        {
            services.AddTransient<IVideoLinkService>(_ => throw new InvalidOperationException(Failure));
            services.AddTransient<IFileService>(sp => FailFiles
                ? throw new InvalidOperationException("simulovaná chyba fotek")
                : ActivatorUtilities.CreateInstance<FileService>(sp));
            services.PostConfigure<GoogleCalendarSettings>(s => s.ClientId = s.ClientSecret = "test");
            services.AddTransient<IGoogleCalendarService, RefusingGoogleCalendar>();
        });
    }

    public Member SeedMember(UserRole? role = null)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
        var login = $"denik-{Guid.NewGuid():N}"[..14];
        var member = new Member
        {
            Name = "Jana", Surname = "Deníková", Login = login, Email = $"{login}@demizon.test",
            PasswordHash = PasswordHasher.HashPassword(Password), Gender = Gender.Female,
            Roles = role is { } r ? [new MemberRole { Role = r }] : [],
        };
        db.Members.Add(member);
        db.SaveChanges();
        return member;
    }

    public HttpClient CreateAnonymousClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false,
    });

    /// <summary>Jako appka: JWT v hlavičce.</summary>
    public HttpClient CreateApiClient(Member member)
    {
        var client = CreateAnonymousClient();
        var token = Services.GetRequiredService<TokenService>().GenerateToken(member);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    /// <summary>Jako prohlížeč: cookie z přihlášení.</summary>
    public async Task<HttpClient> CreateBrowserAsync(Member member)
    {
        var client = CreateAnonymousClient();
        using var response = await client.PostAsync("/ProcessLogin", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Login"] = member.Login, ["Password"] = Password,
        }));
        Assert.Equal("/Admin", response.Headers.Location?.OriginalString);
        return client;
    }

    public async Task<List<ActivityEntry>> ReadAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DemizonContext>().ActivityEntries.AsNoTracking()
            .OrderBy(a => a.Id).ToListAsync();
    }

    /// <summary>Deník se zapisuje na pozadí, na záznam se čeká.</summary>
    public async Task<ActivityEntry> WaitForAsync(Func<ActivityEntry, bool> matches)
    {
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            var entries = await ReadAsync();
            if (entries.FirstOrDefault(matches) is { } entry)
                return entry;
            Assert.True(DateTime.UtcNow < deadline, "Záznam se v deníku neobjevil. Je v něm: "
                                                    + string.Join(" | ", entries.Select(e => $"{e.Kind} {e.Name} {e.StatusCode}")));
            await Task.Delay(100);
        }
    }

    /// <summary>Všechno, co vzniklo do teď, je v databázi. Fronta je v pořadí, takže stačí počkat na vlastní značku.</summary>
    public async Task<List<ActivityEntry>> ReadAllRecordedAsync()
    {
        var mark = $"značka {Guid.NewGuid():N}";
        Services.GetRequiredService<ActivityJournal>().Record(new ActivityEntry { Kind = ActivityKind.Message, Name = mark });
        await WaitForAsync(e => e.Name == mark);
        return (await ReadAsync()).Where(e => !e.Name.StartsWith("značka", StringComparison.Ordinal)).ToList();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        TestHostEnvironment.DeleteDatabase(DatabasePath);
    }

    /// <summary>Google kód neuzná, callback to zaloguje jako chybu.</summary>
    private sealed class RefusingGoogleCalendar : IGoogleCalendarService
    {
        public Task<string?> ExchangeCodeForRefreshTokenAsync(string authorizationCode, CancellationToken ct = default) =>
            Task.FromResult<string?>(null);

        public Task<string?> CreateEventAsync(string refreshToken, string calendarId, DateTime dateFrom, DateTime? dateTo,
            string? eventTitle, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> UpdateEventAsync(string refreshToken, string calendarId, string googleEventId, DateTime dateFrom,
            DateTime? dateTo, string? eventTitle, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<bool> DeleteEventAsync(string refreshToken, string calendarId, string googleEventId,
            CancellationToken ct = default) => throw new NotSupportedException();
    }
}
