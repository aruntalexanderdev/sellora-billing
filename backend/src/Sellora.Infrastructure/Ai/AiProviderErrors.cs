using System.Net;
using System.Text.RegularExpressions;

namespace Sellora.Infrastructure.Ai;

/// <summary>
/// Turns a provider failure into a short, safe description for <c>LastError</c> and the test result. It is built from the HTTP status and the exception
/// category only: the provider's message is never used (BR4; messages can echo the prompt or the key).
/// </summary>
public static partial class AiProviderErrors
{
    public const int MaxLength = 500;

    [GeneratedRegex(@"(sk-[A-Za-z0-9_\-]{8,}|AIza[0-9A-Za-z_\-]{20,}|Bearer\s+\S+|[A-Za-z0-9_\-]{32,})")]
    private static partial Regex KeyLike();

    public static string Describe(Exception ex)
    {
        var status = Status(ex);
        var text = status switch
        {
            401 or 403 => "HTTP " + status + ": the provider rejected the API key or the access (invalid or expired key).",
            404 => "HTTP 404: the model or deployment was not found at the provider.",
            429 => "HTTP 429: the provider rate limit or quota is exhausted.",
            >= 500 => "HTTP " + status + ": the provider reported an outage.",
            > 0 => "HTTP " + status + ": the provider refused the request.",
            _ => Chain(ex).Any(e => e is OperationCanceledException or TimeoutException) ? "The provider did not answer in time."
                : Chain(ex).Any(e => e is HttpRequestException or System.Net.Sockets.SocketException or IOException) ? "The provider could not be reached (network error or endpoint not allowed)."
                : "The provider call failed (" + ex.GetType().Name + ").",
        };
        return Sanitize(text);
    }

    private static IEnumerable<Exception> Chain(Exception? ex)
    {
        for (var depth = 0; ex is not null && depth < 4; depth++, ex = ex.InnerException) yield return ex;
    }

    public static string Sanitize(string text)
    {
        var clean = KeyLike().Replace(text, "[redacted]");
        return clean.Length > MaxLength ? clean[..MaxLength] : clean;
    }

    /// <summary>HTTP status of the failure: SDK exceptions (OpenAI, Anthropic) expose <c>Status</c>/<c>StatusCode</c>; 0 when unknown.</summary>
    public static int Status(Exception? ex)
    {
        for (var depth = 0; ex is not null && depth < 4; depth++, ex = ex.InnerException)
        {
            if (ex is HttpRequestException { StatusCode: { } code }) return (int)code;
            foreach (var name in new[] { "Status", "StatusCode" })
            {
                var value = ex.GetType().GetProperty(name)?.GetValue(ex);
                switch (value)
                {
                    case int i when i is >= 100 and <= 599: return i;
                    case HttpStatusCode h: return (int)h;
                }
            }
        }
        return 0;
    }
}
