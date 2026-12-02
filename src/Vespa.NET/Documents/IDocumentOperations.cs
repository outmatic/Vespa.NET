using Vespa.Models;

namespace Vespa.Documents;

/// <summary>
/// Interface for document CRUD operations
/// </summary>
public interface IDocumentOperations
{
    /// <summary>
    /// Insert or replace a document.
    /// </summary>
    /// <param name="documentId">Bare user-specified ID or full Vespa document ID
    /// (<c>id:ns:type:kv:user</c>). Full IDs are parsed structurally: <c>g=</c>/<c>n=</c>
    /// location selectors route to the group/number path levels, and a namespace or
    /// document type mismatch with the operation's target throws <see cref="ArgumentException"/>.</param>
    /// <param name="document">The document fields.</param>
    /// <param name="documentType">Document type (schema name).</param>
    /// <param name="namespace">Vespa namespace; falls back to <c>VespaClientOptions.DefaultNamespace</c>.</param>
    /// <param name="condition">Optional test-and-set condition (HTTP 412 → <c>VespaConditionNotMetException</c>).</param>
    /// <param name="create">When <see langword="true"/> together with <paramref name="condition"/>,
    /// the put applies even when the document does not exist (conditional put with create,
    /// Vespa ≥ 8.178). Maps to the <c>create</c> query parameter.</param>
    /// <param name="requestOptions">Optional Vespa-level parameters.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    Task<VespaResponse> PutAsync<T>(
        string documentId,
        T document,
        string documentType,
        string? @namespace = null,
        string? condition = null,
        bool create = false,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    ) where T : class;

    /// <summary>
    /// Get a document by ID. Full Vespa document IDs are routed structurally
    /// (see <see cref="PutAsync{T}"/>). Set <c>DocumentRequestOptions.Cluster</c> to
    /// target a specific content cluster.
    /// </summary>
    Task<VespaDocument<T>?> GetAsync<T>(
        string documentId,
        string documentType,
        string? @namespace = null,
        string? fieldSet = null,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    ) where T : class;

    /// <summary>
    /// Delete a document by ID
    /// </summary>
    Task<VespaResponse> DeleteAsync(
        string documentId,
        string documentType,
        string? @namespace = null,
        string? condition = null,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Partial update using field-level operations (assign, increment, add, etc.)
    /// </summary>
    Task<VespaResponse> UpdateFieldsAsync(
        string documentId,
        Dictionary<string, FieldOperation> fieldOperations,
        string documentType,
        string? @namespace = null,
        bool createIfMissing = false,
        string? condition = null,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Get a document addressed by string group name and local document ID.
    /// Maps to <c>GET /document/v1/{namespace}/{type}/group/{group}/{lid}</c>.
    /// <para>Group/number addressing is primarily meaningful for document types in
    /// <c>streaming</c> or <c>store-only</c> mode; in <c>index</c> mode Vespa computes
    /// bucket placement automatically regardless of this addressing.</para>
    /// </summary>
    Task<VespaDocument<T>?> GetByGroupAsync<T>(
        string group,
        string localId,
        string documentType,
        string? @namespace = null,
        string? fieldSet = null,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    ) where T : class;

    /// <summary>
    /// Get a document addressed by integer number bucket and local document ID.
    /// Maps to <c>GET /document/v1/{namespace}/{type}/number/{number}/{lid}</c>.
    /// <para>See <see cref="GetByGroupAsync{T}"/> for applicability notes.</para>
    /// </summary>
    Task<VespaDocument<T>?> GetByNumberAsync<T>(
        long number,
        string localId,
        string documentType,
        string? @namespace = null,
        string? fieldSet = null,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    ) where T : class;

    /// <summary>
    /// Put a document addressed by string group name and local document ID.
    /// Maps to <c>POST /document/v1/{namespace}/{type}/group/{group}/{lid}</c>.
    /// <paramref name="create"/> enables conditional put with create (see <see cref="PutAsync{T}"/>).
    /// See <see cref="GetByGroupAsync{T}"/> for applicability notes.
    /// </summary>
    Task<VespaResponse> PutByGroupAsync<T>(
        string group,
        string localId,
        T document,
        string documentType,
        string? @namespace = null,
        string? condition = null,
        bool create = false,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    ) where T : class;

    /// <summary>
    /// Put a document addressed by integer number bucket and local document ID.
    /// Maps to <c>POST /document/v1/{namespace}/{type}/number/{number}/{lid}</c>.
    /// <paramref name="create"/> enables conditional put with create (see <see cref="PutAsync{T}"/>).
    /// </summary>
    Task<VespaResponse> PutByNumberAsync<T>(
        long number,
        string localId,
        T document,
        string documentType,
        string? @namespace = null,
        string? condition = null,
        bool create = false,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    ) where T : class;

    /// <summary>
    /// Field-level partial update of a document addressed by string group name and local document ID.
    /// </summary>
    Task<VespaResponse> UpdateFieldsByGroupAsync(
        string group,
        string localId,
        Dictionary<string, FieldOperation> fieldOperations,
        string documentType,
        string? @namespace = null,
        bool createIfMissing = false,
        string? condition = null,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Field-level partial update of a document addressed by integer number bucket and local document ID.
    /// </summary>
    Task<VespaResponse> UpdateFieldsByNumberAsync(
        long number,
        string localId,
        Dictionary<string, FieldOperation> fieldOperations,
        string documentType,
        string? @namespace = null,
        bool createIfMissing = false,
        string? condition = null,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Delete a document addressed by string group name and local document ID.
    /// Maps to <c>DELETE /document/v1/{namespace}/{type}/group/{group}/{lid}</c>.
    /// </summary>
    Task<VespaResponse> DeleteByGroupAsync(
        string group,
        string localId,
        string documentType,
        string? @namespace = null,
        string? condition = null,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Delete a document addressed by integer number bucket and local document ID.
    /// Maps to <c>DELETE /document/v1/{namespace}/{type}/number/{number}/{lid}</c>.
    /// </summary>
    Task<VespaResponse> DeleteByNumberAsync(
        long number,
        string localId,
        string documentType,
        string? @namespace = null,
        string? condition = null,
        DocumentRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Update all documents matching a selection expression (no docId required).
    /// Maps to <c>PUT /document/v1/{namespace}/{type}/docid/?selection=expr&amp;cluster=…</c>.
    /// Supply the content cluster in <paramref name="cluster"/>.
    /// Vespa processes selection ops in time-bounded chunks and returns a <c>continuation</c>
    /// token; this method automatically loops until all chunks are processed, summing
    /// <c>documentCount</c> into <see cref="VespaResponse.DocumentCount"/>.
    /// </summary>
    Task<VespaResponse> UpdateBySelectionAsync(
        string selection,
        Dictionary<string, FieldOperation> fieldOperations,
        string documentType,
        string? @namespace = null,
        string? cluster = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Delete all documents matching a selection expression (no docId required).
    /// Maps to <c>DELETE /document/v1/{namespace}/{type}/docid/?selection=expr&amp;cluster=…</c>.
    /// Supply the content cluster in <paramref name="cluster"/>.
    /// Loops internally on <c>continuation</c> tokens until all chunks are processed.
    /// </summary>
    Task<VespaResponse> DeleteBySelectionAsync(
        string selection,
        string documentType,
        string? @namespace = null,
        string? cluster = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Copy all documents matching a selection expression from <paramref name="cluster"/> to
    /// <paramref name="destinationCluster"/>. Maps to
    /// <c>POST /document/v1/{namespace}/{type}/docid/?selection=expr&amp;cluster=src&amp;destinationCluster=dst</c>.
    /// Loops internally on <c>continuation</c> tokens until all chunks are processed.
    /// </summary>
    /// <param name="selection">Vespa selection expression (e.g. <c>music.year &lt; 2000</c>).</param>
    /// <param name="documentType">Document type (schema name).</param>
    /// <param name="cluster">Source content cluster to read from.</param>
    /// <param name="destinationCluster">Destination content cluster to write to.</param>
    /// <param name="namespace">Vespa namespace; falls back to <c>VespaClientOptions.DefaultNamespace</c>.</param>
    /// <param name="requestOptions">Optional Vespa-level parameters (<c>timeChunk</c>, <c>bucketSpace</c>, <c>timeout</c>, <c>tracelevel</c>).</param>
    /// <param name="cancellationToken">Cancels the operation and propagates <see cref="OperationCanceledException"/>.</param>
    Task<VespaResponse> CopyBySelectionAsync(
        string selection,
        string documentType,
        string cluster,
        string destinationCluster,
        string? @namespace = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Single-chunk variant of <see cref="UpdateBySelectionAsync"/> for crash-safe manual pagination.
    /// Supply the content cluster in <paramref name="cluster"/>.
    /// Performs one HTTP call and returns <see cref="SelectionPageResult"/>; pass
    /// <see cref="SelectionPageResult.Continuation"/> back in the next call to resume.
    /// </summary>
    Task<SelectionPageResult> UpdateBySelectionPageAsync(
        string selection,
        Dictionary<string, FieldOperation> fieldOperations,
        string documentType,
        string? @namespace = null,
        string? cluster = null,
        string? continuation = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Single-chunk variant of <see cref="DeleteBySelectionAsync"/> for crash-safe manual pagination.
    /// Supply the content cluster in <paramref name="cluster"/>.
    /// </summary>
    Task<SelectionPageResult> DeleteBySelectionPageAsync(
        string selection,
        string documentType,
        string? @namespace = null,
        string? cluster = null,
        string? continuation = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Single-chunk variant of <see cref="CopyBySelectionAsync"/> for crash-safe manual pagination.
    /// </summary>
    Task<SelectionPageResult> CopyBySelectionPageAsync(
        string selection,
        string documentType,
        string cluster,
        string destinationCluster,
        string? @namespace = null,
        string? continuation = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>Deletes matching documents across namespaces and document types in the specified cluster, following continuation tokens.</summary>
    Task<VespaResponse> DeleteAllBySelectionAsync(
        string selection,
        string cluster,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This document operations implementation does not support root-level selection deletes.");

    /// <summary>Deletes one root-level selection chunk and returns its count and continuation token.</summary>
    Task<SelectionPageResult> DeleteAllBySelectionPageAsync(
        string selection,
        string cluster,
        string? continuation = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This document operations implementation does not support root-level selection deletes.");

    /// <summary>Copies matching documents across namespaces and document types between content clusters, following continuation tokens.</summary>
    Task<VespaResponse> CopyAllBySelectionAsync(
        string selection,
        string cluster,
        string destinationCluster,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This document operations implementation does not support root-level selection copies.");

    /// <summary>Copies one root-level selection chunk and returns its count and continuation token.</summary>
    Task<SelectionPageResult> CopyAllBySelectionPageAsync(
        string selection,
        string cluster,
        string destinationCluster,
        string? continuation = null,
        SelectionRequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This document operations implementation does not support root-level selection copies.");

    /// <summary>
    /// Iterate over all documents using JSONL streaming (<c>stream=true</c>,
    /// <c>Accept: application/jsonl</c>). More efficient than <see cref="VisitAsync{T}"/>
    /// for large result sets as it streams one document per line without accumulating
    /// full pages in memory. Requires Vespa ≥ 8.593 (older versions answer with plain
    /// JSON, which raises a <c>VespaException</c>).
    /// <para>If a chunk ends with a continuation token (e.g. after a server-side visit
    /// timeout), the client resumes automatically until the final continuation reports
    /// completion; server-reported <c>message</c> errors surface as <c>VespaException</c>.</para>
    /// <para><c>VisitOptions.WantedDocumentCount</c> is not sent on this path —
    /// streaming makes it redundant.</para>
    /// </summary>
    IAsyncEnumerable<VespaDocument<T>> VisitJsonlAsync<T>(
        string documentType,
        string? selection = null,
        string? cluster = null,
        string? @namespace = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default
    ) where T : class;

    /// <summary>Streams documents and intermediate checkpoints for a JSONL visit.</summary>
    /// <remarks>Pass a saved token as <paramref name="continuation"/> with the same target, selection and visit options.</remarks>
    IAsyncEnumerable<VisitJsonlEvent<T>> VisitJsonlEventsAsync<T>(
        string documentType,
        string? selection = null,
        string? cluster = null,
        string? @namespace = null,
        string? continuation = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class =>
        throw new NotSupportedException("This document operations implementation does not support JSONL visit checkpoints.");

    /// <summary>
    /// Visit a single page of documents. Makes one HTTP request without following
    /// continuation tokens. Persist the returned token after processing the page,
    /// then pass it as <paramref name="continuation"/> to resume with the same
    /// document type, namespace, selection, cluster and visit options.
    /// An empty page may still have a continuation token.
    /// </summary>
    /// <exception cref="NotSupportedException">A custom implementation does not support manual visit pages.</exception>
    Task<VespaVisitResponse<T>> VisitPageAsync<T>(
        string documentType,
        string? selection = null,
        string? cluster = null,
        string? @namespace = null,
        string? continuation = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default
    ) where T : class => throw new NotSupportedException("This document operations implementation does not support manual visit pages.");

    /// <summary>
    /// Visit a single page across all namespaces and document types in a cluster.
    /// The cluster is mandatory. Pass the returned continuation token back with
    /// the same selection and visit options to resume.
    /// Group/number addressing is not supported at this root level.
    /// </summary>
    /// <exception cref="NotSupportedException">A custom implementation does not support manual visit pages.</exception>
    Task<VespaVisitResponse<T>> VisitAllPageAsync<T>(
        string cluster,
        string? selection = null,
        string? continuation = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default
    ) where T : class => throw new NotSupportedException("This document operations implementation does not support manual visit pages.");

    /// <summary>
    /// Iterate over all documents matching an optional selection, following
    /// continuation tokens page by page. Use <see cref="VisitOptions.Group"/> /
    /// <see cref="VisitOptions.Number"/> to visit a single group/number bucket.
    /// </summary>
    IAsyncEnumerable<VespaDocument<T>> VisitAsync<T>(
        string documentType,
        string? selection = null,
        string? cluster = null,
        string? @namespace = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default
    ) where T : class;

    /// <summary>
    /// Iterate over all documents across all namespaces and document types stored in
    /// <paramref name="cluster"/> (root-level visiting, <c>GET /document/v1/</c>).
    /// The cluster is mandatory at this level. <see cref="VisitOptions.Group"/> /
    /// <see cref="VisitOptions.Number"/> are not supported here.
    /// </summary>
    IAsyncEnumerable<VespaDocument<T>> VisitAllAsync<T>(
        string cluster,
        string? selection = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default
    ) where T : class;

    /// <summary>Streams a root-level visit in JSONL across namespaces and document types in the specified cluster.</summary>
    /// <remarks>Requires Vespa 8.593 or newer. Use a result type compatible with the fields of the selected documents.</remarks>
    IAsyncEnumerable<VespaDocument<T>> VisitAllJsonlAsync<T>(
        string cluster,
        string? selection = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class =>
        throw new NotSupportedException("This document operations implementation does not support root-level JSONL visits.");

    /// <summary>Streams documents and intermediate checkpoints for a root-level JSONL visit.</summary>
    /// <remarks>Pass a saved token as <paramref name="continuation"/> with the same cluster, selection and visit options.</remarks>
    IAsyncEnumerable<VisitJsonlEvent<T>> VisitAllJsonlEventsAsync<T>(
        string cluster,
        string? selection = null,
        string? continuation = null,
        VisitOptions? options = null,
        CancellationToken cancellationToken = default) where T : class =>
        throw new NotSupportedException("This document operations implementation does not support JSONL visit checkpoints.");
}
