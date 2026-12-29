using System.Reflection;
using Demizon.Mvc.Pages.Admin.Attendance;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;

namespace Demizon.Tests.Unit;

/// <summary>Stránka v administraci bez <c>[Authorize]</c> spoléhá jen na layout, a to se snadno přehlédne.</summary>
public class AdminPagesAuthorizationTests
{
    [Fact]
    public void Kazda_stranka_administrace_vyzaduje_prihlaseni()
    {
        var pages = typeof(MemberAttendance).Assembly.GetTypes()
            .Where(t => t.Namespace?.StartsWith("Demizon.Mvc.Pages.Admin", StringComparison.Ordinal) == true)
            .Where(t => t.GetCustomAttributes<RouteAttribute>().Any())
            .ToList();

        Assert.NotEmpty(pages);
        Assert.Empty(pages.Where(p => !p.GetCustomAttributes<AuthorizeAttribute>().Any()).Select(p => p.FullName));
    }
}
