namespace Sellora.Domain.Abstractions;

/// <summary>
/// Tells the real-time layer that a company has new or changed notification rows (notifications spec, "Signal after commit", NT-D28).
/// Called by the commit interceptor only after the rows are committed. Carries no content: clients refetch through REST. Must never throw.
/// </summary>
public interface INotificationSignal
{
    /// <summary>Queues a "refresh" for the company. Non-blocking and exception-free; a full queue drops the oldest signal.</summary>
    void Signal(Guid companyId);
}
