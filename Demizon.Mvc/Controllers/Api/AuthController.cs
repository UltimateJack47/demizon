using CryptoHelper;
using Demizon.Contracts.Auth;
using Demizon.Core.Services.Member;
using Demizon.Mvc.Services.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Demizon.Mvc.Controllers.Api;

[ApiController]
[Route("api/auth")]
public class AuthController(
    IMemberService memberService,
    TokenIssuer tokenIssuer) : ControllerBase
{
    private static readonly string DummyHash = PasswordHasher.HashPassword("timing-attack-defense");

    [HttpPost("token")]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<TokenResponse>> Token([FromBody] TokenRequest request)
    {
        var member = memberService.GetOneByLogin(request.Login);
        var isValid = PasswordHasher.VerifyHashedPassword(member?.PasswordHash ?? DummyHash, request.Password);

        if (member is null || !isValid || member.IsExternal)
            return Unauthorized(new { error = "Invalid credentials." });

        var tokens = await tokenIssuer.IssueAsync(member);
        return tokens is null ? Unauthorized(new { error = "Invalid credentials." }) : Ok(tokens);
    }

    [HttpPost("refresh")]
    [EnableRateLimiting("refresh")]
    public async Task<ActionResult<TokenResponse>> Refresh([FromBody] RefreshRequest request)
    {
        var tokens = await tokenIssuer.RefreshAsync(request.RefreshToken);
        return tokens is null ? Unauthorized(new { error = "Invalid or expired refresh token." }) : Ok(tokens);
    }
}
