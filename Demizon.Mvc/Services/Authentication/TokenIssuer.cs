using Demizon.Common.Configuration;
using Demizon.Contracts.Auth;
using Demizon.Core.Services.Authentication;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Mvc.Mapping;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Demizon.Mvc.Services.Authentication;

/// <summary>Issues the JWT and refresh token pair for the mobile client.</summary>
/// <remarks>
/// Both methods run in a transaction, which in SQLite holds the write lock from the start. A password change
/// (<c>MemberService.UpdateAsync</c>) therefore comes either before, and nothing is issued, or after, and it
/// revokes the new token. Without that a refresh in progress could outlive the change.
/// </remarks>
public sealed class TokenIssuer(
    DemizonContext db,
    TokenService tokenService,
    RefreshTokenService refreshTokenService,
    IOptions<JwtSettings> jwtOptions)
{
    /// <summary>
    /// Issues tokens to a member who has just proved their password.
    /// Returns <c>null</c> when the password has changed since the member was loaded.
    /// </summary>
    public async Task<TokenResponse?> IssueAsync(Member member)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        // Compared here, not in the query: query parameters end up in the log of a Debug build.
        var storedHash = await db.Members.Where(m => m.Id == member.Id).Select(m => m.PasswordHash).SingleOrDefaultAsync();
        if (storedHash != member.PasswordHash)
            return null;

        var response = await CreateResponseAsync(member);
        await transaction.CommitAsync();
        return response;
    }

    /// <summary>Exchanges a refresh token for a new pair. Returns <c>null</c> when it is no longer valid.</summary>
    public async Task<TokenResponse?> RefreshAsync(string? rawRefreshToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var memberId = await refreshTokenService.ValidateAsync(rawRefreshToken);
        if (memberId is null)
        {
            // Reuse of a rotated token has just signed the member out everywhere, a rollback would undo that.
            await transaction.CommitAsync();
            return null;
        }

        // The global filter hides soft-deleted members.
        var member = await db.Members.SingleOrDefaultAsync(m => m.Id == memberId);
        if (member is null || member.IsExternal)
            return null;

        var response = await CreateResponseAsync(member);
        await transaction.CommitAsync();
        return response;
    }

    private async Task<TokenResponse> CreateResponseAsync(Member member) => new(
        tokenService.GenerateToken(member),
        await refreshTokenService.CreateAsync(member.Id, jwtOptions.Value.RefreshTokenExpirationDays),
        tokenService.ExpirationMinutes * 60,
        member.ToRoleNames(),
        member.GoogleConnectedAt != null,
        member.Id);
}
