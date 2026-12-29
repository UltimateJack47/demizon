using System.Security.Claims;
using Microsoft.JSInterop;

namespace Demizon.Mvc.Services.Authentication;

/// <summary>
/// Keeps a browser signed in after the member changed their own password in it. The change invalidates every
/// cookie and a Blazor circuit cannot write a new one, so the page posts the new password to
/// <c>/ProcessLogin</c> as the login form does.
/// </summary>
public static class PasswordChangeSignIn
{
    /// <summary>Set in the cookie when it is persistent; the circuit cannot see that otherwise.</summary>
    public const string RememberMeClaimType = "remember_me";

    /// <summary>Form field that sends the member back to the profile instead of the dashboard.</summary>
    public const string FormField = "PasswordChanged";

    public static ValueTask SignInAgainAsync(this IJSRuntime js, ClaimsPrincipal user, string login, string newPassword) =>
        js.InvokeVoidAsync("demizonSignInAgain", login, newPassword, user.HasClaim(c => c.Type == RememberMeClaimType));
}
