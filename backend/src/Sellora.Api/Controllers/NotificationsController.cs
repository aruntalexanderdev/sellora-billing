using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Sellora.Api.Contracts;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Notifications;

namespace Sellora.Api.Controllers;

/// <summary>
/// The notification bell. Authenticated users only: there is no view permission, every item is filtered per user at read time (BR1, BR3) by
/// <see cref="INotificationService"/>. Bad tab / pageSize / batch size throw <see cref="DomainValidationException"/> (400 ProblemDetails).
/// </summary>
[ApiController]
[Route("api/v1/notifications")]
[Authorize]
public class NotificationsController(INotificationService notifications) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PagedResult<NotificationDto>>> List(
        [FromQuery] string? tab, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var result = await notifications.ListAsync(tab, page, pageSize, ct);
        return new PagedResult<NotificationDto>(result.Items.Select(ToDto).ToList(), result.Total, result.Page, result.PageSize);
    }

    [HttpGet("unread-count")]
    public async Task<ActionResult<NotificationCountDto>> UnreadCount(CancellationToken ct)
    {
        var c = await notifications.UnreadCountAsync(ct);
        return new NotificationCountDto(c.Unread, c.UnreadActions, c.Latest);
    }

    [HttpGet("pending-actions")]
    public async Task<ActionResult<PendingActionsDto>> PendingActions(CancellationToken ct)
    {
        var r = await notifications.GetPendingActionsAsync(ct);
        return new PendingActionsDto(r.Total, r.Groups.Select(g => new PendingActionGroupDto(g.ActionType, g.Count,
            g.Items.Select(i => new PendingActionItemDto(i.NotificationId, i.DocumentType, i.DocumentId, i.DocumentNo, i.BranchId, i.BranchName, i.PublishedAt)).ToList())).ToList());
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<NotificationDto>> Get(Guid id, CancellationToken ct) =>
        await notifications.GetAsync(id, ct) is { } item ? ToDto(item) : NotFound();

    [HttpGet("{id:guid}/target")]
    public async Task<ActionResult<NotificationTargetDto>> Target(Guid id, CancellationToken ct) =>
        await notifications.CheckTargetAsync(id, ct) is { } t
            ? new NotificationTargetDto(t.Status.ToString(), t.DocumentType, t.DocumentId, t.SwitchToBranchId)
            : NotFound();

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken ct) =>
        await notifications.MarkReadAsync(id, ct) ? NoContent() : NotFound();

    [HttpPost("read")]
    public async Task<IActionResult> MarkSelectedRead([FromBody] MarkReadRequest request, CancellationToken ct)
    {
        await notifications.MarkReadAsync(request.Ids ?? [], ct);
        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> ReadAll([FromBody] ReadAllRequest? request, CancellationToken ct)
    {
        await notifications.ReadAllAsync(request?.UpTo, ct);
        return NoContent();
    }

    private static NotificationDto ToDto(NotificationItem n)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(n.Payload) ? "{}" : n.Payload);
        return new NotificationDto(
            n.Id, n.Type, n.Category, n.Kind, n.Priority, n.PublishedAt, n.ActorName, n.ActorBranchName, n.BranchId,
            n.Branches.Select(b => new BranchLabelDto(b.Id, b.Code, b.Name)).ToList(),
            n.DocumentType, n.DocumentId, n.DocumentNo, n.GroupKey, n.ActionType, n.IsOpen, doc.RootElement.Clone(), n.PayloadVersion);
    }
}
