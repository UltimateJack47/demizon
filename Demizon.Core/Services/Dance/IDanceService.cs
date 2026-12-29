namespace Demizon.Core.Services.Dance;

public interface IDanceService
{
    Task<Dal.Entities.Dance> GetOneAsync(int id);
    IQueryable<Dal.Entities.Dance> GetAll();
    /// <summary>Uloží údaje tance kromě not, ty mění jen <see cref="UpdateNotationAsync"/>.</summary>
    Task UpdateAsync(int id, Dal.Entities.Dance updatedDance);
    /// <summary>Uloží jen noty (ABC notace), ostatní údaje tance nechá. Prázdný text noty smaže.</summary>
    Task<Common.Result> UpdateNotationAsync(int id, string? notation);
    /// <summary>Uloží novou entitu. <c>Value</c> je vygenerovaný klíč.</summary>
    Task<Common.Result<int>> CreateAsync(Dal.Entities.Dance dance);
    Task<Common.Result> DeleteAsync(int id);
}
