using System.Reflection;
using Demizon.Core.Services.Announcement;
using Demizon.Mvc.Pages.Admin.Announcement.Components;
using Microsoft.AspNetCore.Components;
using MudBlazor;

namespace Demizon.Tests.Unit;

/// <summary>
/// Druhé klepnutí během ukládání. E2E test ho nezachytí, SQLite uloží dřív, než klepnutí dorazí. Dialog se nevykresluje.
/// </summary>
public class AnnouncementFormDialogTests
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    [Fact]
    public async Task Druhe_klepnuti_behem_ukladani_nic_neulozi_a_po_chybe_jde_ulozit_znovu()
    {
        var saving = new TaskCompletionSource<string?>();
        var saves = 0;
        var dialog = WithoutRenderer(new AnnouncementFormDialog());
        Set(dialog, nameof(AnnouncementFormDialog.Save), (AnnouncementInput _, bool _) =>
        {
            saves++;
            return saving.Task;
        });
        typeof(AnnouncementFormDialog).GetField("_form", Any)!.SetValue(dialog, WithoutRenderer(new MudForm()));
        typeof(AnnouncementFormDialog).GetField("_title", Any)!.SetValue(dialog, "Sraz");
        typeof(AnnouncementFormDialog).GetField("_body", Any)!.SetValue(dialog, "V sedm.");

        var first = SaveAsync(dialog);
        var second = SaveAsync(dialog);
        Assert.Equal(1, saves);

        saving.SetResult("Oznámení se nepodařilo uložit.");
        await Task.WhenAll(first, second);
        await SaveAsync(dialog);
        Assert.Equal(2, saves);
    }

    private static Task SaveAsync(AnnouncementFormDialog dialog) =>
        (Task)typeof(AnnouncementFormDialog).GetMethod("SaveAsync", Any)!.Invoke(dialog, [])!;

    private static void Set(AnnouncementFormDialog dialog, string property, Func<AnnouncementInput, bool, Task<string?>> value) =>
        typeof(AnnouncementFormDialog).GetProperty(property)!.SetValue(dialog, value);

    /// <summary><c>StateHasChanged</c> by bez rendereru spadlo, takhle čeká na vykreslení, které nepřijde.</summary>
    private static T WithoutRenderer<T>(T component) where T : ComponentBase
    {
        typeof(ComponentBase).GetField("_hasPendingQueuedRender", Any)!.SetValue(component, true);
        return component;
    }
}
