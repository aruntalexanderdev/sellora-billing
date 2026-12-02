using System.Threading.Channels;
using Sellora.Domain.Abstractions;
using Sellora.Domain.Notifications;

namespace Sellora.Infrastructure.Services;

/// <summary>Singleton in-process queue between the commit interceptor (writer) and the hosted dispatch service (reader). One API instance (NT-D28).</summary>
public sealed class NotificationSignalQueue : INotificationSignal
{
    private readonly Channel<Guid> _channel = Channel.CreateBounded<Guid>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    // Second queue (N5): which notifications committed, for the push sender. The refresh queue above stays company-only and coalesced.
    private readonly Channel<PushCandidate> _push = Channel.CreateBounded<PushCandidate>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public ChannelReader<Guid> Reader => _channel.Reader;

    public ChannelReader<PushCandidate> PushReader => _push.Reader;

    public void SignalPush(Guid companyId, Guid notificationId)
    {
        if (companyId == Guid.Empty || notificationId == Guid.Empty) return;
        _push.Writer.TryWrite(new PushCandidate(companyId, notificationId));
    }

    public void Signal(Guid companyId)
    {
        if (companyId == Guid.Empty) return;
        _channel.Writer.TryWrite(companyId);
    }
}
