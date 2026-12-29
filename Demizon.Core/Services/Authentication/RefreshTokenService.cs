using CryptoHelper;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Demizon.Core.Services.Authentication;

/// <summary>
/// Spravuje refresh tokeny – generování, validaci a rotaci.
/// </summary>
public class RefreshTokenService(DemizonContext db, ILogger<RefreshTokenService> logger)
{
    private const int TokenByteLength = 64;

    /// <summary>
    /// Do téhle doby se opakované použití vyměněného tokenu jen odmítne: nejspíš se klientovi ztratila odpověď.
    /// </summary>
    public static readonly TimeSpan ReuseGracePeriod = TimeSpan.FromMinutes(1);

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
    /// Ověří raw token a spotřebuje ho, protože se mění za nový. Vrátí MemberId, pokud platil, jinak null.
    /// Revokace je atomická podmíněným UPDATE (WHERE IsRevoked = 0) — zabraňuje replay útoku
    /// při souběžných požadavcích se stejným tokenem.
    /// <para>
    /// Když token už jednou vyměněný byl a uplynulo víc než <see cref="ReuseGracePeriod"/>, má ho nejspíš
    /// i někdo cizí. Člen se proto odhlásí všude. Volající musí svou transakci potvrdit i při null,
    /// jinak se odhlášení vrátí zpátky.
    /// </para>
    /// </summary>
    public async Task<int?> ValidateAsync(string? rawToken, DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var match = await FindAsync(rawToken, now);
        if (match is null)
            return null;

        if (match.IsRevoked)
        {
            if (now - match.RotatedAt > ReuseGracePeriod)
            {
                await RevokeAllAsync(db, match.MemberId);
                logger.LogWarning(
                    "Rotated refresh token of member {MemberId} was used again, all refresh tokens of the member were revoked.",
                    match.MemberId);
            }

            return null;
        }

        // Atomicky revokujeme token podmíněným UPDATE — vrátí 0 pokud již byl revokován
        // souběžným požadavkem (token rotation replay ochrana).
        var updated = await db.RefreshTokens
            .Where(t => t.Id == match.Id && !t.IsRevoked)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.IsRevoked, true)
                .SetProperty(t => t.RotatedAt, now));

        if (updated == 0)
            return null;

        return match.MemberId;
    }

    /// <summary>
    /// Zruší jen tenhle token, ostatní zařízení člena zůstanou přihlášená. Neznámý, prošlý, zrušený nebo už
    /// vyměněný token není chyba a nic nezmění.
    /// </summary>
    public async Task RevokeAsync(string? rawToken)
    {
        var match = await FindAsync(rawToken, DateTime.UtcNow);
        if (match is null)
            return;

        await db.RefreshTokens
            .Where(t => t.Id == match.Id && !t.IsRevoked)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsRevoked, true));
    }

    /// <summary>
    /// Zruší všechny refresh tokeny člena. <see cref="RefreshToken.RotatedAt"/> se vynuluje i u dříve
    /// vyměněných: kdo takový token má, by jím jinak mohl člena odhlašovat pořád dokola.
    /// </summary>
    public static Task RevokeAllAsync(DemizonContext db, int memberId) =>
        db.RefreshTokens
            .Where(t => t.MemberId == memberId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.IsRevoked, true)
                .SetProperty(t => t.RotatedAt, (DateTime?)null));

    /// <summary>
    /// Najde neprošlý token, který platí nebo byl vyměněný. Filtruje přes TokenPrefix index v DB,
    /// bcrypt ověření probíhá jen na 1–2 kandidátech.
    /// </summary>
    private async Task<RefreshToken?> FindAsync(string? rawToken, DateTime now)
    {
        if (string.IsNullOrEmpty(rawToken) || rawToken.Length < 8)
            return null;

        var prefix = rawToken[..8];
        // No tracking: ExecuteUpdate does not touch tracked entities, a second call would read stale values.
        var candidates = await db.RefreshTokens
            .AsNoTracking()
            .Where(t => (!t.IsRevoked || t.RotatedAt != null) && t.ExpiresAt > now && t.TokenPrefix == prefix)
            .ToListAsync();

        return candidates.FirstOrDefault(t => PasswordHasher.VerifyHashedPassword(t.TokenHash, rawToken));
    }

    private static string GenerateSecureToken()
    {
        var bytes = new byte[TokenByteLength];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes);
    }
}
