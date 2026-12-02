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

    public override async Task OnConnectedAsync()
    {
        var companyId = Context.GetHttpContext()?.RequestServices.GetService<ICompanyContext>()?.CompanyId;
        if (companyId is null || companyId == Guid.Empty)
        {
            Context.Abort();
            return;
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(companyId.Value));
        await base.OnConnectedAsync();
    }
}
