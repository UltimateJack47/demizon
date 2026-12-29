using System.Globalization;
using Demizon.Common;
using Demizon.Dal;
using Demizon.Dal.Entities;
using Demizon.Dal.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Demizon.Core.Services.Announcement;

public sealed record AnnouncementInput(string Title, string Body, bool IsPinned);

/// <param name="AuthorName"><c>null</c> = the author is no longer a member.</param>
/// <param name="IsRead">For the member the list was loaded for.</param>
public sealed record AnnouncementListItem(
    int Id, string Title, string Preview, bool IsPinned, string? AuthorName,
    DateTime CreatedAt, DateTime? UpdatedAt, bool IsRead);

/// <inheritdoc cref="AnnouncementListItem"/>
public sealed record AnnouncementDetail(
    int Id, string Title, string Body, bool IsPinned, string? AuthorName,
    DateTime CreatedAt, DateTime? UpdatedAt, bool IsRead);

/// <param name="Unread">Sorted by surname.</param>
public sealed record AnnouncementReaders(int ReadCount, IReadOnlyList<AnnouncementMember> Unread);

public sealed record AnnouncementMember(int MemberId, string FullName);

/// <summary>
/// Announcements and who has read them, shared by the web and the API. Reads never track, all times are UTC.
/// Create through <c>AnnouncementWorkflow</c>, which also sends the notification.
/// </summary>
public class AnnouncementService(DemizonContext db, ILogger<AnnouncementService> logger)
{
    public const int PreviewLength = 200;

    private const string NotFoundText = "Oznámení nebylo nalezeno.";

    // Explicitly Czech: requests from the phone run in en-US, which sorts "Č" and "Ch" elsewhere.
    private static readonly StringComparer CzechOrder =
        StringComparer.Create(CultureInfo.GetCultureInfo("cs-CZ"), ignoreCase: true);

    /// <summary>Pinned first, then from the newest.</summary>
    public async Task<List<AnnouncementListItem>> GetListAsync(int memberId, CancellationToken ct = default)
    {
        var items = await db.Announcements
            .OrderByDescending(a => a.IsPinned)
            .ThenByDescending(a => a.CreatedAt)
            .ThenByDescending(a => a.Id)
            .Select(a => new AnnouncementListItem(
                a.Id, a.Title, a.Body.Substring(0, PreviewLength), a.IsPinned,
                db.Members.Where(m => m.Id == a.CreatedById).Select(m => m.Name + " " + m.Surname).FirstOrDefault(),
                a.CreatedAt, a.UpdatedAt, a.Reads.Any(r => r.MemberId == memberId)))
            .ToListAsync(ct);
        return items.Select(a => a with { CreatedAt = Utc(a.CreatedAt), UpdatedAt = Utc(a.UpdatedAt) }).ToList();
    }

    public Task<int> CountUnreadAsync(int memberId, CancellationToken ct = default) =>
        db.Announcements.CountAsync(a => !a.Reads.Any(r => r.MemberId == memberId), ct);

    /// <summary>Does not mark the announcement as read.</summary>
    /// <returns><c>null</c> = the announcement does not exist.</returns>
    public async Task<AnnouncementDetail?> GetAsync(int id, int memberId, CancellationToken ct = default)
    {
        var item = await db.Announcements
            .Where(a => a.Id == id)
            .Select(a => new AnnouncementDetail(
                a.Id, a.Title, a.Body, a.IsPinned,
                db.Members.Where(m => m.Id == a.CreatedById).Select(m => m.Name + " " + m.Surname).FirstOrDefault(),
                a.CreatedAt, a.UpdatedAt, a.Reads.Any(r => r.MemberId == memberId)))
            .FirstOrDefaultAsync(ct);
        return item is null ? null : item with { CreatedAt = Utc(item.CreatedAt), UpdatedAt = Utc(item.UpdatedAt) };
    }

    /// <summary>Current members without externals, including those hidden in attendance.</summary>
    /// <returns><c>null</c> = the announcement does not exist.</returns>
    public async Task<AnnouncementReaders?> GetReadersAsync(int id, CancellationToken ct = default)
    {
        if (!await db.Announcements.AnyAsync(a => a.Id == id, ct))
            return null;

        var members = await db.Members
            .Where(m => !m.IsExternal)
            .Select(m => new
            {
                m.Id, m.Name, m.Surname,
                IsRead = db.AnnouncementReads.Any(r => r.AnnouncementId == id && r.MemberId == m.Id),
            })
            .ToListAsync(ct);

        return new AnnouncementReaders(
            members.Count(m => m.IsRead),
            members.Where(m => !m.IsRead)
                .OrderBy(m => m.Surname, CzechOrder)
                .ThenBy(m => m.Name, CzechOrder)
                .Select(m => new AnnouncementMember(m.Id, $"{m.Name} {m.Surname}"))
                .ToList());
    }

    /// <summary>The author has the new announcement read right away.</summary>
    public async Task<Result<int>> CreateAsync(AnnouncementInput input, int authorId, CancellationToken ct = default)
    {
        if (Validate(input) is { } error)
            return Result<int>.Rejected(error);

        var read = new AnnouncementRead { MemberId = authorId };
        var announcement = new Dal.Entities.Announcement
        {
            Title = input.Title.Trim(),
            Body = input.Body.Trim(),
            IsPinned = input.IsPinned,
            CreatedById = authorId,
            Reads = [read],
        };
        try
        {
            db.Announcements.Add(announcement);
            await db.SaveChangesAsync(ct);
            return Result<int>.Ok(announcement.Id);
        }
        catch (Exception ex)
        {
            db.DiscardPendingChanges();
            logger.LogError(ex, "Failed to create an announcement.");
            return Result<int>.Fail("Oznámení se nepodařilo uložit.");
        }
        finally
        {
            Detach(read);
            Detach(announcement);
        }
    }

    /// <summary>
    /// Keeps the reads. <see cref="AnnouncementDetail.UpdatedAt"/> changes only with the text: pinning is not an edit
    /// the members should look for.
    /// </summary>
    public async Task<Result> UpdateAsync(int id, AnnouncementInput input, CancellationToken ct = default)
    {
        if (Validate(input) is { } error)
            return Result.Rejected(error);

        Dal.Entities.Announcement? announcement = null;
        try
        {
            announcement = await db.Announcements.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (announcement is null)
                return Result.NotFound(NotFoundText);

            var (title, body) = (input.Title.Trim(), input.Body.Trim());
            if (announcement.Title != title || announcement.Body != body)
                announcement.UpdatedAt = DateTime.UtcNow;
            announcement.Title = title;
            announcement.Body = body;
            announcement.IsPinned = input.IsPinned;
            await db.SaveChangesAsync(ct);
            return Result.Ok();
        }
        catch (Exception ex)
        {
            db.DiscardPendingChanges();
            logger.LogError(ex, "Failed to update announcement {AnnouncementId}.", id);
            return Result.Fail("Oznámení se nepodařilo uložit.");
        }
        finally
        {
            Detach(announcement);
        }
    }

    /// <summary>Permanent, including the reads.</summary>
    public async Task<Result> DeleteAsync(int id, CancellationToken ct = default)
    {
        Dal.Entities.Announcement? announcement = null;
        try
        {
            announcement = await db.Announcements.FirstOrDefaultAsync(a => a.Id == id, ct);
            if (announcement is null)
                return Result.NotFound(NotFoundText);

            db.Announcements.Remove(announcement);
            await db.SaveChangesAsync(ct);
            return Result.Ok();
        }
        catch (Exception ex)
        {
            db.DiscardPendingChanges();
            logger.LogError(ex, "Failed to delete announcement {AnnouncementId}.", id);
            return Result.Fail("Oznámení se nepodařilo smazat.");
        }
        finally
        {
            Detach(announcement);
        }
    }

    /// <summary>Repeating it is fine, the first <see cref="AnnouncementRead.ReadAt"/> stays.</summary>
    public async Task<Result> MarkReadAsync(int id, int memberId, CancellationToken ct = default)
    {
        try
        {
            if (!await db.Announcements.AnyAsync(a => a.Id == id, ct))
                return Result.NotFound(NotFoundText);

            // One statement instead of a tracked insert: the same announcement opened on two devices at once
            // would break the unique index.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO AnnouncementReads (AnnouncementId, MemberId, ReadAt)
                SELECT Id, {memberId}, {DateTime.UtcNow} FROM Announcements WHERE Id = {id}
                ON CONFLICT (AnnouncementId, MemberId) DO NOTHING
                """, ct);
            return Result.Ok();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to mark announcement {AnnouncementId} as read.", id);
            return Result.Fail("Oznámení se nepodařilo označit jako přečtené.");
        }
    }

    /// <inheritdoc cref="MarkReadAsync"/>
    public async Task<Result> MarkAllReadAsync(int memberId, CancellationToken ct = default)
    {
        try
        {
            // WHERE true: without it SQLite reads ON CONFLICT as a join condition.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO AnnouncementReads (AnnouncementId, MemberId, ReadAt)
                SELECT Id, {memberId}, {DateTime.UtcNow} FROM Announcements WHERE true
                ON CONFLICT (AnnouncementId, MemberId) DO NOTHING
                """, ct);
            return Result.Ok();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to mark all announcements as read.");
            return Result.Fail("Oznámení se nepodařilo označit jako přečtená.");
        }
    }

    private static string? Validate(AnnouncementInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Title))
            return "Nadpis je povinný.";
        if (input.Title.Trim().Length > DemizonContext.AnnouncementTitleMaxLength)
            return $"Nadpis může mít nejvýš {DemizonContext.AnnouncementTitleMaxLength} znaků.";
        if (string.IsNullOrWhiteSpace(input.Body))
            return "Text je povinný.";
        if (input.Body.Trim().Length > DemizonContext.AnnouncementBodyMaxLength)
            return $"Text může mít nejvýš {DemizonContext.AnnouncementBodyMaxLength} znaků.";
        return null;
    }

    /// <summary>
    /// On the web the context lives as long as the circuit. A row left in it would keep values that somebody else
    /// has changed since, and the next edit would compare against them.
    /// </summary>
    private void Detach(object? entity)
    {
        if (entity is not null)
            db.Entry(entity).State = EntityState.Detached;
    }

    // SQLite does not keep DateTimeKind.
    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime? Utc(DateTime? value) => value is { } v ? Utc(v) : null;
}
