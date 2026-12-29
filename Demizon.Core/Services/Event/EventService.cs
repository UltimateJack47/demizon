using Demizon.Common.Exceptions;
using Demizon.Dal;
using Demizon.Dal.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Demizon.Core.Services.Event;

public class EventService(DemizonContext demizonContext, ILogger<EventService> logger) : IEventService
{
    private DemizonContext DemizonContext { get; } = demizonContext;

    public async Task<Dal.Entities.Event> GetOneAsync(int id)
    {
        return await DemizonContext.Events.FindAsync(id) ?? throw new EntityNotFoundException($"Event with id: {id} not found.");
    }

    public IQueryable<Dal.Entities.Event> GetAll()
    {
        return DemizonContext.Events.AsQueryable();
    }

    public async Task UpdateAsync(int id, Dal.Entities.Event updatedEvent)
    {
        var entity = await DemizonContext.Events.FindAsync(id);
        if (entity is null)
        {
            throw new EntityNotFoundException($"Event with id: {id} not found.");
        }
        ClearEmptyInstructions(updatedEvent);
        DemizonContext.Entry(entity).CurrentValues.SetValues(updatedEvent);
        DemizonContext.Entry(entity).State = EntityState.Modified;

        // Formulář čas založení nenese, přišel by jako „teď“ a připomínka v den milníku by se přeskočila.
        DemizonContext.Entry(entity).Property(e => e.CreatedAt).IsModified = false;

        await DemizonContext.SaveChangesWithRecoveryAsync();
    }

    public async Task<Common.Result<int>> CreateAsync(Dal.Entities.Event newEvent)
    {
        try
        {
            ClearEmptyInstructions(newEvent);
            await DemizonContext.AddAsync(newEvent);
            await DemizonContext.SaveChangesAsync();
            return Common.Result<int>.Ok(newEvent.Id);
        }
        catch (Exception ex)
        {
            // Bez tohohle by rozpracovaná změna zůstala v trackeru a uložila se
            // při příštím — nesouvisejícím — SaveChanges v tomtéž Blazor okruhu,
            // takže vrácené false by nic nezaručovalo.
            DemizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to process Event operation.");
            return Common.Result<int>.Fail("Akci se nepodařilo uložit.");
        }
    }

    public async Task<Common.Result> DeleteAsync(int id)
    {
        try
        {
            var entity = await DemizonContext.Events.FindAsync(id);
            if (entity is null)
            {
                // Dřív se tady výjimka pouštěla dál, takže EventService.DeleteAsync
                // se chovala jinak než ostatní služby (viz testing-plan.md).
                // S Result je nenalezení prostý neúspěch s textem.
                return Common.Result.NotFound($"Akce s id {id} nebyla nalezena.");
            }

            DemizonContext.Events.Remove(entity);
            await DemizonContext.SaveChangesAsync();
            return Common.Result.Ok();
        }
        catch (Exception ex)
        {
            // Vrátí tracker do čistého stavu, jinak by se smazání přehrálo
            // při příštím uložení v tomtéž okruhu.
            DemizonContext.DiscardPendingChanges();
            logger.LogError(ex, "Failed to delete Event {EventId}.", id);
            return Common.Result.Fail("Akci se nepodařilo smazat.");
        }
    }

    public async Task SetCancelledAsync(int id, bool isCancelled)
    {
        var entity = await DemizonContext.Events.FindAsync(id)
            ?? throw new EntityNotFoundException($"Event with id: {id} not found.");
        var stored = await DemizonContext.Events
            .Where(e => e.Id == id)
            .Select(e => (bool?)e.IsCancelled)
            .SingleOrDefaultAsync()
            ?? throw new EntityNotFoundException($"Event with id: {id} not found.");

        // Kontext žije v Blazoru celý okruh. Změnu odjinud by sledovaná entita neviděla a nic by se neuložilo.
        var property = DemizonContext.Entry(entity).Property(e => e.IsCancelled);
        property.OriginalValue = stored;
        property.CurrentValue = isCancelled;
        await DemizonContext.SaveChangesWithRecoveryAsync();
    }

    private static void ClearEmptyInstructions(Dal.Entities.Event ev)
    {
        if (string.IsNullOrWhiteSpace(ev.MeetingPlace)) ev.MeetingPlace = null;
        if (string.IsNullOrWhiteSpace(ev.CostumeNote)) ev.CostumeNote = null;
    }
}
