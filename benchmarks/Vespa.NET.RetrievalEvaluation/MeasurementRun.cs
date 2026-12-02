using System.Text.Json;
using Vespa.Models;
using Vespa.NET.AgentFramework;
using Vespa.Search;

namespace Vespa.NET.RetrievalEvaluation;

internal sealed record MeasurementRun(EvaluationCorpus Corpus, string CorpusSha256, string DatasetSha256,
    string SchemaSha256, EvaluationOptions Options)
{
    // Latency uses the full corpus. Only filtered studies need to hash IDs into the 100 buckets.
    private readonly Dictionary<string, int> _buckets = Corpus.Documents.ToDictionary(d => d.Id,
        d => Options.Study == EvaluationStudy.Latency ? 0 : EvaluationScope.Bucket(d.Id), StringComparer.Ordinal);

    internal Task WriteReportAsync(string name, object report, CancellationToken ct) =>
        File.WriteAllTextAsync(Path.Combine(Options.Output, name), JsonSerializer.Serialize(report, EvaluationCorpus.Json), ct);

    internal int CountDocuments(int scope) => _buckets.Values.Count(bucket => bucket < scope);

    internal int ExpectedExactHits(EvaluationQuery query, int scope, int scopeCount)
    {
        var excluded = query.ExcludeDocumentId is { } id && _buckets[id] < scope;

        return Math.Min(Options.K, excluded ? scopeCount - 1 : scopeCount);
    }

    internal VespaSearchRequest CreateRequest(RetrievalSettings settings, EvaluationQuery query, int scope,
        int traceDepth = 0, bool? approximate = null)
    {
        var request = NativeRetrieval.CreateRequest(query.Text, query.Vector, EvaluationHit.DocumentType,
            EvaluationScope.Filter(CorpusSha256, scope, query), settings, Options.K, approximate);

        return traceDepth == 0 ? request : request with
        {
            TraceLevel = 3,
            TraceExplainLevel = 2,
            TraceProfileDepth = traceDepth,
            TraceQuery = false
        };
    }

    internal List<EvaluationHit> ReadHits(VespaSearchResponse<Dictionary<string, JsonElement>> response, EvaluationQuery query, int scope)
    {
        List<EvaluationHit> hits = [];
        foreach (var child in response.Root.Children)
        {
            var hit = EvaluationHit.From(child);
            if (!_buckets.TryGetValue(hit.Id, out var bucket) || bucket >= scope || hit.Id == query.ExcludeDocumentId || !double.IsFinite(hit.Score))
                throw new InvalidOperationException("A result violated corpus, scope, exclusion or score constraints.");
            hits.Add(hit);
        }
        if (hits.Count > Options.K || hits.Select(h => h.Id).Distinct(StringComparer.Ordinal).Count() != hits.Count)
            throw new InvalidOperationException("Duplicate or excess search results.");

        return hits;
    }
}

internal sealed record EvaluationHit(string Id, double Score)
{
    internal const string DocumentType = "retrieval_evaluation";

    internal static EvaluationHit From(SearchHit<Dictionary<string, JsonElement>> hit)
    {
        if (!VespaDocumentId.TryParse(hit.FullId, out var id) || id.Namespace != DocumentType || id.DocumentType != DocumentType)
            throw new InvalidOperationException("Unexpected result identity.");

        return new EvaluationHit(id.UserSpecified, hit.Relevance);
    }
}

internal static class EvaluationSearch
{
    internal static async Task<List<EvaluationHit>> SearchHitsAsync(
        this ISearchOperations search, VespaSearchRequest request, CancellationToken ct)
    {
        var response = await search.SearchWithFullCoverageAsync(request, ct);

        return response.Root.Children.Select(EvaluationHit.From).ToList();
    }

    internal static async Task<VespaSearchResponse<Dictionary<string, JsonElement>>> SearchWithFullCoverageAsync(
        this ISearchOperations search, VespaSearchRequest request, CancellationToken ct)
    {
        var response = await search.SearchAsync<Dictionary<string, JsonElement>>(request, ct);
        if (response.Root.Errors is { Count: > 0 } errors)
            throw new InvalidOperationException(string.Join("; ", errors.Select(e => e.Message)));
        if (response.Root.Coverage is not { Full: true })
            throw new InvalidOperationException("Vespa did not report complete search coverage.");

        return response;
    }
}
