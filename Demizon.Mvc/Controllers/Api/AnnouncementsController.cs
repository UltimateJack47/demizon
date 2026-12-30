using Demizon.Contracts.Announcements;
using Demizon.Core.Services.Announcement;
using Demizon.Mvc.Extensions;
using Demizon.Mvc.Mapping;
using Demizon.Mvc.Services.Announcements;
using Demizon.Mvc.Services.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Demizon.Mvc.Controllers.Api;

/// <summary>Announcements. Every signed-in member reads them, an admin and a leader write them.</summary>
[ApiController]
[Route("api/announcements")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
public class AnnouncementsController(
    AnnouncementService announcements,
    AnnouncementWorkflow workflow) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<AnnouncementListItemDto>>> GetList(CancellationToken ct) =>
        Ok((await announcements.GetListAsync(User.GetMemberId(), ct)).Select(a => a.ToDto()).ToList());

    [HttpGet("unread-count")]
    public async Task<ActionResult<UnreadAnnouncementsDto>> GetUnreadCount(CancellationToken ct) =>
        Ok(new UnreadAnnouncementsDto(await announcements.CountUnreadAsync(User.GetMemberId(), ct)));

    [HttpGet("{id:int}")]
    public async Task<ActionResult<AnnouncementDto>> Get(int id, CancellationToken ct)
    {
        var announcement = await announcements.GetAsync(id, User.GetMemberId(), ct);
        return announcement is null ? NotFound() : Ok(announcement.ToDto());
    }

    [HttpPost("{id:int}/read")]
    public async Task<IActionResult> MarkRead(int id, CancellationToken ct)
    {
        var marked = await announcements.MarkReadAsync(id, User.GetMemberId(), ct);
        return marked.IsSuccess ? NoContent() : marked.ToErrorResponse();
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead(CancellationToken ct)
    {
        var marked = await announcements.MarkAllReadAsync(User.GetMemberId(), ct);
        return marked.IsSuccess ? NoContent() : marked.ToErrorResponse();
    }

    /// <summary>Does not wait for the notification to be sent.</summary>
    [HttpPost]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.AnnouncementManagers)]
    public async Task<ActionResult<AnnouncementDto>> Create([FromBody] CreateAnnouncementRequest request)
    {
        var memberId = User.GetMemberId();
        var created = await workflow.CreateAsync(
            new AnnouncementInput(request.Title, request.Body, request.IsPinned), memberId, request.Notify);
        if (!created.IsSuccess)
            return created.ToErrorResponse();

        var announcement = await announcements.GetAsync(created.Value, memberId);
        return CreatedAtAction(nameof(Get), new { id = created.Value }, announcement?.ToDto());
    }

    [HttpPut("{id:int}")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.AnnouncementManagers)]
    public async Task<ActionResult<AnnouncementDto>> Update(
        int id, [FromBody] UpdateAnnouncementRequest request, CancellationToken ct)
    {
        var updated = await announcements.UpdateAsync(
            id, new AnnouncementInput(request.Title, request.Body, request.IsPinned), ct);
        return updated.IsSuccess ? await Get(id, ct) : updated.ToErrorResponse();
    }

    [HttpDelete("{id:int}")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.AnnouncementManagers)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var deleted = await announcements.DeleteAsync(id, ct);
        return deleted.IsSuccess ? NoContent() : deleted.ToErrorResponse();
    }

    [HttpGet("{id:int}/readers")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.AnnouncementManagers)]
    public async Task<ActionResult<AnnouncementReadersDto>> GetReaders(int id, CancellationToken ct)
    {
        var readers = await announcements.GetReadersAsync(id, ct);
        return readers is null ? NotFound() : Ok(readers.ToDto());
    }
}
