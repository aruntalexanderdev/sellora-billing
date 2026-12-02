using System.Threading.Channels;
using Sellora.Domain.Abstractions;

namespace Sellora.Infrastructure.Services;

/// <summary>Singleton in-process queue between the commit interceptor (writer) and the hosted dispatch service (reader). One API instance (NT-D28).</summary>
public sealed class NotificationSignalQueue : INotificationSignal
{
    private readonly Channel<Guid> _channel = Channel.CreateBounded<Guid>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public ChannelReader<Guid> Reader => _channel.Reader;

    public void Signal(Guid companyId)
    {
        if (companyId == Guid.Empty) return;
        _channel.Writer.TryWrite(companyId);
    }
}
