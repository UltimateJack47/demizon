using System.Security.Claims;
using CryptoHelper;
using Demizon.Common.Configuration;
using Demizon.Core.Services.Authentication;
using Demizon.Core.Services.Member;
using Demizon.Mvc.Mapping;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;

namespace Demizon.Mvc.Services.Authentication;

public sealed class AuthenticationService(
    IMemberService memberService,
    TokenService tokenService,
    RefreshTokenService refreshTokenService,
    IOptions<JwtSettings> jwtOptions) : IAuthenticationService
{
    private IMemberService MemberService { get; set; } = memberService;

    // Konstantní dummy hash – zajistí stejný response time i pro neexistující uživatele
    private static readonly string DummyHash = PasswordHasher.HashPassword("timing-attack-defense");

    public async Task Login(HttpContext context)
    {
        var userAccount = MemberService.GetOneByLogin(context.Request.Form["Login"].ToString());
        var isPasswordCorrect =
            PasswordHasher.VerifyHashedPassword(userAccount?.PasswordHash ?? DummyHash, context.Request.Form["Password"]);
        if (userAccount is null || !isPasswordCorrect)
        {
            context.Response.Redirect("/Login/true");
            return;
        }

        if (userAccount.IsExternal)
        {
            context.Response.Redirect("/Login/true");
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
            : "/Admin");
    }

    public async Task Logout(HttpContext context)
    {
        await context.SignOutAsync();
        context.Response.Redirect("/");
    }

    public async Task IssueToken(HttpContext context)
    {
        string? login = null;
        string? password = null;

        if (context.Request.HasJsonContentType())
        {
            var body = await context.Request.ReadFromJsonAsync<TokenRequest>();
            login = body?.Login;
            password = body?.Password;
        }
        else
        {
            login = context.Request.Form["Login"].ToString();
            password = context.Request.Form["Password"].ToString();
        }

        var userAccount = MemberService.GetOneByLogin(login ?? string.Empty);
        var isPasswordCorrect = PasswordHasher.VerifyHashedPassword(userAccount?.PasswordHash ?? DummyHash, password ?? string.Empty);

        if (userAccount is null || !isPasswordCorrect)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "Invalid credentials." });
            return;
        }

        if (userAccount.IsExternal)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "Invalid credentials." });
            return;
        }

        var token = tokenService.GenerateToken(userAccount);
        var refreshToken = await refreshTokenService.CreateAsync(userAccount.Id, jwtOptions.Value.RefreshTokenExpirationDays);
        await context.Response.WriteAsJsonAsync(new
        {
            token,
            refreshToken,
            expiresIn = tokenService.ExpirationMinutes * 60,
            roles = userAccount.ToRoleNames(),
        });
    }

    private sealed record TokenRequest(string Login, string Password);
}
