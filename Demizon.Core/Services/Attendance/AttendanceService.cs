using Demizon.Common.Exceptions;
using Demizon.Dal;
using Demizon.Dal.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Demizon.Core.Services.Attendance;

public class AttendanceService(DemizonContext demizonContext, ILogger<AttendanceService> logger) : IAttendanceService
{
    private DemizonContext DemizonContext { get; } = demizonContext;

    public async Task<Dal.Entities.Attendance> GetOneAsync(int id)
    {
        return await DemizonContext.Attendances.FindAsync(id) ??
               throw new EntityNotFoundException($"Attendance with id: {id} not found.");
    }

    public IQueryable<Dal.Entities.Attendance> GetAll()
    {
        return DemizonContext.Attendances.AsQueryable();
    }

    public async Task<Common.Result<int>> CreateOrUpdateAsync(Dal.Entities.Attendance attendance)
    {
        attendance.LastUpdated = DateTime.Now;
        try
        {
            if (attendance.Id != 0)
            {
                var dbEntity = await DemizonContext.Attendances.FindAsync(attendance.Id);
                if (dbEntity is not null)
                {
                    DemizonContext.Entry(dbEntity).CurrentValues.SetValues(attendance);
                    DemizonContext.Entry(dbEntity).State = EntityState.Modified;
                }
                else
                {
                    await DemizonContext.AddAsync(attendance);
                }
            }
            else
            {
                await DemizonContext.AddAsync(attendance);
            }

            await DemizonContext.SaveChangesAsync();
            // Klíč vrací služba sama, takže volající nemusí spoléhat na to, že mu
            // ho EF dopsal do předané entity (na tom stála oprava osiřelých
            // událostí v Google Calendaru).
            return Common.Result<int>.Ok(attendance.Id);
        }
        catch (Exception ex)
        {
            // Na cestě update je trackovaná načtená entita, ne ta předaná — proto
            // se maže celý tracker a ne konkrétní instance. Jinak by se neúspěšný
            // zápis přehrál při příštím nesouvisejícím SaveChanges v tomtéž okruhu.
            DemizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to process Attendance operation.");
            return Common.Result<int>.Fail("Docházku se nepodařilo uložit.");
        }
    }

    public async Task<Common.Result> DeleteAsync(int id)
    {
        try
        {
            var entity = await DemizonContext.Attendances.FindAsync(id);
            if (entity is null)
            {
                return Common.Result.NotFound("Docházka nebyla nalezena.");
            }

            DemizonContext.Attendances.Remove(entity);
            await DemizonContext.SaveChangesAsync();
            return Common.Result.Ok();
        }
        catch (Exception ex)
        {
            // Vrátí tracker do čistého stavu, jinak by se smazání přehrálo
            // při příštím uložení v tomtéž okruhu.
            DemizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to process Attendance operation.");
            return Common.Result.Fail("Docházku se nepodařilo smazat.");
        }
    }

    /// <summary>
    /// Cílený UPDATE přes <c>ExecuteUpdateAsync</c>, tedy mimo change tracker.
    /// To je tady podstatné: volá se právě ve chvíli, kdy uložení selhalo
    /// a tracker se zahodil, takže běžná cesta by neměla o co se opřít.
    /// </summary>
    /// <remarks>
    /// <c>ExecuteUpdate</c> obchází auditní interceptor (viz testing-plan.md).
    /// U <c>GoogleEventId</c> to nevadí — je to technický odkaz do cizího
    /// kalendáře, ne údaj, jehož změnu by někdo dohledával.
    /// </remarks>
    public async Task<Common.Result> ClearGoogleEventIdAsync(int id)
    {
        try
        {
            var affected = await DemizonContext.Attendances
                .Where(a => a.Id == id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(a => a.GoogleEventId, (string?)null));

            return affected == 0
                ? Common.Result.NotFound("Docházka nebyla nalezena.")
                : Common.Result.Ok();
        }
        catch (Exception ex)
        {
            DemizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to clear GoogleEventId for attendance {AttendanceId}.", id);
            return Common.Result.Fail("ID události se nepodařilo z docházky odstranit.");
        }
    }

    public async Task<Common.Result> SetGoogleEventIdAsync(int id, string googleEventId)
    {
        try
        {
            var affected = await DemizonContext.Attendances
                .Where(a => a.Id == id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(a => a.GoogleEventId, googleEventId));

            return affected == 0
                ? Common.Result.NotFound("Docházka nebyla nalezena.")
                : Common.Result.Ok();
        }
        catch (Exception ex)
        {
            DemizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to set GoogleEventId for attendance {AttendanceId}.", id);
            return Common.Result.Fail("ID události se nepodařilo k docházce zapsat.");
        }
    }

    public async Task<List<Dal.Entities.Attendance>> GetMemberAttendancesAsync(int memberId, DateTime dateFrom,
        DateTime dateTo)
    {
        // Bez trackeru: ExecuteUpdate (GoogleEventId) ho obchází, takže by v okruhu Blazoru
        // vrátil starou hodnotu a další uložení by ji zapsalo zpátky.
        return await DemizonContext.Attendances
            .AsNoTracking()
            .Include(x => x.Event)
            .Where(x => x.MemberId == memberId)
            // Attendance.Date se při přesunu akce nemění, u akce proto rozhoduje její začátek.
            .Where(x => x.Event == null
                ? x.Date >= dateFrom && x.Date <= dateTo
                : x.Event.DateFrom >= dateFrom && x.Event.DateFrom <= dateTo)
            .ToListAsync();
    }

    public async Task<List<Dal.Entities.Attendance>> GetMembersAttendancesAsync(List<int> memberIds, DateTime dateFrom,
        DateTime dateTo)
    {
        // Bez trackeru ze stejného důvodu jako GetMemberAttendancesAsync.
        return await DemizonContext.Attendances
            .AsNoTracking()
            .Include(x => x.Event)
            .Where(x => memberIds.Contains(x.MemberId))
            // Období ze stejného důvodu jako GetMemberAttendancesAsync.
            .Where(x => x.Event == null
                ? x.Date >= dateFrom && x.Date <= dateTo
                : x.Event.DateFrom >= dateFrom && x.Event.DateFrom <= dateTo)
            .ToListAsync();
    }
}
