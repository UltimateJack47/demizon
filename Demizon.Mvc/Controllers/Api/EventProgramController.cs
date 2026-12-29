using Demizon.Contracts.Events;
using Demizon.Core.Services.Event;
using Demizon.Dal.Entities;
using Demizon.Mvc.Extensions;
using Demizon.Mvc.Mapping;
using Demizon.Mvc.Services.Authentication;
using Demizon.Mvc.Services.Rehearsal;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Demizon.Mvc.Controllers.Api;

/// <summary>Program vystoupení. Vidí ho každý přihlášený, mění ho admin a vůdce.</summary>
[ApiController]
[Route("api/events/{id:int}/program")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
public class EventProgramController(
    EventProgramService programs,
    RehearsalWorkflow workflow) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<EventProgramDto>> Get(int id, CancellationToken ct)
    {
        var program = await programs.GetAsync(id, ct);
        return program is null ? NotFound() : Ok(program.ToDto());
    }

    [HttpPut]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.EventManagers)]
    public async Task<ActionResult<EventProgramDto>> Save(
        int id, [FromBody] UpdateEventProgramRequest request, CancellationToken ct)
    {
        var items = new List<EventProgramEntry>(request.Items.Count);
        foreach (var item in request.Items)
        {
            if (item is null || ParseKind(item.Kind) is not { } kind)
                return BadRequest(new { error = $"Položka {items.Count + 1}: neplatný druh." });
            items.Add(new EventProgramEntry(kind, item.DanceId, item.Title, item.Note, item.Minutes));
        }

        var saved = await programs.SaveAsync(id, request.Version, items, ct);
        return saved.IsSuccess ? Ok(saved.Value!.ToDto()) : saved.ToErrorResponse();
    }

    /// <summary>Push s odkazem na program všem, kdo na akci nemají „nepřijdu“.</summary>
    [HttpPost("notify")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme, Roles = RoleNames.EventManagers)]
    public async Task<IActionResult> Notify(int id)
    {
        // Bez tokenu requestu: odpojený klient by rozesílání přerušil a opakování by části členů poslalo push znovu.
        var notified = await workflow.NotifyEventProgramAsync(id);
        return notified.IsSuccess ? NoContent() : notified.ToErrorResponse();
    }

    private static EventProgramItemKind? ParseKind(string kind) => kind switch
    {
        "dance" => EventProgramItemKind.Dance,
        "text" => EventProgramItemKind.Text,
        "heading" => EventProgramItemKind.Heading,
        _ => null,
    };
}
