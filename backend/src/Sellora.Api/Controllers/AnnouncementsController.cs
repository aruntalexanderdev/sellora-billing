using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sellora.Api.Contracts;
using Sellora.Api.Validation;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Notifications;

namespace Sellora.Api.Controllers;

/// <summary>
/// Announcements (notifications N3). Everything needs <c>Notifications.Announce</c>; the service adds the finer rules: a branch-level holder may target only
/// their branches (400 <c>branchIds</c>), recall is for the sender or an Administrator (403), and a list/get shows the caller's own announcements (Administrator: all).
/// Business-rule failures are <see cref="DomainValidationException"/> (400 ProblemDetails with the request field).
/// </summary>
[ApiController]
[Route("api/v1/announcements")]
[Authorize(Policy = "Notifications.Announce")]
public class AnnouncementsController(IAnnouncementService announcements) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PagedResult<AnnouncementDto>>> List([FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        var result = await announcements.ListAsync(page, pageSize, ct);
        return new PagedResult<AnnouncementDto>(result.Items.Select(ToDto).ToList(), result.Total, result.Page, result.PageSize);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<AnnouncementDto>> Get(Guid id, CancellationToken ct) =>
        await announcements.GetAsync(id, ct) is { } item ? ToDto(item) : NotFound();

    [HttpPost("preview")]
    public async Task<ActionResult<AnnouncementPreviewDto>> Preview([FromBody] AnnouncementTargetsRequest request, CancellationToken ct) =>
        new AnnouncementPreviewDto(await announcements.PreviewAsync(request.BranchIds, request.RoleIds, ct));

    [HttpPost]
    public async Task<ActionResult<AnnouncementDto>> Create([FromBody] CreateAnnouncementRequest request, CancellationToken ct)
    {
        if (!IdempotencyHeader.TryRead(Request, out var key)) return IdempotencyHeader.Invalid(this);
        var item = await announcements.CreateAsync(new CreateAnnouncementInput(
            request.Title, request.Message, request.Priority, request.BranchIds, request.RoleIds, request.ScheduledAt, request.ExpiresAt, key, HttpContext.TraceIdentifier) { AiAssistedFields = request.AiAssistedFields.ToDomain() }, ct);
        return CreatedAtAction(nameof(Get), new { id = item.Id }, ToDto(item));
    }

    [HttpPost("{id:guid}/recall")]
    public async Task<ActionResult<AnnouncementDto>> Recall(Guid id, [FromBody] RecallRequest request, CancellationToken ct)
    {
        var result = await announcements.RecallAsync(id, request.Reason, HttpContext.TraceIdentifier, request.AiAssistedFields.ToDomain(), ct);
        return result.Status switch
        {
            AnnouncementRecallStatus.NotFound => NotFound(),
            AnnouncementRecallStatus.Forbidden => Problem(statusCode: StatusCodes.Status403Forbidden, title: "Only the sender or an Administrator can recall an announcement."),
            _ => ToDto(result.Item!),
        };
    }

    private static AnnouncementDto ToDto(AnnouncementItem a) => new(
        a.Id, a.Title, a.Message, a.Priority, a.SenderName, a.BranchIds, a.RoleIds, a.ScheduledAt, a.ExpiresAt, a.CreatedAt, a.RecalledAt, a.RecipientCountAtSend, a.Status);
}
