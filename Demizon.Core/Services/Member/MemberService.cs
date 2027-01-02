using Demizon.Common.Exceptions;
using Demizon.Core.Services.Authentication;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Dal.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Demizon.Core.Services.Member;

public class MemberService(DemizonContext demizonContext, ILogger<MemberService> logger) : IMemberService
{
    private DemizonContext DemizonContext { get; set; } = demizonContext;

    public async Task<Dal.Entities.Member> GetOneAsync(int id)
    {
        return await DemizonContext.Members.FindAsync(id) ??
               throw new EntityNotFoundException($"Member with id: {id} not found.");
    }

    public Dal.Entities.Member? GetOneByLogin(string? login)
    {
        return DemizonContext.Members.FirstOrDefault(x => x.Login == login);
    }

    public IQueryable<Dal.Entities.Member> GetAll()
    {
        return DemizonContext.Members.Where(x => x.DeletedAt == null);
    }

    public async Task UpdateAsync(int id, Dal.Entities.Member updatedMember)
    {
        var entity = await DemizonContext.Members.FindAsync(id);
        if (entity is null)
        {
            throw new EntityNotFoundException($"Member with id: {id} not found.");
        }

        var entry = DemizonContext.Entry(entity);
        // A form without a new password sends no hash. The original value is compared because the API
        // edits the tracked entity directly.
        var storedHash = entry.Property(m => m.PasswordHash).OriginalValue;
        var newHash = string.IsNullOrEmpty(updatedMember.PasswordHash) ? storedHash : updatedMember.PasswordHash;
        var passwordChanged = newHash != storedHash;

        // The only place that changes a password, so the refresh tokens are revoked and the push registrations
        // removed here, together with it. The cookie and JWT end by themselves, see PasswordFingerprint.
        await using var transaction = passwordChanged && DemizonContext.Database.CurrentTransaction is null
            ? await DemizonContext.Database.BeginTransactionAsync()
            : null;
        if (passwordChanged)
        {
            await RefreshTokenService.RevokeAllAsync(DemizonContext, id);
            // Directly in the database: this context may still track a row that is already gone (Blazor circuit),
            // and removing such an entity would fail the whole change.
            await DemizonContext.DeviceTokens.Where(t => t.MemberId == id).ExecuteDeleteAsync();
            await DemizonContext.PushSubscriptions.Where(s => s.MemberId == id).ExecuteDeleteAsync();
        }

        entry.CurrentValues.SetValues(updatedMember);
        entity.PasswordHash = newHash;
        entry.State = EntityState.Modified;

        // An unchanged hash is not written: this context may live as long as a Blazor circuit and would put back
        // a password that was changed elsewhere in the meantime.
        entry.Property(m => m.PasswordHash).IsModified = passwordChanged;

        // Pole, která formulář nenese a spravují je vlastní metody (Connect/Disconnect, CostumeQrService, DeleteAsync).
        // Fotky taky ne, ty mění MemberPhotoService.
        entry.Property(m => m.GoogleRefreshToken).IsModified = false;
        entry.Property(m => m.GoogleCalendarId).IsModified = false;
        entry.Property(m => m.GoogleConnectedAt).IsModified = false;
        entry.Property(m => m.CostumeQrToken).IsModified = false;
        entry.Property(m => m.DeletedAt).IsModified = false;

        await DemizonContext.SaveChangesWithRecoveryAsync();
        if (transaction is not null)
            await transaction.CommitAsync();
    }

    public async Task<Common.Result> ChangePasswordAsync(int id, string verifiedHash, string newHash)
    {
        try
        {
            // In SQLite the transaction holds the write lock from the start, so nobody changes the hash after the check.
            await using var transaction = await DemizonContext.Database.BeginTransactionAsync();
            // Compared here, not in the query: query parameters end up in the log of a Debug build.
            var storedHash = await DemizonContext.Members.Where(m => m.Id == id).Select(m => m.PasswordHash)
                .SingleOrDefaultAsync();
            if (storedHash is null)
                return Common.Result.NotFound("Člen nebyl nalezen.");
            if (storedHash != verifiedHash)
                return Common.Result.Rejected("Aktuální heslo je nesprávné.");

            var member = await GetOneAsync(id);
            member.PasswordHash = newHash;
            await UpdateAsync(id, member);
            await transaction.CommitAsync();
            return Common.Result.Ok();
        }
        catch (Exception ex)
        {
            DemizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to change the password of member {MemberId}.", id);
            return Common.Result.Fail("Heslo se nepodařilo změnit.");
        }
    }

    public async Task<Common.Result> CheckLoginAsync(string login, int? memberId = null)
    {
        var taken = await DemizonContext.Members.IgnoreQueryFilters()
            .AnyAsync(m => m.Login == login && m.Id != memberId);
        return taken
            ? Common.Result.Rejected($"Login „{login}“ už je obsazený, třeba i bývalým členem. Zvol jiný.")
            : Common.Result.Ok();
    }

    public async Task<Common.Result<int>> CreateAsync(Dal.Entities.Member member)
    {
        try
        {
            var login = await CheckLoginAsync(member.Login);
            if (!login.IsSuccess)
                return Common.Result<int>.Fail(login.Error!, login.ErrorKind);

            await DemizonContext.AddAsync(member);
            await DemizonContext.SaveChangesAsync();
            return Common.Result<int>.Ok(member.Id);
        }
        catch (Exception ex)
        {
            // Bez tohohle by rozpracovaná změna zůstala v trackeru a uložila se
            // při příštím — nesouvisejícím — SaveChanges v tomtéž Blazor okruhu,
            // takže vrácené false by nic nezaručovalo.
            DemizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to process Member operation.");
            return Common.Result<int>.Fail("Člena se nepodařilo uložit.");
        }
    }

    public async Task ConnectGoogleCalendarAsync(int memberId, string refreshToken, string calendarId)
    {
        var entity = await DemizonContext.Members.FindAsync(memberId)
            ?? throw new EntityNotFoundException($"Member with id: {memberId} not found.");

        entity.GoogleRefreshToken = refreshToken;
        entity.GoogleCalendarId = calendarId;
        entity.GoogleConnectedAt = DateTime.UtcNow;
        await DemizonContext.SaveChangesWithRecoveryAsync();
    }

    public async Task DisconnectGoogleCalendarAsync(int memberId)
    {
        var entity = await DemizonContext.Members.FindAsync(memberId)
            ?? throw new EntityNotFoundException($"Member with id: {memberId} not found.");

        entity.GoogleRefreshToken = null;
        entity.GoogleCalendarId = null;
        entity.GoogleConnectedAt = null;
        await DemizonContext.SaveChangesWithRecoveryAsync();
    }

    public async Task<Common.Result> SetRolesAsync(int memberId, IReadOnlyCollection<UserRole> roles)
    {
        try
        {
            var member = await DemizonContext.Members
                .Include(m => m.Roles)
                .FirstOrDefaultAsync(m => m.Id == memberId);
            if (member is null)
            {
                return Common.Result.NotFound("Člen nebyl nalezen.");
            }

            var wanted = roles.ToHashSet();
            if (member.HasRole(UserRole.Admin) && !wanted.Contains(UserRole.Admin))
            {
                var anotherAdminExists = await DemizonContext.MemberRoles.AnyAsync(r =>
                    r.Role == UserRole.Admin && r.MemberId != memberId && r.Member.DeletedAt == null);
                if (!anotherAdminExists)
                {
                    return Common.Result.Rejected("Soubor musí mít aspoň jednoho admina.");
                }
            }

            member.Roles.RemoveAll(r => !wanted.Contains(r.Role));
            foreach (var role in wanted.Where(r => !member.HasRole(r)))
            {
                member.Roles.Add(new MemberRole { Role = role });
            }

            await DemizonContext.SaveChangesAsync();
            return Common.Result.Ok();
        }
        catch (Exception ex)
        {
            DemizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to set roles of member {MemberId}.", memberId);
            return Common.Result.Fail("Role se nepodařilo uložit.");
        }
    }

    public async Task<Common.Result> DeleteAsync(int id)
    {
        try
        {
            var entity = await DemizonContext.Members.FindAsync(id);
            if (entity is null)
            {
                return Common.Result.NotFound("Člen nebyl nalezen.");
            }

            // Soft delete – data pro historii docházky zůstanou, global query filter skryje člena
            entity.DeletedAt = DateTime.UtcNow;
            await DemizonContext.SaveChangesAsync();
            return Common.Result.Ok();
        }
        catch (Exception ex)
        {
            // Soft delete je z pohledu EF Modified — zahodí se i hodnota DeletedAt
            // v paměti, aby další čtení z tohoto kontextu člena nevydalo smazaného.
            DemizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to process Member operation.");
            return Common.Result.Fail("Člena se nepodařilo smazat.");
        }
    }
}
