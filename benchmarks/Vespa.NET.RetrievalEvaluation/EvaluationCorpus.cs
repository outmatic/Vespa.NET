using System.Text.Json;

namespace Vespa.NET.RetrievalEvaluation;

internal sealed record EvaluationCorpus(EvaluationDocument[] Documents, EvaluationQuery[] Queries, JsonElement Metadata)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // Fixed word-count deciles keep profiling independent of relevance and measured latency.
    internal EvaluationQuery[] DiagnosticQueries(params int[] deciles)
    {
        var ordered = Queries.OrderBy(q => q.WordCount).ThenBy(q => q.Id, StringComparer.Ordinal).ToArray();

        return deciles.Select(d => ordered[(int)((long)ordered.Length * d / 10)]).DistinctBy(q => q.Id).ToArray();
    }

    internal int Validate(bool native)
    {
        if (Documents is not { Length: > 0 } || Queries is not { Length: > 0 })
            throw new ArgumentException("Supply a nonempty document corpus and judged queries.");
        if (Metadata.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Supply dataset metadata describing its source and embeddings.");
        if (Documents[0] is not { Vector: { Length: > 0 } firstVector })
            throw new ArgumentException("Supply real, nonempty document and query embeddings.");

        var dimensions = firstVector.Length;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var empty = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in Documents)
        {
            ArgumentNullException.ThrowIfNull(document);
            ArgumentException.ThrowIfNullOrWhiteSpace(document.Id);
            if (!ids.Add(document.Id))
                throw new ArgumentException($"Duplicate document ID '{document.Id}'.");
            if (native && (document.Title is null || document.Body is null))
                throw new ArgumentException($"Native multi-field evaluation needs separate title and body fields for '{document.Id}'.");
            ArgumentNullException.ThrowIfNull(document.Text);
            ValidateVector(document.Vector);
            if (string.IsNullOrWhiteSpace(document.Text))
                empty.Add(document.Id);
        }
        RequireDeclaredIds(empty, "emptyDocumentIds", "Empty source documents must be explicitly recorded and retained.");

        var queryIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var query in Queries)
        {
            ArgumentNullException.ThrowIfNull(query);
            ArgumentException.ThrowIfNullOrWhiteSpace(query.Id);
            if (!queryIds.Add(query.Id))
                throw new ArgumentException($"Duplicate query ID '{query.Id}'.");
            ArgumentException.ThrowIfNullOrWhiteSpace(query.Text);
            if (query.Keywords is not { Length: > 0 } || query.Keywords.Any(string.IsNullOrWhiteSpace) ||
                query.Relevance is null || !query.Relevance.Values.Any(grade => grade > 0) ||
                query.Relevance.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value is < 0 or > 3))
                throw new ArgumentException("Each query needs keywords and judgments (0–3), including a positive judgment.");
            if (!native && query.ExcludeDocumentId is not null)
                throw new ArgumentException("Identical-ID exclusion requires the native evaluation backend.");
            if (query.ExcludeDocumentId is { } excluded &&
                (excluded != query.Id || !ids.Contains(excluded) || query.Relevance.GetValueOrDefault(excluded) > 0))
                throw new ArgumentException("Only an existing, nonrelevant document with the identical query ID may be excluded.");
            ValidateVector(query.Vector);
        }
        var unavailable = Queries.SelectMany(q => q.Relevance.Keys).Where(id => !ids.Contains(id)).ToHashSet(StringComparer.Ordinal);
        RequireDeclaredIds(unavailable, "unavailableJudgedDocumentIds", "Unavailable judged IDs must be explicitly recorded; retain all queries and judgments.");

        return dimensions;

        void ValidateVector(float[]? vector)
        {
            if (vector is null || vector.Length != dimensions || vector.Any(v => !float.IsFinite(v)) || !vector.Any(v => v != 0))
                throw new ArgumentException("All embeddings must be finite, nonzero, and have the same dimensions.");
        }
    }

    private void RequireDeclaredIds(HashSet<string> actual, string property, string error)
    {
        var declared = Metadata.TryGetProperty(property, out var value) ? value.Deserialize<string[]>(Json) : null;
        if (!actual.SetEquals(declared ?? []))
            throw new ArgumentException(error);
    }
}

internal sealed record EvaluationDocument(string Id, string Text, float[] Vector, string? Title = null, string? Body = null);
internal sealed record EvaluationQuery(string Id, string Text, string[] Keywords, float[] Vector, Dictionary<string, int> Relevance,
    string? ExcludeDocumentId = null)
{
    internal int WordCount => Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}

internal sealed class EvaluationRecord
{
    public string Id { get; set; } = "";

    public string RunId { get; set; } = "";

    public string Text { get; set; } = "";

    public ReadOnlyMemory<float> Vector { get; set; }
}
