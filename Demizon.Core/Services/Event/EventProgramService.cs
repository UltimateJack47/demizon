using System.Security.Cryptography;
using System.Text.Json;
using Demizon.Common;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Dal.Extensions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Demizon.Core.Services.Event;

/// <param name="Title">U tance se při ukládání nepoužije, název se bere z katalogu.</param>
public sealed record EventProgramEntry(
    EventProgramItemKind Kind, int? DanceId, string Title, string? Note, int? Minutes);

/// <param name="Version">Otisk uložených řádků, posílá se zpátky při ukládání.</param>
/// <param name="TotalMinutes">Součet bez nadpisů a bez položek, které minuty nemají.</param>
/// <param name="ItemsWithoutMinutes">Kolik položek kromě nadpisů minuty nemá.</param>
public sealed record EventProgram(
    string Version, int TotalMinutes, int ItemsWithoutMinutes, IReadOnlyList<EventProgramEntry> Items);

/// <summary>Akce, ze které jde program zkopírovat.</summary>
public sealed record EventWithProgram(int Id, string Name, DateTime DateFrom);

/// <summary>Program vystoupení. Společné pro web i API.</summary>
public class EventProgramService(DemizonContext db, ILogger<EventProgramService> logger)
{
    public const int MaxItems = 200;
    public const int MaxMinutes = 600;

    private const int SqliteBusy = 5;

    /// <returns><c>null</c> = akce neexistuje. Akce bez programu má prázdný seznam.</returns>
    public async Task<EventProgram?> GetAsync(int eventId, CancellationToken ct = default) =>
        await db.Events.AnyAsync(e => e.Id == eventId, ct) ? await LoadAsync(eventId, ct) : null;

    /// <summary>Ostatní akce s neprázdným programem od nejnovější.</summary>
    public Task<List<EventWithProgram>> GetOtherEventsWithProgramAsync(int eventId, CancellationToken ct = default) =>
        db.Events
            .Where(e => e.Id != eventId && db.EventProgramItems.Any(i => i.EventId == e.Id))
            .OrderByDescending(e => e.DateFrom)
            .ThenByDescending(e => e.Id)
            .Select(e => new EventWithProgram(e.Id, e.Name, e.DateFrom))
            .ToListAsync(ct);

    /// <summary>
    /// Nahradí celý program. Když <paramref name="version"/> neodpovídá uloženému stavu, nic nezmění
    /// a vrátí <see cref="ResultErrorKind.Conflict"/>.
    /// </summary>
    public async Task<Result<EventProgram>> SaveAsync(
        int eventId, string version, IReadOnlyList<EventProgramEntry> items, CancellationToken ct = default)
    {
        if (Validate(items) is { } error)
            return Result<EventProgram>.Rejected(error);

        try
        {
            // SQLite ji otevírá přes BEGIN IMMEDIATE, takže se verze čte už pod zápisovým zámkem.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            if (!await db.Events.AnyAsync(e => e.Id == eventId, ct))
                return Result<EventProgram>.NotFound("Akce nebyla nalezena.");
            if ((await LoadAsync(eventId, ct)).Version != version)
                return Result<EventProgram>.Conflict("Program mezitím změnil někdo jiný. Načti ho znovu.");

            var danceIds = items.Where(i => i.Kind == EventProgramItemKind.Dance).Select(i => i.DanceId).ToList();
            var danceNames = await db.Dances
                .Where(d => danceIds.Contains(d.Id))
                .Select(d => new { d.Id, d.Name })
                .ToDictionaryAsync(d => d.Id, d => d.Name, ct);

            var rows = new List<EventProgramItem>(items.Count);
            foreach (var item in items)
            {
                var isDance = item.Kind == EventProgramItemKind.Dance;
                var title = item.Title;
                if (isDance)
                {
                    if (item.DanceId is not { } danceId || !danceNames.TryGetValue(danceId, out var danceName))
                        return Result<EventProgram>.Rejected($"Položka {rows.Count + 1}: tanec v katalogu není.");
                    title = TitleFromDance(danceName);
                }

                rows.Add(new EventProgramItem
                {
                    EventId = eventId,
                    Position = rows.Count,
                    Kind = item.Kind,
                    DanceId = isDance ? item.DanceId : null,
                    Title = title.Trim(),
                    Note = string.IsNullOrWhiteSpace(item.Note) ? null : item.Note.Trim(),
                    Minutes = item.Minutes,
                });
            }

            await db.EventProgramItems.Where(i => i.EventId == eventId).ExecuteDeleteAsync(ct);
            db.EventProgramItems.AddRange(rows);
            await db.SaveChangesAsync(ct);

            // Kontext na webu žije celý okruh. Řádky nahrazené odjinud by pak shodily smazání akce nebo tance.
            foreach (var row in rows)
                db.Entry(row).State = EntityState.Detached;

            var saved = await LoadAsync(eventId, ct);
            await transaction.CommitAsync(ct);
            return Result<EventProgram>.Ok(saved);
        }
        catch (Exception ex) when (ex.GetBaseException() is SqliteException { SqliteErrorCode: SqliteBusy })
        {
            db.DiscardPendingChanges();
            logger.LogWarning(ex, "Program of event {EventId} was not saved, the database is busy.", eventId);
            return Result<EventProgram>.Rejected("Program se neuložil, databáze je právě zaneprázdněná. Zkus to za chvíli znovu.");
        }
        catch (Exception ex)
        {
            db.DiscardPendingChanges();
            logger.LogError(ex, "Failed to save program of event {EventId}.", eventId);
            return Result<EventProgram>.Fail("Program se nepodařilo uložit.");
        }
    }

    /// <summary>Název tance nemá v katalogu omezenou délku, titulek položky ano.</summary>
    internal static string TitleFromDance(string danceName) =>
        danceName.Length > DemizonContext.EventProgramTitleMaxLength
            ? danceName[..DemizonContext.EventProgramTitleMaxLength]
            : danceName;

    private static string? Validate(IReadOnlyList<EventProgramEntry> items)
    {
        if (items.Count > MaxItems)
            return $"Program může mít nejvýš {MaxItems} položek.";

        for (var i = 0; i < items.Count; i++)
        {
            if (ValidateItem(items[i]) is { } error)
                return $"Položka {i + 1}: {error}";
        }

        return null;
    }

    private static string? ValidateItem(EventProgramEntry item)
    {
        if (item.Kind != EventProgramItemKind.Dance)
        {
            if (string.IsNullOrWhiteSpace(item.Title))
                return "chybí název.";
            if (item.Title.Trim().Length > DemizonContext.EventProgramTitleMaxLength)
                return $"název může mít nejvýš {DemizonContext.EventProgramTitleMaxLength} znaků.";
        }

        if (item.Note?.Trim().Length > DemizonContext.EventProgramNoteMaxLength)
            return $"poznámka může mít nejvýš {DemizonContext.EventProgramNoteMaxLength} znaků.";
        if (item.Kind == EventProgramItemKind.Heading && item.Minutes is not null)
            return "nadpis nemá minuty.";
        if (item.Minutes is < 1 or > MaxMinutes)
            return $"minuty musí být od 1 do {MaxMinutes}.";
        return null;
    }

    private async Task<EventProgram> LoadAsync(int eventId, CancellationToken ct)
    {
        var rows = await db.EventProgramItems
            .AsNoTracking()
            .Where(i => i.EventId == eventId)
            .OrderBy(i => i.Position)
            .Select(i => new { Item = i, DanceName = i.Dance == null ? null : i.Dance.Name })
            .ToListAsync(ct);

        // Aktuální název tance do otisku nepatří, přejmenování v katalogu program nemění.
        var stored = rows.Select(r => new
        {
            r.Item.Id, r.Item.Position, r.Item.Kind, r.Item.DanceId, r.Item.Title, r.Item.Note, r.Item.Minutes,
        });
        var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(stored)));

        var timed = rows.Where(r => r.Item.Kind != EventProgramItemKind.Heading).ToList();
        return new EventProgram(
            version,
            timed.Sum(r => r.Item.Minutes ?? 0),
            timed.Count(r => r.Item.Minutes is null),
            rows.Select(r => new EventProgramEntry(
                r.Item.Kind, r.Item.DanceId, r.DanceName ?? r.Item.Title, r.Item.Note, r.Item.Minutes)).ToList());
    }
}
