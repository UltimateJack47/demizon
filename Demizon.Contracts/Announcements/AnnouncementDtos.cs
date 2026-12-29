namespace Demizon.Contracts.Announcements;

/// <param name="Preview">First 200 characters of the text.</param>
/// <param name="AuthorName"><c>null</c> when the author is no longer a member.</param>
/// <param name="CreatedAt">UTC, like all times here.</param>
/// <param name="UpdatedAt">Last change of the title or the text; pinning does not count.</param>
/// <param name="IsRead">For the signed-in member.</param>
public sealed record AnnouncementListItemDto(
    int Id, string Title, string Preview, bool IsPinned, string? AuthorName,
    DateTime CreatedAt, DateTime? UpdatedAt, bool IsRead);

/// <param name="Body">Plain text.</param>
/// <inheritdoc cref="AnnouncementListItemDto"/>
public sealed record AnnouncementDto(
    int Id, string Title, string Body, bool IsPinned, string? AuthorName,
    DateTime CreatedAt, DateTime? UpdatedAt, bool IsRead);

public sealed record UnreadAnnouncementsDto(int Count);

/// <summary>Current members without externals.</summary>
/// <param name="Unread">Sorted by surname.</param>
public sealed record AnnouncementReadersDto(int ReadCount, List<AnnouncementMemberDto> Unread);

public sealed record AnnouncementMemberDto(int MemberId, string FullName);
