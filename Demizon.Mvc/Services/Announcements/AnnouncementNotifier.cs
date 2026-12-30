using Demizon.Core.Services.Announcement;
using Demizon.Dal;
using Demizon.Dal.Extensions;
using Demizon.Mvc.Services.Notification;
using Microsoft.EntityFrameworkCore;

namespace Demizon.Mvc.Services.Announcements;

/// <summary>
/// Sends the push about a stored announcement in the background. A restart of the application drops the rest,
/// which is an accepted limit.
/// </summary>
public sealed class AnnouncementNotifier(IServiceScopeFactory scopes, ILogger<AnnouncementNotifier> logger)
{
    /// <summary>The last started send, never faulted. Awaited by tests only.</summary>
    internal Task LastSend { get; private set; } = Task.CompletedTask;

    public void Start(int announcementId)
    {
        // Without the flow the background work does not see the HttpContext of the request that started it.
        using (ExecutionContext.SuppressFlow())
            LastSend = Task.Run(() => SendAsync(announcementId));
    }

    private async Task SendAsync(int announcementId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DemizonContext>();
            var sender = scope.ServiceProvider.GetRequiredService<AttendanceReminderService>();

            var announcement = await db.Announcements
                .Where(a => a.Id == announcementId)
                .Select(a => new
                {
                    a.Title,
                    Preview = a.Body.Substring(0, AnnouncementService.PreviewLength),
                    a.CreatedById,
                })
                .FirstOrDefaultAsync();
            if (announcement is null)
                return;

            var recipients = await db.Members
                .Where(m => m.Id != announcement.CreatedById && !m.IsExternal)
                .Select(m => m.Id)
                .ToListAsync();
            var data = new Dictionary<string, string> { ["announcementId"] = announcementId.ToString() };

            foreach (var memberId in recipients)
            {
                try
                {
                    await sender.SendToMemberAsync(memberId, announcement.Title, announcement.Preview, data,
                        url: $"/Admin/Announcements/{announcementId}");
                }
                catch (Exception ex)
                {
                    db.DiscardPendingChanges();
                    logger.LogError(ex, "Push about announcement {AnnouncementId} to member {MemberId} failed.",
                        announcementId, memberId);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Push about announcement {AnnouncementId} failed.", announcementId);
        }
    }
}
