using System.Globalization;
using Bunit;
using Demizon.Core.Services.Storage;
using Demizon.Mvc.Pages.Public;
using Demizon.Mvc.Services;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace Demizon.Tests.Web.Components;

public class PrivacyPolicyTests
{
    /// <summary>The page is a promise to the members, so it must name the periods the cleanup really uses.</summary>
    [Theory]
    [InlineData("cs-CZ", "Záznam činnosti mažeme po {0} dnech a historii změn po {1} dnech.", "Po {0} dnech se záznamy")]
    [InlineData("en-US", "The activity record is deleted after {0} days and the history of changes after {1} days.",
        "automatically after {0} days")]
    public async Task Slibuje_stejne_lhuty_jake_dodrzuje_uklid(string culture, string retention, string activity)
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(culture);
        await using var context = new BunitContext();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddMudServices();
        // Injected into every component by _Imports.razor.
        context.Services.AddLocalization();
        context.Services.AddScoped<PageService>();

        var page = context.Render<PrivacyPolicy>();

        var words = string.Join(' ', page.Nodes.Select(n => n.TextContent))
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var content = string.Join(' ', words);
        var activityDays = DiskMaintenanceService.ActivityRetention.Days;
        Assert.Contains(string.Format(retention, activityDays, DiskMaintenanceService.AuditLogRetention.Days), content);
        Assert.Contains(string.Format(activity, activityDays), content);
    }
}
