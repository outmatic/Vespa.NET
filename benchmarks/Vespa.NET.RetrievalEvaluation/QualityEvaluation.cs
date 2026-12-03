using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.VectorData;
using Vespa.Models;
using Vespa.NET.AgentFramework;
using Vespa.Search;
using Vespa.VectorData;

namespace Vespa.NET.RetrievalEvaluation;

internal static class QualityEvaluation
{
    internal static async Task RunAsync(IVespaClient client, EvaluationRun run, EvaluationProfiles? profiles, CancellationToken ct)
    {
        var options = run.Options;
        (string Name, RetrievalSettings? Preset)[] modes = profiles is null
            ? [("lexical", null), ("semantic", null), ("hybrid_normalized", null), ("hybrid_rrf", null)]
            : [.. profiles.Settings.Select(p => (p.Name, p))];
        var definition = profiles is null ? CollectionDefinition(run.Corpus.Documents[0].Vector.Length) : null;
        using var store = profiles is null ? CreateStore("hybrid_normalized") : null;
        using var rrfStore = profiles is null ? CreateStore("hybrid_rrf") : null;
        using var normalized = store?.BindCollection<string, EvaluationRecord>(EvaluationHit.DocumentType, definition);
        using var rrf = rrfStore?.BindCollection<string, EvaluationRecord>(EvaluationHit.DocumentType, definition);

        List<object> results = [];
        var random = new Random(1729);
        foreach (var query in run.Corpus.Queries)
        {
            var order = modes.ToArray();
            random.Shuffle(order);
            foreach (var (mode, preset) in order)
            {
                var start = Stopwatch.GetTimestamp();
                var collection = mode == "hybrid_rrf" ? rrf : normalized;
                var hits = preset is null
                    ? await SearchConnectorAsync(client.Search, mode, collection!, query, run, ct)
                    : await client.Search.SearchHitsAsync(run.CreateRequest(preset, query, 100, approximate: false), ct);
                var milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                run.ValidateHits(hits, query, 100);
                results.Add(new { queryId = query.Id, mode, milliseconds, hits });
            }
            var completed = results.Count / modes.Length;
            if (completed % 25 == 0 || completed == run.Corpus.Queries.Length)
                Console.WriteLine($"{completed}/{run.Corpus.Queries.Length}: {query.Id}");
        }
        await run.WriteReportAsync("results.json", new
        {
            run.DatasetSha256,
            run.CorpusSha256,
            run.SchemaSha256,
            backend = profiles is null ? "vectordata" : "native",
            configurations = profiles?.Settings ?? [],
            configurationSha256 = profiles?.Sha256,
            configurationSource = profiles?.Source,
            completedAtUtc = DateTimeOffset.UtcNow,
            options.K,
            options.Candidates,
            modes = modes.Select(m => m.Name),
            approximate = false,
            options.Endpoint,
            options.ServerLabel,
            runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            metadata = run.Corpus.Metadata,
            results
        }, ct);
        Console.WriteLine("Completed rankings: " + Path.GetFullPath(Path.Combine(options.Output, "results.json")));

        VespaVectorStore CreateStore(string profile) => new(client, new()
        {
            Namespace = EvaluationHit.DocumentType,
            RankProfile = "semantic",
            HybridRankProfile = profile,
            HybridVectorTargetHits = options.Candidates,
            HybridKeywordTargetHits = options.Candidates,
            Approximate = false,
            SummaryClass = "evaluation_data",
            SearchTimeout = TimeSpan.FromSeconds(60)
        });
    }

    private static async Task<List<EvaluationHit>> SearchConnectorAsync(ISearchOperations search, string mode,
        VespaVectorStoreCollection<string, EvaluationRecord> collection, EvaluationQuery query, EvaluationRun run, CancellationToken ct)
    {
        var runId = run.CorpusSha256;
        var k = run.Options.K;
        if (mode == "lexical")
        {
            var terms = string.Join(", ", query.Keywords.Select(term => "text contains " + JsonSerializer.Serialize(term)));

            return await search.SearchHitsAsync(new VespaSearchRequest
            {
                Yql = $"select documentid from sources {EvaluationHit.DocumentType} where (run_id contains \"{runId}\") and ({{totalTargetHits:{run.Options.Candidates}}}weakAnd({terms}))",
                Hits = k,
                Ranking = new() { Profile = "lexical" }
            }.WithTimeout(TimeSpan.FromSeconds(60)), ct);
        }
        var matches = mode == "semantic"
            ? collection.SearchAsync(query.Vector, k, new() { Filter = d => d.RunId == runId }, ct)
            : collection.HybridSearchAsync(query.Vector, query.Keywords, k, new() { Filter = d => d.RunId == runId }, ct);
        List<EvaluationHit> hits = [];
        await foreach (var hit in matches)
            hits.Add(new(hit.Record.Id, hit.Score ?? throw new InvalidOperationException("Missing score.")));

        return hits;
    }

    private static VectorStoreCollectionDefinition CollectionDefinition(int dimensions) => new()
    {
        Properties =
        [
            new VectorStoreKeyProperty(nameof(EvaluationRecord.Id), typeof(string)),
            new VectorStoreDataProperty(nameof(EvaluationRecord.RunId), typeof(string)) { StorageName = "run_id", IsIndexed = true },
            new VectorStoreDataProperty(nameof(EvaluationRecord.Text), typeof(string)) { StorageName = "text", IsFullTextIndexed = true },
            new VectorStoreVectorProperty(nameof(EvaluationRecord.Vector), typeof(ReadOnlyMemory<float>), dimensions)
            {
                StorageName = "embedding", DistanceFunction = DistanceFunction.CosineSimilarity
            }
        ]
    };
}
