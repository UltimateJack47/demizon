using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using Demizon.Contracts.Rehearsals;
using Demizon.Core.Services.Rehearsal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Pages.Admin.Attendance;
using Demizon.Mvc.ViewModels;
using Demizon.Tests.Web.Infrastructure;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Demizon.Tests.Web;

/// <summary>
/// Pages and the API half an hour after midnight on New Year's Day in Prague, when a server in UTC still has
/// Thursday, the last day of the old year. The pages are not rendered, they only get the real services.
/// </summary>
[Collection("WebHost")]
public sealed class PragueTodayTests : IDisposable
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly DateTime NewYear = new(2021, 1, 1);

    private readonly CalendarApiFactory _baseFactory = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly IServiceScope _circuit;

    public PragueTodayTests()
    {
        var now = new DateTimeOffset(2020, 12, 31, 23, 30, 0, TimeSpan.Zero);
        _factory = _baseFactory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<TimeProvider>(new EventsApiTests.FixedTime(now))));
        _circuit = _factory.Services.CreateScope();
        // The snackbar needs the NavigationManager, which otherwise only the circuit initializes.
        ((IHostEnvironmentNavigationManager)_circuit.ServiceProvider.GetRequiredService<NavigationManager>())
            .Initialize("http://localhost/", "http://localhost/");
    }

    public void Dispose()
    {
        _circuit.Dispose();
        _factory.Dispose();
        _baseFactory.Dispose();
    }

    private async Task<T> OpenAsync<T>() where T : ComponentBase, new()
    {
        var page = new T();
        foreach (var property in typeof(T).GetProperties(Any)
                     .Where(p => p.GetCustomAttribute<InjectAttribute>() is not null))
        {
            property.SetValue(page, _circuit.ServiceProvider.GetRequiredService(property.PropertyType));
        }

        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.PrimarySid, _baseFactory.MemberId.ToString())], "test"));
        typeof(T).GetProperty("AuthenticationState", Any)?.SetValue(page, Task.FromResult(new AuthenticationState(user)));
        await (Task)typeof(T).GetMethod("OnInitializedAsync", Any)!.Invoke(page, [])!;
        return page;
    }

    private static TValue Get<TValue>(object page, string member) =>
        (TValue)(page.GetType().GetField(member, Any)?.GetValue(page) ?? page.GetType().GetProperty(member, Any)!.GetValue(page))!;

    private async Task SeedCancellationAsync(DateTime from, DateTime to, string reason)
    {
        await using var db = _baseFactory.NewContext();
        db.RehearsalCancellations.Add(new RehearsalCancellation
        {
            DateFrom = DateOnly.FromDateTime(from), DateTo = DateOnly.FromDateTime(to), Reason = reason,
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Dochazka_se_otevre_na_novem_mesici()
    {
        var page = await OpenAsync<MemberAttendance>();

        Assert.Equal(NewYear, Get<DateTime>(page, "CurrentMonth"));
    }

    [Fact]
    public async Task Statistiky_jsou_za_novy_rok()
    {
        var page = await OpenAsync<AttendanceStats>();

        Assert.Equal((NewYear, NewYear), (Get<DateTime?>(page, "_dateFrom"), Get<DateTime?>(page, "_dateTo")));
    }

    /// <summary>The list of cancelled rehearsals starts with the previous month, which is December, not November.</summary>
    [Fact]
    public async Task Prehled_zkousek_zacina_novym_rokem()
    {
        await SeedCancellationAsync(new DateTime(2020, 11, 20), new DateTime(2020, 11, 20), "listopad");
        await SeedCancellationAsync(new DateTime(2020, 12, 18), new DateTime(2020, 12, 18), "prosinec");

        var page = await OpenAsync<Rehearsals>();

        Assert.Equal(NewYear, Get<IReadOnlyList<RehearsalOccurrence>>(page, "_upcoming")[0].Day);
        Assert.Equal(["prosinec"], Get<IReadOnlyList<RehearsalCancellation>>(page, "_cancellations").Select(c => c.Reason));
    }

    [Fact]
    public async Task Verejny_web_neukazuje_vcerejsi_akci()
    {
        await using (var db = _baseFactory.NewContext())
        {
            foreach (var (name, day) in new[] { ("včera", NewYear.AddDays(-1)), ("dnes", NewYear) })
                db.Events.Add(new Event { Name = name, DateFrom = day.AddHours(18), DateTo = day.AddHours(20), IsPublic = true });
            await db.SaveChangesAsync();
        }

        var page = await OpenAsync<Mvc.Pages.Public.Events>();

        Assert.Equal(["dnes"], Get<List<EventViewModel>>(page, "UpcomingEvents").Select(e => e.Name));
    }

    [Fact]
    public async Task Api_vyjimek_zacina_prazskym_dnem()
    {
        await SeedCancellationAsync(NewYear.AddDays(-7), NewYear.AddDays(-1), "včera");
        await SeedCancellationAsync(NewYear, NewYear, "dnes");
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _baseFactory.MemberToken());

        var cancellations = await client.GetFromJsonAsync<List<RehearsalCancellationDto>>("/api/rehearsals/cancellations");

        Assert.Equal(["dnes"], cancellations!.Select(c => c.Reason));
    }
}
