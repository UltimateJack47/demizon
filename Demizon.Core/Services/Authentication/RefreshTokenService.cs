using CryptoHelper;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Microsoft.EntityFrameworkCore;

namespace Demizon.Core.Services.Authentication;

/// <summary>
/// Spravuje refresh tokeny – generování, validaci a rotaci.
/// </summary>
public class RefreshTokenService(DemizonContext db)
{
    private const int TokenByteLength = 64;

    /// <summary>
    /// Vygeneruje nový refresh token, uloží jeho hash do DB a vrátí raw hodnotu pro klienta.
    /// Ostatních tokenů člena se nedotkne: každé zařízení má svůj. Všechny ruší až změna hesla
    /// (<c>MemberService.UpdateAsync</c>).
    /// </summary>
    public async Task<string> CreateAsync(int memberId, int expirationDays)
    {
        var rawToken = GenerateSecureToken();
        var tokenHash = PasswordHasher.HashPassword(rawToken);

        db.RefreshTokens.Add(new RefreshToken
        {
            MemberId = memberId,
            TokenHash = tokenHash,
            TokenPrefix = rawToken[..8],
            ExpiresAt = DateTime.UtcNow.AddDays(expirationDays),
            CreatedAt = DateTime.UtcNow,
        });

        await db.SaveChangesAsync();
        return rawToken;
    }

    /// <summary>
    /// Ověří raw token – vrátí MemberId pokud je platný, jinak null.
    /// Filtruje přes TokenPrefix index v DB, bcrypt ověření probíhá jen na 1–2 kandidátech.
    /// Revokace je atomická podmíněným UPDATE (WHERE IsRevoked = 0) — zabraňuje replay útoku
    /// při souběžných požadavcích se stejným tokenem.
    /// </summary>
    public async Task<int?> ValidateAsync(string? rawToken)
    {
        if (string.IsNullOrEmpty(rawToken) || rawToken.Length < 8)
            return null;

        var prefix = rawToken[..8];
        var candidates = await db.RefreshTokens
            .Where(t => !t.IsRevoked && t.ExpiresAt > DateTime.UtcNow && t.TokenPrefix == prefix)
            .ToListAsync();

        var match = candidates.FirstOrDefault(t => PasswordHasher.VerifyHashedPassword(t.TokenHash, rawToken));

        if (match is null)
            return null;

        // Atomicky revokujeme token podmíněným UPDATE — vrátí 0 pokud již byl revokován
        // souběžným požadavkem (token rotation replay ochrana).
        var updated = await db.RefreshTokens
            .Where(t => t.Id == match.Id && !t.IsRevoked)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsRevoked, true));

        if (updated == 0)
            return null;

        return match.MemberId;
    }

    /// <summary>
    /// Zruší jen tenhle token, ostatní zařízení člena zůstanou přihlášená. Neznámý, prošlý nebo už
    /// zrušený token není chyba: <see cref="ValidateAsync"/> platný token spotřebuje, ostatní nechá být.
    /// </summary>
    public Task RevokeAsync(string? rawToken) => ValidateAsync(rawToken);

    private static string GenerateSecureToken()
    {
        var bytes = new byte[TokenByteLength];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes);
    }
}
