using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Vespa.Models;

namespace Vespa.Documents;

public sealed partial class DocumentOperations
{
    // Avoid parsing JsonContent's default header on write. Each request owns its mutable header.
    private static MediaTypeHeaderValue CreateJsonMediaType() => new("application/json", "utf-8");

    /// <summary>
    /// <c>X-Vespa-Ignored-Fields</c> is a boolean flag header — Vespa sets it to
    /// <c>true</c> when the operation contained ignored fields; it never lists them.
    /// </summary>
    private static bool HasIgnoredFields(HttpResponseMessage response) =>
        HasTrueHeader(response, "X-Vespa-Ignored-Fields");

    private static bool HasTrueHeader(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var headerValues) &&
        headerValues.Any(v => string.Equals(v.Trim(), "true", StringComparison.OrdinalIgnoreCase));

    private static async Task<VespaResponse> ParseResponseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken = default)
    {
        if (!response.IsSuccessStatusCode)
            throw await VespaErrorResponse.CreateAsync(response, cancellationToken);

        return new VespaResponse
        {
            IsSuccess = true,
            StatusCode = (int)response.StatusCode,
            WasIgnored = HasTrueHeader(response, "X-Vespa-Ignored-Operation"),
            Message = "Operation completed successfully",
            HadIgnoredFields = HasIgnoredFields(response)
        };
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Resolve requires registered model metadata when reflection JSON is disabled.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "The reflection-disabled path writes with the registered JsonTypeInfo.")]
    private async Task<VespaResponse> SendPutAsync<T>(string url, T document, CancellationToken cancellationToken) where T : class
    {
        var model = VespaJsonModels.Resolve<T>(_options.JsonModels, "document writes");
        using var content = VespaJsonReflection.IsEnabled && model is null
            ? (HttpContent)JsonContent.Create(new { fields = document }, CreateJsonMediaType(), VespaJsonOptions.Default)
            : new DocumentJsonContent<T>(document, model!.TypeInfo);
        using var response = await _httpClient.PostAsync(url, content, cancellationToken);

        return await ParseResponseAsync(response, cancellationToken);
    }

    private async Task<VespaResponse> SendUpdateAsync(string url, Dictionary<string, FieldOperation> fieldOperations, CancellationToken cancellationToken)
    {
        using var content = CreateUpdateContent(fieldOperations);
        using var response = await _httpClient.PutAsync(url, content, cancellationToken);

        return await ParseResponseAsync(response, cancellationToken);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "When reflection JSON is disabled, the update envelope uses the generated protocol context.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "The reflection-disabled path creates content with generated metadata for the update envelope.")]
    private JsonContent CreateUpdateContent(Dictionary<string, FieldOperation> fieldOperations)
    {
        var update = new FieldUpdateWire(fieldOperations);
        if (VespaJsonReflection.IsEnabled && _options.JsonModels is null)
            return JsonContent.Create(update, CreateJsonMediaType(), VespaJsonOptions.Default);

        return JsonContent.Create(update, VespaProtocolJsonContext.Default.FieldUpdateWire, CreateJsonMediaType());
    }

    private async Task<VespaResponse> SendDeleteAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.DeleteAsync(url, cancellationToken);

        return await ParseResponseAsync(response, cancellationToken);
    }

    private async Task<VespaDocument<T>?> GetDocumentOrNullAsync<T>(
        string url,
        string? documentId,
        CancellationToken cancellationToken) where T : class
    {
        var model = VespaJsonModels.Resolve<T>(_options.JsonModels, "document reads");
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            if (documentId is not null && logger != null)
                LogDocumentNotFound(logger, documentId);

            return null;
        }

        if (!response.IsSuccessStatusCode)
            throw await VespaErrorResponse.CreateAsync(response, cancellationToken);

        if (VespaJsonReflection.IsEnabled && model is null)
            return await VespaIdInjector.DeserializeAndInjectAsync<T>(response.Content, cancellationToken);

        var wire = await response.Content.ReadFromJsonAsync(VespaProtocolJsonContext.Default.DocumentWire, cancellationToken);

        return wire?.ToDocument(model!);
    }
}
