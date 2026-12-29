using Demizon.Contracts.Announcements;
using Demizon.Core.Services.Announcement;

namespace Demizon.Mvc.Mapping;

public static class AnnouncementContractMapping
{
    public static AnnouncementListItemDto ToDto(this AnnouncementListItem a) =>
        new(a.Id, a.Title, a.Preview, a.IsPinned, a.AuthorName, a.CreatedAt, a.UpdatedAt, a.IsRead);

    public static AnnouncementDto ToDto(this AnnouncementDetail a) =>
        new(a.Id, a.Title, a.Body, a.IsPinned, a.AuthorName, a.CreatedAt, a.UpdatedAt, a.IsRead);

    public static AnnouncementReadersDto ToDto(this AnnouncementReaders r) =>
        new(r.ReadCount, r.Unread.Select(m => new AnnouncementMemberDto(m.MemberId, m.FullName)).ToList());
}
