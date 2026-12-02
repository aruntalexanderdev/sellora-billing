using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Sellora.Domain.Abstractions;

namespace Sellora.Api.Notifications;

/// <summary>
/// Real-time channel of the notification bell (NT-D28). Server to client only: the server sends <c>refresh()</c> with no arguments to the
/// company group, and the client then fetches over REST, which applies the permission/branch filter (AC30). Clients send nothing.
/// The company comes from the server-side company context that CompanyContextMiddleware established on the connect request, never from client input.
/// </summary>
[Authorize]
public sealed class NotificationsHub : Hub
{
    public const string Route = "/hubs/notifications";
    public const string RefreshMethod = "refresh";

    public static string GroupName(Guid companyId) => $"company:{companyId}";

    /// <summary>
    /// The company of the connection. The company context set by CompanyContextMiddleware is used when present (WebSockets / SSE keep the
    /// connect request's scope); long polling gives the hub a cloned HttpContext with a NEW DI scope, so that scoped context is empty there.
    /// The fallback is the signed <c>company_id</c> claim — the same claim the middleware validated against an active membership on this
    /// connect request (and validates again on every poll), so it is server-issued and verified, never client input.
    /// </summary>
    public static Guid? ResolveCompanyId(System.Security.Claims.ClaimsPrincipal? user, Guid? fromContext)
    {
        if (fromContext is { } c && c != Guid.Empty) return c;
        var claim = user?.FindFirst(Sellora.Domain.Auth.AuthClaimTypes.CompanyId)?.Value;
        return Guid.TryParse(claim, out var id) && id != Guid.Empty ? id : null;
    }

    public override async Task OnConnectedAsync()
    {
        var companyId = ResolveCompanyId(Context.User, Context.GetHttpContext()?.RequestServices.GetService<ICompanyContext>()?.CompanyId);
        if (companyId is null)
        {
            Context.Abort();
            return;
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(companyId.Value));
        await base.OnConnectedAsync();
    }
}
