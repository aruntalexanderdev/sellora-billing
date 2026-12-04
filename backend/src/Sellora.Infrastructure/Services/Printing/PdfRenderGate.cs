namespace Sellora.Infrastructure.Services.Printing;

/// <summary>
/// Limits concurrent PDF renders (PD-D51): rendering is CPU-bound, so it runs off the request thread and at most one render per core runs at a time.
/// Shared by document prints (<see cref="PrintService"/>) and report prints.
/// </summary>
public static class PdfRenderGate
{
    private static readonly SemaphoreSlim Gate = new(Math.Max(1, Environment.ProcessorCount), Math.Max(1, Environment.ProcessorCount));

    public static Task WaitAsync(CancellationToken ct) => Gate.WaitAsync(ct);

    public static void Release() => Gate.Release();

    /// <summary>Waits for a slot, renders on a worker thread and frees the slot.</summary>
    public static async Task<T> RunAsync<T>(Func<T> render, CancellationToken ct)
    {
        await WaitAsync(ct);
        try
        {
            return await Task.Run(render, ct);
        }
        finally
        {
            Release();
        }
    }
}
