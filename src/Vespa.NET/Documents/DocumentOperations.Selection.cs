using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vespa.Models;

namespace Vespa.Documents;

public sealed partial class DocumentOperations
{
    /// <summary>
    /// Consecutive zero-progress selection chunks (same continuation token, zero
    /// documents) tolerated before the internal continuation loop gives up.
    /// </summary>
    private const int MaxStalledSelectionChunks = 64;
    public Task<VespaResponse> UpdateBySelectionAsync(
        string selection,
        Dictionary<string, FieldOperation> fieldOperations,
        string documentType,
        string? @namespace = null,
        string? cluster = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(cluster);
        ArgumentNullException.ThrowIfNull(fieldOperations);

        // The factory must build a fresh content per chunk: each HttpRequestMessage
        // disposes its content, and the continuation loop sends one request per chunk.
        return ExecuteSelectionOperationAsync(
            HttpMethod.Put, selection, SelectionBasePath(documentType, @namespace, requestOptions), cluster,
            extraParams: [],
            requestOptions: requestOptions,
            contentFactory: () => CreateUpdateContent(fieldOperations),
            cancellationToken);
    }

    public Task<VespaResponse> DeleteBySelectionAsync(
        string selection,
        string documentType,
        string? @namespace = null,
        string? cluster = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(cluster);

        return ExecuteSelectionOperationAsync(
            HttpMethod.Delete, selection, SelectionBasePath(documentType, @namespace, requestOptions), cluster,
            extraParams: [],
            requestOptions: requestOptions,
            contentFactory: null,
            cancellationToken);
    }

    public Task<VespaResponse> CopyBySelectionAsync(
        string selection,
        string documentType,
        string cluster,
        string destinationCluster,
        string? @namespace = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(cluster);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationCluster);

        return ExecuteSelectionOperationAsync(
            HttpMethod.Post, selection, SelectionBasePath(documentType, @namespace, requestOptions), cluster,
            extraParams: [("destinationCluster", destinationCluster)],
            requestOptions: requestOptions,
            contentFactory: null,
            cancellationToken);
    }

    private async Task<VespaResponse> ExecuteSelectionOperationAsync(
        HttpMethod method,
        string selection,
        string basePath,
        string? cluster,
        (string Key, string? Value)[] extraParams,
        SelectionRequestOptions? requestOptions,
        Func<HttpContent>? contentFactory,
        CancellationToken cancellationToken)
    {
        var totalDocumentCount = 0L;
        var hadIgnoredFields = false;
        SelectionPageResult page;
        string? continuation = null;
        var stalledChunks = 0;

        do
        {
            // Cancellation propagates from the HTTP call/body read — exiting the loop
            // early would falsely report a partially-applied operation as successful.
            page = await ExecuteSelectionChunkAsync(
                method, selection, basePath, cluster,
                extraParams, requestOptions, continuation, contentFactory, cancellationToken);
            totalDocumentCount += page.DocumentCount;
            hadIgnoredFields |= page.HadIgnoredFields;

            // Livelock guard: with a too-small timeChunk Vespa can return the exact
            // continuation token it was given, having processed zero documents — the
            // position never advances and this loop would hammer the server forever.
            if (page.Continuation is not null && page.Continuation == continuation && page.DocumentCount == 0)
            {
                if (++stalledChunks >= MaxStalledSelectionChunks)
                    throw new VespaException(
                        $"Selection operation made no progress over {MaxStalledSelectionChunks} consecutive chunks " +
                        "(Vespa returned the same continuation token with documentCount 0). " +
                        "Increase SelectionRequestOptions.TimeChunk so the server can complete at least one bucket per chunk.");
            }
            else
            {
                stalledChunks = 0;
            }

            continuation = page.Continuation;
        }
        while (continuation is not null);

        return new VespaResponse
        {
            IsSuccess = true,
            StatusCode = page.StatusCode,
            Message = "Selection operation completed successfully",
            DocumentCount = totalDocumentCount,
            HadIgnoredFields = hadIgnoredFields
        };
    }

    private async Task<SelectionPageResult> ExecuteSelectionChunkAsync(
        HttpMethod method,
        string selection,
        string basePath,
        string? cluster,
        (string Key, string? Value)[] extraParams,
        SelectionRequestOptions? requestOptions,
        string? continuation,
        Func<HttpContent>? contentFactory,
        CancellationToken cancellationToken)
    {
        var optionParams = requestOptions?.ToQueryParams().ToArray() ?? [];
        var queryParams = new List<(string Key, string? Value)>(extraParams.Length + optionParams.Length + 3)
        {
            (QueryParamSelection, selection),
            (QueryParamCluster, cluster),
            (QueryParamContinuation, continuation)
        };
        queryParams.AddRange(extraParams);
        queryParams.AddRange(optionParams);

        var url = BuildUrl(basePath, null, [.. queryParams]);

        using var request = new HttpRequestMessage(method, url);
        request.Version = _httpClient.DefaultRequestVersion;
        request.VersionPolicy = _httpClient.DefaultVersionPolicy;
        if (contentFactory is not null)
            request.Content = contentFactory();

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw await VespaErrorResponse.CreateAsync(response, cancellationToken);

        var body = await ReadSelectionBodyAsync(response, cancellationToken);

        return new SelectionPageResult
        {
            DocumentCount = body.DocumentCount!.Value,
            Continuation = body.Continuation,
            StatusCode = (int)response.StatusCode,
            HadIgnoredFields = HasIgnoredFields(response)
        };
    }

    public Task<SelectionPageResult> UpdateBySelectionPageAsync(
        string selection,
        Dictionary<string, FieldOperation> fieldOperations,
        string documentType,
        string? @namespace = null,
        string? cluster = null,
        string? continuation = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(cluster);
        ArgumentNullException.ThrowIfNull(fieldOperations);

        return ExecuteSelectionChunkAsync(
            HttpMethod.Put, selection, SelectionBasePath(documentType, @namespace, requestOptions), cluster,
            extraParams: [],
            requestOptions: requestOptions,
            continuation: continuation,
            contentFactory: () => CreateUpdateContent(fieldOperations),
            cancellationToken);
    }

    public Task<SelectionPageResult> DeleteBySelectionPageAsync(
        string selection,
        string documentType,
        string? @namespace = null,
        string? cluster = null,
        string? continuation = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(cluster);

        return ExecuteSelectionChunkAsync(
            HttpMethod.Delete, selection, SelectionBasePath(documentType, @namespace, requestOptions), cluster,
            extraParams: [],
            requestOptions: requestOptions,
            continuation: continuation,
            contentFactory: null,
            cancellationToken);
    }

    public Task<SelectionPageResult> CopyBySelectionPageAsync(
        string selection,
        string documentType,
        string cluster,
        string destinationCluster,
        string? @namespace = null,
        string? continuation = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(cluster);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationCluster);

        return ExecuteSelectionChunkAsync(
            HttpMethod.Post, selection, SelectionBasePath(documentType, @namespace, requestOptions), cluster,
            extraParams: [("destinationCluster", destinationCluster)],
            requestOptions: requestOptions,
            continuation: continuation,
            contentFactory: null,
            cancellationToken);
    }

    public Task<VespaResponse> DeleteAllBySelectionAsync(
        string selection,
        string cluster,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        ValidateRootSelection(selection, cluster, requestOptions);

        return ExecuteSelectionOperationAsync(
            HttpMethod.Delete, selection, $"{VespaPaths.DocV1}/", cluster,
            extraParams: [], requestOptions, contentFactory: null, cancellationToken);
    }

    public Task<SelectionPageResult> DeleteAllBySelectionPageAsync(
        string selection,
        string cluster,
        string? continuation = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        ValidateRootSelection(selection, cluster, requestOptions);

        return ExecuteSelectionChunkAsync(
            HttpMethod.Delete, selection, $"{VespaPaths.DocV1}/", cluster,
            extraParams: [], requestOptions, continuation, contentFactory: null, cancellationToken);
    }

    public Task<VespaResponse> CopyAllBySelectionAsync(
        string selection,
        string cluster,
        string destinationCluster,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        ValidateRootSelection(selection, cluster, requestOptions);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationCluster);

        return ExecuteSelectionOperationAsync(
            HttpMethod.Post, selection, $"{VespaPaths.DocV1}/", cluster,
            extraParams: [("destinationCluster", destinationCluster)], requestOptions, contentFactory: null, cancellationToken);
    }

    public Task<SelectionPageResult> CopyAllBySelectionPageAsync(
        string selection,
        string cluster,
        string destinationCluster,
        string? continuation = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        ValidateRootSelection(selection, cluster, requestOptions);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationCluster);

        return ExecuteSelectionChunkAsync(
            HttpMethod.Post, selection, $"{VespaPaths.DocV1}/", cluster,
            extraParams: [("destinationCluster", destinationCluster)], requestOptions, continuation, contentFactory: null, cancellationToken);
    }

    private string SelectionBasePath(string documentType, string? @namespace, SelectionRequestOptions? requestOptions)
    {
        if (requestOptions?.Group is { } group && string.IsNullOrWhiteSpace(group))
            throw new ArgumentException("Group must not be blank.", nameof(requestOptions));

        return DocumentCollectionPath(documentType, @namespace, requestOptions?.Group, requestOptions?.Number, nameof(requestOptions));
    }

    private static void ValidateRootSelection(string selection, string cluster, SelectionRequestOptions? requestOptions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selection);
        ArgumentException.ThrowIfNullOrWhiteSpace(cluster);
        if (requestOptions is { Group: not null } or { Number: not null })
            throw new ArgumentException("Group and Number require a document type path.", nameof(requestOptions));
    }

    private static async Task<SelectionResponseBody> ReadSelectionBodyAsync(
        HttpResponseMessage response, CancellationToken cancellationToken)
    {
        SelectionResponseBody? body;
        try
        {
            body = await response.Content.ReadFromJsonAsync(VespaProtocolJsonContext.Default.SelectionResponseBody, cancellationToken);
        }
        catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException)
        {
            throw new VespaException("Could not read the selection response; the operation may have been partially applied.", ex);
        }

        if (!string.IsNullOrWhiteSpace(body?.Message))
            throw new VespaException($"Selection operation failed: {body.Message}");
        if (body?.DocumentCount is not >= 0 || body.Continuation is { Length: 0 })
            throw new VespaException("Invalid selection response; a documentCount and a valid continuation are required to determine progress.");

        return body;
    }
}

internal sealed record SelectionResponseBody(
    [property: JsonPropertyName("documentCount")] long? DocumentCount,
    [property: JsonPropertyName("continuation")] string? Continuation,
    [property: JsonPropertyName("message")] string? Message);
