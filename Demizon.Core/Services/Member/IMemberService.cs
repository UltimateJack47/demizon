namespace Demizon.Core.Services.Member;

public interface IMemberService
{
    Task<Dal.Entities.Member> GetOneAsync(int id);
    Dal.Entities.Member? GetOneByLogin(string? login);
    IQueryable<Dal.Entities.Member> GetAll();
    Task UpdateAsync(int id, Dal.Entities.Member updatedMember);
    /// <summary>Changes the password of a member who has just proved the current one.</summary>
    /// <param name="verifiedHash">
    /// The stored hash the current password was verified against. When another change has replaced it in the
    /// meantime, the result is <c>Rejected</c>, so only one of two concurrent changes succeeds.
    /// </param>
    Task<Common.Result> ChangePasswordAsync(int id, string verifiedHash, string newHash);
    /// <summary>Uloží novou entitu. <c>Value</c> je vygenerovaný klíč.</summary>
    Task<Common.Result<int>> CreateAsync(Dal.Entities.Member member);
    Task<Common.Result> DeleteAsync(int id);
    /// <summary>
    /// Nastaví členovi přesně tyto role. Odebrat roli <c>Admin</c> poslednímu adminovi je
    /// <c>Rejected</c> — jinak by aplikaci nemohl nikdo spravovat.
    /// </summary>
    Task<Common.Result> SetRolesAsync(int memberId, IReadOnlyCollection<Dal.Entities.UserRole> roles);
    Task ConnectGoogleCalendarAsync(int memberId, string refreshToken, string calendarId);
    Task DisconnectGoogleCalendarAsync(int memberId);
}
