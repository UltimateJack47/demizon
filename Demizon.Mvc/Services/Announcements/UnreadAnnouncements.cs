using Demizon.Common;
using Demizon.Core.Services.Announcement;

namespace Demizon.Mvc.Services.Announcements;

/// <summary>
/// Number of unread announcements, shared by the menu and the pages of one circuit. Works in its own scope:
/// the menu and the page run at the same time and the context of the circuit takes one operation at a time.
/// </summary>
public sealed class UnreadAnnouncements(IServiceScopeFactory scopes, ILogger<UnreadAnnouncements> logger)
{
    private int _lastRefresh;

    /// <summary><c>null</c> = not loaded, or the last attempt failed.</summary>
    public int? Count { get; private set; }

    public event Action? Changed;

    /// <summary>Never throws, the menu has to work without the number.</summary>
    public async Task RefreshAsync(int memberId)
    {
        var refresh = ++_lastRefresh;
        int? count = null;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            count = await scope.ServiceProvider.GetRequiredService<AnnouncementService>().CountUnreadAsync(memberId);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unread announcements were not counted.");
        }

        // The menu starts counting before the page marks an announcement as read and may finish after it.
        if (refresh != _lastRefresh)
            return;

        Count = count;
        Changed?.Invoke();
    }

    public Task<Result> MarkReadAsync(int id, int memberId) =>
        MarkAsync(memberId, announcements => announcements.MarkReadAsync(id, memberId));

    public Task<Result> MarkAllReadAsync(int memberId) =>
        MarkAsync(memberId, announcements => announcements.MarkAllReadAsync(memberId));

    private async Task<Result> MarkAsync(int memberId, Func<AnnouncementService, Task<Result>> mark)
    {
        Result marked;
        await using (var scope = scopes.CreateAsyncScope())
            marked = await mark(scope.ServiceProvider.GetRequiredService<AnnouncementService>());

        await RefreshAsync(memberId);
        return marked;
    }
}
