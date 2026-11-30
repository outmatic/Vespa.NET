using System.Globalization;

namespace Vespa.Models;

/// <summary>
/// Optional parameters for selection-based document operations
/// (<c>UpdateBySelectionAsync</c>, <c>DeleteBySelectionAsync</c>, <c>CopyBySelectionAsync</c>)
/// that map to Vespa query parameters on <c>/document/v1</c>.
/// </summary>
public sealed record SelectionRequestOptions
{
    /// <summary>
    /// Target processing time per chunk before Vespa returns a continuation token.
    /// Maps to the <c>timeChunk</c> query parameter (Vespa default: 60s).
    /// </summary>
    public TimeSpan? TimeChunk { get; init; }

    /// <summary>
    /// Bucket space for the operation (e.g. <c>default</c>, <c>global</c>).
    /// Maps to the <c>bucketSpace</c> query parameter.
    /// </summary>
    public string? BucketSpace { get; init; }

    /// <summary>Restricts the operation to a string group on a streaming or store-only document type.</summary>
    /// <remarks>Mutually exclusive with <see cref="Number"/>. Root operations have no group path.</remarks>
    public string? Group { get; init; }

    /// <summary>Restricts the operation to a numeric group on a streaming or store-only document type.</summary>
    /// <remarks>Mutually exclusive with <see cref="Group"/>. Root operations have no number path.</remarks>
    public long? Number { get; init; }

    /// <summary>
    /// Per-request timeout applied as a Vespa query parameter (distinct from the
    /// HTTP client timeout). Maps to the <c>timeout</c> query parameter
    /// (value serialized as <c>{ms}ms</c>).
    /// </summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>
    /// Diagnostic trace level (0-9). Maps to the <c>tracelevel</c> query parameter.
    /// </summary>
    public int? TraceLevel { get; init; }

    /// <summary>
    /// Builds query parameter tuples for use in URL construction.
    /// Group and number are URL path segments. Selection operations manage continuation separately.
    /// </summary>
    public IEnumerable<(string Key, string? Value)> ToQueryParams()
    {
        if (TimeChunk.HasValue)
            yield return ("timeChunk", VespaQueryValues.ToMilliseconds(TimeChunk.Value));
        if (BucketSpace is not null)
            yield return ("bucketSpace", BucketSpace);
        if (Timeout.HasValue)
            yield return ("timeout", VespaQueryValues.ToMilliseconds(Timeout.Value));
        if (TraceLevel.HasValue)
            yield return ("tracelevel", TraceLevel.Value.ToString(CultureInfo.InvariantCulture));
    }
}
