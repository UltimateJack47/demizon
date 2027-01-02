using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using Demizon.Mvc.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;

namespace Demizon.Tests.Web.Components;

/// <summary>
/// Dialog vykreslený přes skutečný <c>MudDialogProvider</c>, ale bez prohlížeče, serveru a databáze. Patří sem
/// větve formulářů, které by v E2E stály celý průchod aplikací. Vzhled a JavaScript hlídá E2E.
/// </summary>
public abstract class DialogTestBase : IAsyncLifetime
{
    private readonly BunitContext _context = new();
    private IRenderedComponent<MudDialogProvider> _provider = null!;

    public virtual Task InitializeAsync()
    {
        // The web runs in Czech, the formats of dates and numbers depend on it.
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo("cs-CZ");
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _context.Services.AddMudServices();
        // Injected into every component by _Imports.razor.
        _context.Services.AddLocalization();
        _context.Services.AddScoped<PageService>();
        ConfigureServices(_context.Services);
        _context.Render<MudPopoverProvider>();
        _provider = _context.Render<MudDialogProvider>();
        return Task.CompletedTask;
    }

    public virtual async Task DisposeAsync() => await _context.DisposeAsync();

    /// <summary>Služby, které si dialog vkládá sám.</summary>
    protected virtual void ConfigureServices(IServiceCollection services)
    {
    }

    protected BunitJSInterop JSInterop => _context.JSInterop;

    protected IEnumerable<string?> Snackbars =>
        _context.Services.GetRequiredService<ISnackbar>().ShownSnackbars.Select(s => s.Message);

    protected async Task<IDialogReference> OpenAsync<TDialog>(DialogParameters<TDialog> parameters)
        where TDialog : IComponent
    {
        var dialogs = _context.Services.GetRequiredService<IDialogService>();
        var reference = await _provider.InvokeAsync(() => dialogs.ShowAsync<TDialog>(null, parameters));
        _provider.WaitForElement(".mud-dialog");
        return reference;
    }

    protected string Text => _provider.Find(".mud-dialog").TextContent;

    protected IElement Button(string text) =>
        _provider.FindAll(".mud-dialog button").Single(b => b.TextContent.Trim() == text);

    protected bool HasButton(string text) =>
        _provider.FindAll(".mud-dialog button").Any(b => b.TextContent.Trim() == text);

    protected Task ClickAsync(string button) => Button(button).ClickAsync(new());

    protected IRenderedComponent<TComponent> Component<TComponent>(Func<TComponent, bool>? where = null)
        where TComponent : IComponent =>
        _provider.FindComponents<TComponent>().Single(c => where is null || where(c.Instance));

    protected bool Has<TComponent>(Func<TComponent, bool> where) where TComponent : IComponent =>
        _provider.FindComponents<TComponent>().Any(c => where(c.Instance));

    /// <summary>Totéž, co komponenta udělá po výběru uživatele.</summary>
    protected Task ChangeAsync<T>(EventCallback<T> changed, T value) =>
        _provider.InvokeAsync(() => changed.InvokeAsync(value));

    /// <summary>Napíše do textového pole a opustí ho.</summary>
    protected Task TypeAsync(string label, string? value) =>
        Component<MudTextField<string>>(f => f.Label == label).Find("input").ChangeAsync(new() { Value = value });

    protected Task CheckAsync(string label, bool value) =>
        Component<MudCheckBox<bool>>(c => c.Label == label).Find("input").ChangeAsync(new() { Value = value });

    protected bool HasField(string label) => Has<MudTextField<string>>(f => f.Label == label);

    /// <summary>Dialog se zavřel a tohle vrátil.</summary>
    protected static async Task<T> ResultAsync<T>(IDialogReference dialog)
    {
        var result = await dialog.Result.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(result);
        Assert.False(result.Canceled);
        return Assert.IsType<T>(result.Data);
    }

    protected static void AssertStaysOpen(IDialogReference dialog) => Assert.False(dialog.Result.IsCompleted);
}
