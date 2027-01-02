using CryptoHelper;
using Demizon.Contracts.Auth;
using Demizon.Contracts.Members;
using Demizon.Core.Services.Member;
using Demizon.Mvc.Extensions;
using Demizon.Mvc.Helpers;
using Demizon.Mvc.Mapping;
using Demizon.Mvc.Services.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Demizon.Mvc.Controllers.Api;

[ApiController]
[Route("api/members")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
public class MembersController(IMemberService memberService, TokenIssuer tokenIssuer) : ControllerBase
{
    [HttpGet("me")]
    public async Task<ActionResult<MemberProfileDto>> GetMyProfile()
    {
        var memberId = User.GetMemberId();
        var member = await memberService.GetOneAsync(memberId);
        return Ok(member.ToProfileDto());
    }

    [HttpPut("me")]
    public async Task<IActionResult> UpdateMyProfile([FromBody] UpdateProfileRequest request)
    {
        var memberId = User.GetMemberId();
        var member = await memberService.GetOneAsync(memberId);

        member.Name = request.Name.Trim();
        member.Surname = request.Surname.Trim();
        member.Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();

        await memberService.UpdateAsync(memberId, member);
        return Ok();
    }

    /// <summary>
    /// The change ends every session of the member including this one, so the response carries new tokens.
    /// </summary>
    [HttpPut("me/password")]
    public async Task<ActionResult<TokenResponse>> ChangePassword([FromBody] ChangePasswordRequest request)
    {
        var memberId = User.GetMemberId();
        var member = await memberService.GetOneAsync(memberId);

        if (!PasswordHasher.VerifyHashedPassword(member.PasswordHash, request.CurrentPassword))
            return BadRequest(new { error = "Aktuální heslo je nesprávné." });

        if (ValidationHelpers.ValidateNewPassword(request.NewPassword) is { } passwordError)
            return BadRequest(new { error = passwordError });

        var changed = await memberService.ChangePasswordAsync(
            memberId, member.PasswordHash, PasswordHasher.HashPassword(request.NewPassword));
        if (!changed.IsSuccess)
            return changed.ToErrorResponse();

        var tokens = await tokenIssuer.IssueAsync(member);
        return tokens is null ? Unauthorized(new { error = "Invalid credentials." }) : Ok(tokens);
    }
}
