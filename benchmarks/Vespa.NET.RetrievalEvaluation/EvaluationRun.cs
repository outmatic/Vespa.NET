using System.Text.Json;
using Vespa.Models;
using Vespa.NET.AgentFramework;
using Vespa.Search;

namespace Vespa.NET.RetrievalEvaluation;

internal sealed record EvaluationRun(EvaluationCorpus Corpus, string CorpusSha256, string DatasetSha256,
    string SchemaSha256, EvaluationOptions Options)
{
    // Quality and latency use the full corpus. Only the filtered studies need bucket hashes.
    private readonly Dictionary<string, int> _buckets = Corpus.Documents.ToDictionary(d => d.Id,
        d => Options.Study is EvaluationStudy.Ann or EvaluationStudy.Load ? EvaluationScope.Bucket(d.Id) : 0, StringComparer.Ordinal);

    internal async Task WriteReportAsync(string name, object report, CancellationToken ct)
    {
        var path = Path.Combine(Options.Output, name);
        var temporary = Path.Combine(Options.Output, Path.GetRandomFileName());
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        try
        {
            await using (stream)
                await JsonSerializer.SerializeAsync(stream, report, EvaluationCorpus.Json, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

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
        var hits = response.Root.Children.Select(EvaluationHit.From).ToList();
        ValidateHits(hits, query, scope);

        return hits;
    }

    internal void ValidateHits(List<EvaluationHit> hits, EvaluationQuery query, int scope)
    {
        if (hits.Count > Options.K)
            throw new InvalidOperationException("Duplicate or excess search results.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hit in hits)
        {
            if (!_buckets.TryGetValue(hit.Id, out var bucket) || bucket >= scope || hit.Id == query.ExcludeDocumentId || !double.IsFinite(hit.Score))
                throw new InvalidOperationException("A result violated corpus, scope, exclusion or score constraints.");
            if (!ids.Add(hit.Id))
                throw new InvalidOperationException("Duplicate or excess search results.");
        }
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
        if (!HasFullCoverage(response.Root.Coverage))
            throw new InvalidOperationException("Vespa did not report complete search coverage.");

        if (request.TraceLevel > 0 && response.Trace is null)
            throw new InvalidOperationException("The profiling request returned no trace.");

        return response;
    }

    internal static bool HasFullCoverage(Coverage? coverage) => coverage is
    {
        Full: true,
        Degraded: null or { Timeout: false, AdaptiveTimeout: false, AnnTimeout: false, MatchPhase: false, NonIdealState: false }
    };
}
