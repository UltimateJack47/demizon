using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Append.Blazor.Notifications;
using Demizon.Common.Configuration;
using Demizon.Core.Extensions;
using Demizon.Core.Services.GoogleCalendar;
using Demizon.Core.Services.Member;
using Demizon.Dal;
using Demizon.Dal.Extensions;
using Demizon.Core.Services.Authentication;
using Demizon.Mvc.Extensions;
using Demizon.Mvc.Services;
using Demizon.Mvc.Services.Activity;
using Demizon.Mvc.Services.Authentication;
using Demizon.Mvc.Services.Extensions;
using Demizon.Mvc.Services.Notification;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using MudBlazor.Services;

var builder = WebApplication.CreateBuilder(args);

// /data volume: on Scaleway it's ready immediately. A few retries cover a slow mount
// without the Railway-era 60s worst-case stall.
if (builder.Environment.IsProduction())
{
    var dataDir = "/data";
    const int maxWait = 5;
    for (int i = 0; i < maxWait; i++)
    {
        try
        {
            if (!Directory.Exists(dataDir))
                Directory.CreateDirectory(dataDir);
            var probe = Path.Combine(dataDir, ".probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            Console.WriteLine($"/data is writable after {i}s");
            break;
        }
        catch
        {
            if (i == maxWait - 1)
                Console.WriteLine($"WARNING: /data not writable after {maxWait}s");
            else
                Thread.Sleep(1000);
        }
    }
}

builder.Services.AddLocalization();
builder.Configuration
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.Local.json", true, true)
    .AddJsonFile("appsettings.json", true, true)
    .AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", true, true)
    // Docker `-e` a test host musí vyhrát nad appsettings.*.json. CreateBuilder
    // env proměnné už načetl, ale tři AddJsonFile výše by je jinak přebily —
    // AllowedHosts / ConnectionStrings z compose by se ignorovaly.
    .AddEnvironmentVariables();

var defaultConnectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Connection string 'Default' is not configured.");

builder.Services.AddOptions<UploadSettings>()
    .BindConfiguration("Upload");

// Add services to the container.
builder.Services.AddRazorPages();
builder.Services.AddServerSideBlazor(options =>
{
    // Naměřeno 2026-09-08 v kontejneru --memory=768m (viz docs/features/disk-optimalizace/README.md):
    // VmRSS po /health je 159 MB. GET / bez SignalR přidá po zahřátí ~0,7 MB na request
    // (první stránka ~9 MB JIT). Živý okruh s MudBlazorem je nad tím — i při 2 MB
    // je 30 × 3 min ~60 MB, zlomek 768 MB limitu. Původních 10 × 1 min vytlačovalo
    // adminův odpojený okruh, protože _Host.cshtml dává okruh i anonymní návštěvě.
    options.DisconnectedCircuitMaxRetained = 30;
    options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(3);
    options.DetailedErrors = builder.Environment.IsDevelopment();
});
builder.Services.AddMudServices();

builder.Services.AddActivityJournal();
builder.Services.AddCoreServices();
builder.Services.AddMvcServices();
builder.Services.AddAuthenticationServices(builder.Configuration, builder.Environment);

// Bez validace záměrně: nenastavený SeedToken znamená vypnutý seed endpoint.
builder.Services.AddOptions<BootstrapSettings>()
    .BindConfiguration("Bootstrap");
builder.Services.AddOptions<VapidSettings>()
    .BindConfiguration("Vapid")
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<GoogleCalendarSettings>()
    .BindConfiguration("GoogleCalendar")
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<RehearsalSettings>()
    .BindConfiguration("Rehearsals");
builder.Services.AddOptions<CostumeSettings>()
    .BindConfiguration("Costumes");
builder.Services.AddNotifications();
builder.Services.AddHostedService<UnifiedNotificationService>();

builder.Services.AddDatabase(defaultConnectionString);

var dataProtectionKeys = builder.Environment.IsProduction()
    ? "/data/keys"
    : Path.Combine(builder.Environment.ContentRootPath, "dp-keys");
Directory.CreateDirectory(dataProtectionKeys);
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeys));

builder.Services.AddControllers();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<FcmService>();
builder.Services.AddScoped<Demizon.Mvc.Services.Notification.WebPushSender>();
builder.Services.AddScoped<Demizon.Mvc.Services.Notification.AttendanceReminderService>();
builder.Services.AddScoped<Demizon.Mvc.Services.Rehearsal.RehearsalWorkflow>();
builder.Services.AddScoped<Demizon.Mvc.Services.Events.EventWorkflow>();
builder.Services.AddScoped<Demizon.Mvc.Services.Costume.CostumeWorkflow>();
builder.Services.AddSingleton<Demizon.Mvc.Services.Announcements.AnnouncementNotifier>();
builder.Services.AddScoped<Demizon.Mvc.Services.Announcements.AnnouncementWorkflow>();
builder.Services.AddScoped<Demizon.Mvc.Services.Announcements.UnreadAnnouncements>();

// Health check – ověří dostupnost DB
builder.Services.AddHealthChecks()
    .AddDbContextCheck<DemizonContext>("database");


// Limity se počítají zvlášť pro každou IP klienta (skutečnou díky ForwardedHeaders
// níž). Dřív bylo okno jedno společné pro všechny: po push notifikaci si deset lidí
// obnovilo token a šestý dostal 429.
//  - "auth": přihlášení heslem a seed. Chrání proti hádání hesel. Počítá každý
//    pokus, i úspěšný, protože limiter běží před kontrolérem.
//  - "refresh": obnova JWT (platí 60 min) refresh tokenem. Ten je náhodný a nedá se
//    uhodnout, takže limit je jen pojistka proti zahlcení. Lidé na jedné Wi-Fi
//    (zkušebna) sdílejí IP, proto je výrazně volnější.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    AddPerIpFixedWindow(options, "auth", builder.Configuration.GetValue("RateLimiting:AuthPermitLimit", 10));
    AddPerIpFixedWindow(options, "refresh", builder.Configuration.GetValue("RateLimiting:RefreshPermitLimit", 60));

    static void AddPerIpFixedWindow(RateLimiterOptions options, string policy, int permitLimit) =>
        options.AddPolicy(policy, context => RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            }));
});

// Na serveru stojí před Kestrelem master nginx (docker run -p 127.0.0.1:8083:8080),
// takže Kestrel je dosažitelný jen z hostitele a X-Forwarded-* se věří bez seznamu
// proxy. Adresa nginxu je brána Docker bridge a ta se mezi hostiteli liší.
// ForwardLimit 1 = jedna proxy: z X-Forwarded-For se vezme jen poslední adresa,
// kterou dopsal nginx, a to, co si klient poslal sám, se přeskočí.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

var app = builder.Build();

// Musí být před vším, co čte schéma nebo IP (HSTS, přesměrování na HTTPS,
// Secure cookies, rate limiter) — jinak vidí http a adresu proxy.
app.UseForwardedHeaders();

app.UseMiddleware<ActivityMiddleware>();

// Configure the HTTP request pipeline.
// R7.8: API endpointy jsou zdokumentovány jako Minimal API – strojově čitelný popis
// Swagger UI vyžaduje Microsoft.AspNetCore.OpenApi, které je v konfliktu s UseRazorSourceGenerator=false.
// Vygenerovaná dokumentace přístupná přes /api/endpoints (development only).
if (app.Environment.IsDevelopment())
{
    app.MapGet("/api/endpoints", () => new[]
    {
        new { method = "POST", path = "/api/auth/token",           description = "Vydá JWT token (login/heslo)" },
        new { method = "POST", path = "/api/auth/refresh",         description = "Vydá nový JWT token z refresh tokenu" },
        new { method = "POST", path = "/api/auth/logout",          description = "Zruší refresh token zařízení, které se odhlašuje" },
        new { method = "GET",  path = "/api/events/upcoming",      description = "Seznam nadcházejících akcí s docházkou přihlášeného člena" },
        new { method = "GET",  path = "/api/events/{id}",          description = "Detail akce" },
        new { method = "GET",  path = "/api/attendances/me",       description = "Docházka přihlášeného člena" },
        new { method = "PUT",  path = "/api/attendances/{eventId}", description = "Upsert docházky na akci (+ Google Calendar sync)" },
        new { method = "GET",  path = "/api/dances",               description = "Seznam viditelných tanců" },
        new { method = "GET",  path = "/api/dances/{id}",          description = "Detail tance" },
        new { method = "POST", path = "/api/notifications/device", description = "Registrace FCM device tokenu" },
        new { method = "DELETE", path = "/api/notifications/device", description = "Odregistrování FCM device tokenu" },
        new { method = "POST", path = "/api/notifications/test",   description = "Odešle testovací FCM notifikaci na vlastní zařízení" },
        new { method = "GET",  path = "/health",                   description = "Health check stav databáze" },
    }).ExcludeFromDescription();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler(errorApp =>
    {
        errorApp.Run(async context =>
        {
            var code = ActivityScope.Current?.Code;
            var exceptionFeature = context.Features.Get<IExceptionHandlerFeature>();
            if (exceptionFeature is not null)
            {
                var logger = context.RequestServices.GetRequiredService<ILogger<Program>>();
                logger.LogError(exceptionFeature.Error, "Neošetřená výjimka v požadavku {Method} {Path}, kód {Code}",
                    context.Request.Method, context.Request.Path, code);
            }

            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsJsonAsync(new { error = "An unexpected error occurred.", code });
            }
            else
            {
                context.Response.Redirect($"/Error?code={code}");
            }
        });
    });
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseStaticFiles();

// Position of localization culture switching is crucial between UseStaticFiles and UseRouting
var supportedCultures = new[] {"en-US", "cs-CZ"};
var localizationOptions = new RequestLocalizationOptions()
    .SetDefaultCulture(supportedCultures[0])
    .AddSupportedCultures(supportedCultures)
    .AddSupportedUICultures(supportedCultures);
// Cookie provider first (manual user choice), then Czech/Slovak remap, then Accept-Language header (auto-detect browser locale)
localizationOptions.RequestCultureProviders = new List<IRequestCultureProvider>
{
    new CookieRequestCultureProvider(),
    new CustomRequestCultureProvider(context =>
    {
        var header = context.Request.Headers.AcceptLanguage.ToString();
        if (string.IsNullOrWhiteSpace(header))
            return Task.FromResult<ProviderCultureResult?>(null);

        var languages = header
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(part => part.Split(';')[0].Trim())
            .ToList();

        // Slovenština se mapuje na češtinu — slovenskou verzi nemáme a je
        // blíž než angličtina.
        //
        // Bare "cs" se mapuje taky, a to je ta podstatnější polovina:
        // podporované kultury jsou en-US a cs-CZ, takže neutrální "cs" se
        // s ničím nespáruje a spadne na výchozí angličtinu. Fallback na
        // rodičovskou kulturu jde opačným směrem (cs-CZ → cs), ne z neutrální
        // na konkrétní. A "cs" posílá například Firefox nastavený na češtinu,
        // takže by čeští uživatelé Firefoxu dostali anglické rozhraní.
        // Přidat "cs" mezi podporované kultury by nestačilo: resource soubor
        // existuje jen jako DemizonLocales.cs-cz.resx, takže by texty
        // spadly na neutrální (anglický) resx a česky by byla jen data.
        var prefersCzechOrSlovak = languages.Any(lang =>
            lang.StartsWith("sk", StringComparison.OrdinalIgnoreCase)
            || lang.Equals("cs", StringComparison.OrdinalIgnoreCase));

        return Task.FromResult<ProviderCultureResult?>(
            prefersCzechOrSlovak ? new ProviderCultureResult("cs-CZ", "cs-CZ") : null);
    }),
    new AcceptLanguageHeaderRequestCultureProvider()
};
app.UseRequestLocalization(localizationOptions);

app.Services.EnableWalMode();

app.UseRouting();

app.UseCookiePolicy();
app.UseAuthentication();
app.UseAuthorization();
app.UseActivityMember();
app.UseRateLimiter();

app.MapControllers();

app.MapPost("/ProcessLogin",
    async (HttpContext context, IAuthenticationService service) => await service.Login(context))
    .RequireRateLimiting("auth");
app.MapGet("/Logout", async (HttpContext context, IAuthenticationService service) => await service.Logout(context));

// Google Calendar OAuth – inicializace propojení
app.MapGet("/google/connect", (HttpContext ctx, IOptions<GoogleCalendarSettings> opts) =>
{
    var state = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .Replace("+", "-").Replace("/", "_").TrimEnd('=');

    ctx.Response.Cookies.Append("gcal_oauth_state", state, new CookieOptions
    {
        HttpOnly = true,
        Secure = !ctx.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment(),
        SameSite = SameSiteMode.Lax,
        MaxAge = TimeSpan.FromMinutes(10)
    });

    var s = opts.Value;
    if (!s.IsConfigured)
        return Results.Problem("Google Calendar integration is not configured on this server.", statusCode: 501);

    var authUrl = $"https://accounts.google.com/o/oauth2/v2/auth" +
                  $"?client_id={Uri.EscapeDataString(s.ClientId!)}" +
                  $"&redirect_uri={Uri.EscapeDataString(s.RedirectUri)}" +
                  $"&response_type=code" +
                  $"&scope={Uri.EscapeDataString("https://www.googleapis.com/auth/calendar")}" +
                  $"&access_type=offline" +
                  $"&prompt=consent" +
                  $"&state={Uri.EscapeDataString(state)}";

    return Results.Redirect(authUrl);
}).RequireAuthorization();

// Google Calendar OAuth – callback po autorizaci
app.MapGet("/google/callback", async (
    HttpContext ctx,
    IGoogleCalendarService gcalService,
    IMemberService memberService,
    IOptions<GoogleCalendarSettings> opts,
    ILogger<Program> logger,
    string? code,
    string? state,
    string? error) =>
{
    if (!opts.Value.IsConfigured)
        return Results.Problem("Google Calendar integration is not configured on this server.", statusCode: 501);

    if (!string.IsNullOrEmpty(error))
    {
        logger.LogWarning("Google OAuth zamítnut uživatelem: {Error}", error);
        return Results.Redirect("/Admin/Profile?gcal=denied");
    }

    var cookieState = ctx.Request.Cookies["gcal_oauth_state"];
    ctx.Response.Cookies.Delete("gcal_oauth_state");

    if (string.IsNullOrEmpty(state) || state != cookieState)
    {
        logger.LogWarning("Google OAuth neplatný state parametr (CSRF ochrana).");
        return Results.Redirect("/Admin/Profile?gcal=error");
    }

    if (string.IsNullOrEmpty(code))
        return Results.Redirect("/Admin/Profile?gcal=error");

    var memberId = ctx.User.GetMemberId();

    var refreshToken = await gcalService.ExchangeCodeForRefreshTokenAsync(code);
    if (refreshToken is null)
    {
        logger.LogError("Selhala výměna kódu za token pro člena {MemberId}.", memberId);
        return Results.Redirect("/Admin/Profile?gcal=error");
    }

    await memberService.ConnectGoogleCalendarAsync(memberId, refreshToken, opts.Value.DefaultCalendarId);

    logger.LogInformation("Google Calendar úspěšně propojen pro člena {MemberId}.", memberId);
    return Results.Redirect("/Admin/Profile?gcal=connected");
}).RequireAuthorization();

app.MapHealthChecks("/health", new HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            checks = report.Entries.Select(e => new { name = e.Key, status = e.Value.Status.ToString() })
        });
    }
});
// Návrat jen na adresu v rámci webu. Dřív se přesměrovávalo na Referer bez kontroly:
// bez hlavičky to skončilo 500 (Redirect("")) a s cizí adresou to byl open redirect.
app.MapGet("/SetLanguage/{culture}", (HttpContext context, string culture, string? returnUrl) =>
{
    var cultureInfo = culture == "cs" ? new CultureInfo("cs-CZ") : new CultureInfo("en-US");

    var requestCulture = new RequestCulture(cultureInfo, cultureInfo);
    var cookieName = CookieRequestCultureProvider.DefaultCookieName;
    var cookieValue = CookieRequestCultureProvider.MakeCookieValue(requestCulture);

    context.Response.Cookies.Append(cookieName, cookieValue);
    return Results.LocalRedirect(IsLocalUrl(returnUrl) ? returnUrl! : "/");

    // Stejné pravidlo jako IUrlHelper.IsLocalUrl: začíná jedním "/", ne "//" ani "/\"
    // (prohlížeč je čte jako adresu jiného serveru) a nemá řídicí znaky.
    static bool IsLocalUrl(string? url) =>
        !string.IsNullOrEmpty(url)
        && url[0] == '/'
        && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'))
        && !url.Any(char.IsControl);
});

app.MapBlazorHub();
app.MapFallbackToPage("/_Host");

app.ApplyDbMigrations();

FcmService.Initialize(app.Configuration, app.Logger);

app.Run();

public partial class Program;
