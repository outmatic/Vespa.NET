using System.Diagnostics.CodeAnalysis;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Vespa.Models;

namespace Vespa.Documents;

public sealed partial class DocumentOperations
{
    private const string JsonlMediaType = "application/jsonl";

    public IAsyncEnumerable<VespaDocument<T>> VisitJsonlAsync<T>(
        string documentType,
        string? selection = null,
        string? cluster = null,
        string? @namespace = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class =>
        ReadJsonlDocumentsAsync(VisitJsonlEventsAsync<T>(documentType, selection, cluster, @namespace,
            options: options, cancellationToken: CancellationToken.None), cancellationToken);

    public IAsyncEnumerable<VisitJsonlEvent<T>> VisitJsonlEventsAsync<T>(
        string documentType,
        string? selection = null,
        string? cluster = null,
        string? @namespace = null,
        string? continuation = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);
        if (continuation is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(continuation);

        return VisitJsonlCoreAsync<T>(VisitBasePath(documentType, @namespace, options), selection, cluster, continuation, options, cancellationToken);
    }

    public IAsyncEnumerable<VespaDocument<T>> VisitAsync<T>(
        string documentType,
        string? selection = null,
        string? cluster = null,
        string? @namespace = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);

        return VisitPagedCoreAsync<T>(VisitBasePath(documentType, @namespace, options), selection, cluster, options, cancellationToken);
    }

    public Task<VespaVisitResponse<T>> VisitPageAsync<T>(
        string documentType,
        string? selection = null,
        string? cluster = null,
        string? @namespace = null,
        string? continuation = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(documentType);

        return VisitPageCoreAsync<T>(VisitBasePath(documentType, @namespace, options), selection, cluster, options, continuation, cancellationToken);
    }

    public Task<VespaVisitResponse<T>> VisitAllPageAsync<T>(
        string cluster,
        string? selection = null,
        string? continuation = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class
    {
        ValidateRootVisit(cluster, options);

        return VisitPageCoreAsync<T>($"{VespaPaths.DocV1}/", selection, cluster, options, continuation, cancellationToken);
    }

    public IAsyncEnumerable<VespaDocument<T>> VisitAllAsync<T>(
        string cluster,
        string? selection = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class
    {
        ValidateRootVisit(cluster, options);

        return VisitPagedCoreAsync<T>($"{VespaPaths.DocV1}/", selection, cluster, options, cancellationToken);
    }

    public IAsyncEnumerable<VespaDocument<T>> VisitAllJsonlAsync<T>(
        string cluster,
        string? selection = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class =>
        ReadJsonlDocumentsAsync(VisitAllJsonlEventsAsync<T>(cluster, selection,
            options: options, cancellationToken: CancellationToken.None), cancellationToken);

    public IAsyncEnumerable<VisitJsonlEvent<T>> VisitAllJsonlEventsAsync<T>(
        string cluster,
        string? selection = null,
        string? continuation = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class
    {
        ValidateRootVisit(cluster, options);
        if (continuation is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(continuation);

        return VisitJsonlCoreAsync<T>($"{VespaPaths.DocV1}/", selection, cluster, continuation, options, cancellationToken);
    }

    private static void ValidateRootVisit(string cluster, VisitOptions? options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cluster);
        if (options is { Group: not null } or { Number: not null })
            throw new ArgumentException(
                "VisitOptions.Group/Number addressing is not supported on root-level visits.",
                nameof(options));
    }

    private async Task<VespaVisitResponse<T>> VisitPageCoreAsync<T>(
        string basePath,
        string? selection,
        string? cluster,
        VisitOptions? options,
        string? continuation,
        CancellationToken cancellationToken) where T : class
    {
        var model = VespaJsonModels.Resolve<T>(_options.JsonModels, "document visits");
        var url = BuildVisitUrl(basePath, selection, cluster, options, continuation, stream: false);
        using var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw await VespaErrorResponse.CreateAsync(response, cancellationToken);

        if (VespaJsonReflection.IsEnabled && model is null)
            return await VespaIdInjector.DeserializeVisitAndInjectAsync<T>(response.Content, cancellationToken)
                ?? throw new VespaException("The visit response did not contain a page.");

        var page = await response.Content.ReadFromJsonAsync(VespaProtocolJsonContext.Default.VisitPageWire, cancellationToken)
            ?? throw new VespaException("The visit response did not contain a page.");
        var documents = page.Documents?.ConvertAll(document => document.ToDocument(model!));

        return new VespaVisitResponse<T>(documents, page.Continuation, page.DocumentCount, page.PathId);
    }

    private async IAsyncEnumerable<VespaDocument<T>> VisitPagedCoreAsync<T>(
        string basePath,
        string? selection,
        string? cluster,
        VisitOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken = default) where T : class
    {
        string? continuation = null;
        do
        {
            var page = await VisitPageCoreAsync<T>(basePath, selection, cluster, options, continuation, cancellationToken);

            foreach (var doc in page.Documents)
                yield return doc;

            continuation = page.Continuation;
        }
        while (continuation is not null);
    }

    private static async IAsyncEnumerable<VespaDocument<T>> ReadJsonlDocumentsAsync<T>(
        IAsyncEnumerable<VisitJsonlEvent<T>> events,
        [EnumeratorCancellation] CancellationToken cancellationToken) where T : class
    {
        await foreach (var item in events.WithCancellation(cancellationToken))
            if (item.Document is { } document)
                yield return document;
    }

    /// <summary>
    /// Streams one JSONL visit chunk per HTTP request, auto-resuming on trailing
    /// continuation tokens (a Vespa-side visit timeout ends the stream with a
    /// <c>continuation</c> line that still carries a <c>token</c>). The visit is
    /// complete when the final continuation line has no token.
    /// </summary>
    private async IAsyncEnumerable<VisitJsonlEvent<T>> VisitJsonlCoreAsync<T>(
        string basePath,
        string? selection,
        string? cluster,
        string? continuation,
        VisitOptions? options,
        [EnumeratorCancellation] CancellationToken cancellationToken = default) where T : class
    {
        var model = VespaJsonModels.Resolve<T>(_options.JsonModels, "JSONL document visits");
        do
        {
            var url = BuildVisitUrl(basePath, selection, cluster, options, continuation, stream: true);

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Version = _httpClient.DefaultRequestVersion;
            request.VersionPolicy = _httpClient.DefaultVersionPolicy;
            request.Headers.Accept.Clear();
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(JsonlMediaType));

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode)
                throw await VespaErrorResponse.CreateAsync(response, cancellationToken);

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.Equals(mediaType, JsonlMediaType, StringComparison.OrdinalIgnoreCase))
                throw new VespaException(
                    $"JSONL visit expected an '{JsonlMediaType}' response but got '{mediaType ?? "(none)"}'. " +
                    "Streamed visits require Vespa 8.593 or newer — use VisitAsync against older versions.");

            VisitJsonlCheckpoint? lastCheckpoint = null;

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(stream, bufferSize: 8 * 1024, leaveOpen: true);

            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                var item = ParseJsonlLine(line, model);
                lastCheckpoint = item.Checkpoint;

                if (item.Document is not null || lastCheckpoint is { IsComplete: false })
                    yield return item;
            }

            if (lastCheckpoint is not { } checkpoint)
                throw new VespaException("JSONL visit ended without a final continuation marker; the stream may be incomplete.");

            continuation = checkpoint.Continuation;
            if (checkpoint.IsComplete)
                yield return new(null, checkpoint);
        }
        while (continuation is not null);
    }

    private VisitJsonlEvent<T> ParseJsonlLine<T>(
        string line, ModelJson<T>? model) where T : class
    {
        JsonDocument json;
        try
        {
            json = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            throw new VespaException("Invalid JSONL visit response; the stream may be incomplete.", ex);
        }

        using (json)
        {
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new VespaException("Invalid JSONL visit response: each line must be a JSON object.");

            if (root.TryGetProperty("message", out var message))
            {
                HandleVisitMessage(message);

                return default;
            }

            if (root.TryGetProperty(QueryParamContinuation, out var marker))
                return new(null, ReadVisitContinuation(marker));

            return new(ParseJsonlDocument(root, model), null);
        }
    }

    private static VisitJsonlCheckpoint ReadVisitContinuation(JsonElement marker)
    {
        if (marker.ValueKind != JsonValueKind.Object)
            throw new VespaException("Invalid JSONL visit continuation: expected an object.");

        double? percentFinished = marker.TryGetProperty("percentFinished", out var percent) &&
            percent.ValueKind == JsonValueKind.Number && percent.TryGetDouble(out var valueFinished) && valueFinished is >= 0 and <= 100
            ? valueFinished : null;

        if (marker.TryGetProperty("token", out var token) && token.ValueKind != JsonValueKind.Null)
        {
            if (token.ValueKind == JsonValueKind.String && token.GetString() is { Length: > 0 } value)
                return new(value, percentFinished);

            throw new VespaException("Invalid JSONL visit continuation token.");
        }

        if (percentFinished is 100)
            return new(null, percentFinished);

        throw new VespaException("JSONL visit continuation has no resume token and does not report 100 percent completion.");
    }

    private void HandleVisitMessage(JsonElement message)
    {
        var text = FormatVisitMessage(message);
        var severity = message.ValueKind == JsonValueKind.Object && message.TryGetProperty("severity", out var level) &&
            level.ValueKind == JsonValueKind.String ? level.GetString() : null;

        if (severity is not ("info" or "warning"))
            throw new VespaException($"JSONL visit reported an error: {text}");

        if (logger is null)
            return;
        if (severity == "warning")
            LogVisitWarning(logger, text);
        else
            LogVisitInformation(logger, text);
    }

    private static string FormatVisitMessage(JsonElement message) => message.ValueKind switch
    {
        JsonValueKind.String => message.GetString() ?? string.Empty,
        JsonValueKind.Object when message.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String =>
            text.GetString() ?? message.GetRawText(),
        _ => message.GetRawText()
    };

    /// <summary>
    /// Parses one document/v1 JSONL document line. Document lines are
    /// <c>{"put":"id:...","fields":{...}}</c>, tombstones (only with
    /// <c>IncludeRemoves = true</c>) are <c>{"remove":"id:..."}</c> and yield a document
    /// with <see langword="null"/> <c>Fields</c>; other metadata returns <see langword="null"/>.
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "The visit resolves model metadata before reading the lines when reflection JSON is disabled.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "The reflection-disabled path deserializes the fields with the registered JsonTypeInfo.")]
    private static VespaDocument<T>? ParseJsonlDocument<T>(JsonElement root, ModelJson<T>? model) where T : class
    {
        if (root.TryGetProperty("remove", out var removeElem))
            return new VespaDocument<T>
            {
                FullId = removeElem.GetString() ?? string.Empty,
                IsRemoved = true
            };

        string? id = null;
        if (root.TryGetProperty("put", out var putElem))
            id = putElem.GetString();
        else if (root.TryGetProperty("id", out var idElem))
            id = idElem.GetString();

        if (id is null)
            return null;

        root.TryGetProperty("fields", out var fields);
        if (VespaJsonReflection.IsEnabled && model is null)
        {
            var doc = new VespaDocument<T>
            {
                FullId = id,
                Fields = fields.ValueKind == JsonValueKind.Undefined ? null : fields.Deserialize<T>(VespaJsonOptions.Default)
            };
            VespaIdInjector.Inject(doc);

            return doc;
        }

        return new VespaDocument<T> { FullId = id, Fields = model!.ReadFields(fields, id) };
    }

    /// <summary>
    /// Resolves the visit base path: <c>docid/</c> by default, or the
    /// <c>group/{group}</c>/<c>number/{number}</c> level when set on
    /// <see cref="VisitOptions"/> (mutually exclusive).
    /// </summary>
    private string VisitBasePath(string documentType, string? @namespace, VisitOptions? options) =>
        DocumentCollectionPath(documentType, @namespace, options?.Group, options?.Number, nameof(options));

    private static string BuildVisitUrl(
        string basePath,
        string? selection,
        string? cluster,
        VisitOptions? options,
        string? continuation,
        bool stream)
    {
        var queryParams = new List<(string Key, string? Value)>
        {
            (QueryParamCluster, cluster),
            (QueryParamSelection, selection)
        };
        if (options is not null)
            queryParams.AddRange(options.ToQueryParams(includeWantedDocumentCount: !stream));
        if (stream)
            queryParams.Add(("stream", "true"));
        queryParams.Add((QueryParamContinuation, continuation));

        return BuildUrl(basePath, null, [.. queryParams]);
    }

    [LoggerMessage(EventId = 106, Level = LogLevel.Warning, Message = "JSONL visit: {Message}")]
    static partial void LogVisitWarning(ILogger logger, string message);

    [LoggerMessage(EventId = 107, Level = LogLevel.Information, Message = "JSONL visit: {Message}")]
    static partial void LogVisitInformation(ILogger logger, string message);
}
