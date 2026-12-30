using Demizon.Common;
using Demizon.Core.Services.Announcement;

namespace Demizon.Mvc.Services.Announcements;

/// <summary>Creating an announcement with its notification. Used by the API and by Blazor.</summary>
public sealed class AnnouncementWorkflow(AnnouncementService announcements, AnnouncementNotifier notifier)
{
    /// <summary>Returns as soon as the announcement is stored, <paramref name="notify"/> sends in the background.</summary>
    /// <remarks>
    /// No cancellation token: a client that disconnects during the write could leave an announcement
    /// nobody was notified about.
    /// </remarks>
    public async Task<Result<int>> CreateAsync(AnnouncementInput input, int authorId, bool notify)
    {
        var created = await announcements.CreateAsync(input, authorId);
        if (created.IsSuccess && notify)
            notifier.Start(created.Value);
        return created;
    }
}
