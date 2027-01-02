using Demizon.Dal;
using Demizon.Dal.Entities;
using Microsoft.EntityFrameworkCore;

namespace Demizon.Core.Services.Activity;

/// <param name="FromUtc">Inclusive.</param>
/// <param name="ToUtc">Exclusive.</param>
/// <param name="Code">Code of an error or of a session, letter case does not matter.</param>
public sealed record ActivityFilter(
    int? MemberId = null, DateTime? FromUtc = null, DateTime? ToUtc = null, bool ErrorsOnly = false, string? Code = null);

public sealed record ActivityMember(int Id, string FullName);

/// <summary>Reads the activity journal. It is written only by <c>ActivityWriter</c> in the web host.</summary>
public class ActivityLogService(DemizonContext db)
{
    public async Task<(List<ActivityEntry> Items, int Total)> GetPageAsync(
        ActivityFilter filter, int page, int pageSize, CancellationToken ct = default)
    {
        var query = db.ActivityEntries.AsNoTracking();
        if (filter.MemberId is { } memberId)
            query = query.Where(a => a.MemberId == memberId);
        if (filter.FromUtc is { } from)
            query = query.Where(a => a.At >= from);
        if (filter.ToUtc is { } to)
            query = query.Where(a => a.At < to);
        if (filter.ErrorsOnly)
            query = query.Where(a => a.Kind == ActivityKind.Error);
        if (!string.IsNullOrWhiteSpace(filter.Code))
        {
            var code = filter.Code.Trim().ToUpperInvariant();
            query = query.Where(a => a.ErrorCode == code || a.Session == code);
        }

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(a => a.At).ThenByDescending(a => a.Id)
            .Skip(page * pageSize).Take(pageSize)
            .ToListAsync(ct);
        return (items, total);
    }

    /// <summary>Former members included, their entries stay in the journal.</summary>
    public Task<List<ActivityMember>> GetMembersAsync(CancellationToken ct = default) =>
        db.Members.IgnoreQueryFilters()
            .OrderBy(m => m.Surname).ThenBy(m => m.Name)
            .Select(m => new ActivityMember(m.Id, m.Name + " " + m.Surname))
            .ToListAsync(ct);
}
