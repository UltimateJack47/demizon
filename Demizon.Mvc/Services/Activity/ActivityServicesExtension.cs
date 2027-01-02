using Demizon.Common.Configuration;
using Demizon.Mvc.Extensions;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Mvc;

namespace Demizon.Mvc.Services.Activity;

/// <summary>Activity journal of the pilot, see docs/features/denik-pilotu.</summary>
public static class ActivityServicesExtension
{
    /// <summary>
    /// Call before any other hosted service is registered: they stop in reverse order, so the writer stops last and
    /// still writes what the others logged.
    /// </summary>
    public static IServiceCollection AddActivityJournal(this IServiceCollection services)
    {
        services.AddOptions<ActivitySettings>().BindConfiguration("Activity");
        services.AddSingleton<ActivityJournal>();
        services.AddSingleton<ILoggerProvider, ActivityLoggerProvider>();
        services.AddScoped<CircuitHandler, ActivityCircuitHandler>();
        services.AddHostedService<ActivityWriter>();
        services.Configure<MvcOptions>(options => options.Filters.Add<ActivityResultFilter>());
        return services;
    }

    /// <summary>The member is known only after authorization, which is what reads the JWT.</summary>
    public static IApplicationBuilder UseActivityMember(this IApplicationBuilder app) => app.Use((context, next) =>
    {
        if (ActivityScope.Current is { } scope)
            scope.MemberId = context.User.FindMemberId();
        return next(context);
    });
}
