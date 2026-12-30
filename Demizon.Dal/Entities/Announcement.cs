namespace Demizon.Dal.Entities;

/// <summary>Message from an admin or a leader to all members.</summary>
/// <remarks>
/// The author is a foreign key only: a navigation to the soft-deleted <see cref="Member"/> would hide
/// announcements of a former member.
/// </remarks>
public class Announcement
{
    public int Id { get; set; }

    public string Title { get; set; } = null!;

    /// <summary>Plain text.</summary>
    public string Body { get; set; } = null!;

    public bool IsPinned { get; set; }

    public int? CreatedById { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? UpdatedAt { get; set; }

    public virtual List<AnnouncementRead> Reads { get; set; } = [];
}

/// <summary>The member has opened the announcement. No row means unread.</summary>
public class AnnouncementRead
{
    public int Id { get; set; }

    public int AnnouncementId { get; set; }

    public int MemberId { get; set; }

    public DateTime ReadAt { get; set; } = DateTime.UtcNow;
}
