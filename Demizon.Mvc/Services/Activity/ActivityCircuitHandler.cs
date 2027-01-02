using Demizon.Dal.Entities;
using Demizon.Mvc.Extensions;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace Demizon.Mvc.Services.Activity;

/// <summary>Everything that runs in a circuit, its first render included, runs in one <see cref="ActivityScope"/>.</summary>
public sealed class ActivityCircuitHandler(AuthenticationStateProvider authentication) : CircuitHandler
{
    private ActivityScope? _scope;

    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(
        Func<CircuitInboundActivityContext, Task> next) => async context =>
    {
        // The first time the current scope still belongs to the connection, which knows the browser.
        _scope ??= new ActivityScope(ActivitySource.Web) { Client = ActivityScope.Current?.Client };
        // Every time: the revalidation may have signed the member out meanwhile.
        _scope.MemberId = (await authentication.GetAuthenticationStateAsync()).User.FindMemberId();
        ActivityScope.Current = _scope;
        await next(context);
    };
}
