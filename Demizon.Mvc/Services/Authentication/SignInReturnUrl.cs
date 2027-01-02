using Microsoft.AspNetCore.Http.HttpResults;

namespace Demizon.Mvc.Services.Authentication;

/// <summary>
/// Where a member lands after signing in. The address comes from the query of the login page, so anyone can put
/// anything into a link; only a page of this site may get through.
/// </summary>
public static class SignInReturnUrl
{
    public const string Default = "/Admin";

    /// <summary>Query parameter of the login page and the name of the form field.</summary>
    public const string FieldName = "returnUrl";

    /// <summary>
    /// Signing in must not end on a page that signs the member out or asks for the password again. SetLanguage
    /// redirects further, so it could lead there.
    /// </summary>
    private static readonly string[] SignInPages = ["Login", "Logout", "SignOut", "ProcessLogin", "SetLanguage"];

    public static string LoginPage(string returnUrl, bool failed = false) =>
        $"/Login{(failed ? "/true" : "")}?{FieldName}={Uri.EscapeDataString(returnUrl)}";

    /// <returns>The address to redirect to, escaped for the header, or <c>null</c> when it is not allowed.</returns>
    public static string? Validate(string? returnUrl)
    {
        // IsLocalUrl also accepts "~/", which a plain redirect does not resolve. The host is prepended as text, because
        // on Linux Uri takes a lone "/path" for a file.
        if (returnUrl is null || !returnUrl.StartsWith('/') || !RedirectHttpResult.IsLocalUrl(returnUrl)
            || !Uri.TryCreate("http://site.invalid" + returnUrl, UriKind.Absolute, out var uri))
            return null;

        // Uri has resolved "..", "%2e%2e" and "\" as the browser would. The rest is decoded once, as the server does.
        var path = Uri.UnescapeDataString(uri.AbsolutePath);
        var segments = path.Split('/', '\\');
        if (!RedirectHttpResult.IsLocalUrl(path) || segments.Contains("..")
            || SignInPages.Contains(segments[1], StringComparer.OrdinalIgnoreCase))
            return null;

        return uri.PathAndQuery + uri.Fragment;
    }
}
