using System.Security.Claims;
using CryptoHelper;
using Demizon.Core.Services.Authentication;
using Demizon.Core.Services.Member;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Demizon.Mvc.Services.Authentication;

public sealed class AuthenticationService(IMemberService memberService) : IAuthenticationService
{
    private IMemberService MemberService { get; set; } = memberService;

    // Konstantní dummy hash – zajistí stejný response time i pro neexistující uživatele
    private static readonly string DummyHash = PasswordHasher.HashPassword("timing-attack-defense");

    public async Task Login(HttpContext context)
    {
        var returnUrl = SignInReturnUrl.Validate(context.Request.Form[SignInReturnUrl.FieldName]);
        var failedUrl = returnUrl is null ? "/Login/true" : SignInReturnUrl.LoginPage(returnUrl, failed: true);

        var userAccount = MemberService.GetOneByLogin(context.Request.Form["Login"].ToString());
        var isPasswordCorrect =
            PasswordHasher.VerifyHashedPassword(userAccount?.PasswordHash ?? DummyHash, context.Request.Form["Password"]);
        if (userAccount is null || !isPasswordCorrect)
        {
            context.Response.Redirect(failedUrl);
            return;
        }

        if (userAccount.IsExternal)
        {
            context.Response.Redirect(failedUrl);
            return;
        }

        var rememberMe = context.Request.Form.ContainsKey("RememberMe");
        var properties = new AuthenticationProperties
        {
            IsPersistent = rememberMe,
        };

        var claims = new List<Claim>
        {
            new(ClaimTypes.Name, userAccount.Login),
            new(ClaimTypes.PrimarySid, userAccount.Id.ToString()),
            new(PasswordFingerprint.ClaimType, PasswordFingerprint.Compute(userAccount.PasswordHash))
        };
        if (rememberMe)
            claims.Add(new Claim(PasswordChangeSignIn.RememberMeClaimType, "true"));
        claims.AddRange(userAccount.Roles.Select(r => new Claim(ClaimTypes.Role, r.Role.ToString())));

        await context.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(
            claims, CookieAuthenticationDefaults.AuthenticationScheme)), properties);

        context.Response.Redirect(context.Request.Form.ContainsKey(PasswordChangeSignIn.FormField)
            ? "/Admin/Profile?passwordChanged=true"
            : returnUrl ?? SignInReturnUrl.Default);
    }

    public async Task Logout(HttpContext context)
    {
        await context.SignOutAsync();
        context.Response.Redirect("/");
    }
}
