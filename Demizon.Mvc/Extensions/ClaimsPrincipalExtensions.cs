using System.Security.Claims;

namespace Demizon.Mvc.Extensions;

public static class ClaimsPrincipalExtensions
{
    public static int GetMemberId(this ClaimsPrincipal user)
        => int.Parse(user.FindFirstValue(ClaimTypes.PrimarySid)
            ?? throw new InvalidOperationException("Member ID claim missing."));

    /// <summary><c>null</c> = nobody is signed in.</summary>
    public static int? FindMemberId(this ClaimsPrincipal user)
        => int.TryParse(user.FindFirstValue(ClaimTypes.PrimarySid), out var id) ? id : null;
}
