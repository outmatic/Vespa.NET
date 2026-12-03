using System.Text.Json;
using Vespa.Models;

namespace Vespa;

/// <summary>
/// Builds the most specific <see cref="VespaException"/> from an HTTP error response,
/// parsing the structured <see cref="VespaError"/> body when present. Shared by the
/// document, search, and admin error paths so all three surface the same fidelity.
/// </summary>
internal static class VespaErrorResponse
{
    /// <summary>
    /// Creates the exception for a non-success <paramref name="response"/>.
    /// The body is read to a string exactly once — it may not be JSON (e.g. an HTML
    /// 502 page from a proxy), and unbuffered <c>ResponseHeadersRead</c> content
    /// cannot be read twice. <paramref name="context"/>, when set, prefixes the
    /// resulting message (e.g. <c>"Search failed"</c>).
    /// </summary>
    internal static async Task<VespaException> CreateAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken,
        string? context = null)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        VespaError? error = null;
        if (!string.IsNullOrWhiteSpace(body))
            try
            {
                using var document = JsonDocument.Parse(body);
                var root = document.RootElement;
                error = root.ValueKind switch
                {
                    // Search uses a result envelope; document/admin errors are top-level objects.
                    JsonValueKind.Object when root.TryGetProperty("root", out var searchRoot) &&
                                              searchRoot.ValueKind == JsonValueKind.Object &&
                                              searchRoot.TryGetProperty("errors", out var errors) &&
                                              errors.ValueKind == JsonValueKind.Array =>
                        errors.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object)
                            is { ValueKind: JsonValueKind.Object } first
                            ? first.Deserialize(VespaProtocolJsonContext.Default.VespaError)
                            : null,
                    JsonValueKind.Object => root.Deserialize(VespaProtocolJsonContext.Default.VespaError),
                    _ => error
                };
            }
            catch (JsonException)
            {
                // Non-JSON error body — fall through to the raw-body message.
            }

        string message;
        if (!string.IsNullOrWhiteSpace(error?.Message))
            message = error.Message;
        else if (!string.IsNullOrWhiteSpace(error?.Summary))
            message = error.Summary;
        else if (error is null && !string.IsNullOrWhiteSpace(body))
            message = $"HTTP {(int)response.StatusCode}: {body}";
        else
            message = VespaException.FromStatusCode((int)response.StatusCode, string.Empty).Message;
        if (context is not null)
            message = $"{context}: {message}";

        return VespaException.FromStatusCode(
            (int)response.StatusCode, message, error, VespaResponseHeaders.GetRetryAfter(response));
    }
}
