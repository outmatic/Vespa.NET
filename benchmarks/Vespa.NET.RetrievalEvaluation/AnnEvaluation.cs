using System.Diagnostics;
using Vespa.NET.AgentFramework;

namespace Vespa.NET.RetrievalEvaluation;

internal static class AnnEvaluation
{
    internal static async Task RunAsync(IVespaClient client, EvaluationRun run,
        EvaluationProfiles profiles,
        CancellationToken ct)
    {
        var options = run.Options;
        var selected = profiles.Settings.Where(c => c.Mode is "semantic" or "hybrid_normalized").ToArray();
        var eligibleCounts = options.Scopes.ToDictionary(scope => scope, run.CountDocuments);
        List<object> baselines = [];
        foreach (var configuration in options.TracesOnly ? [] : selected)
            foreach (var scope in options.Scopes)
                foreach (var query in run.Corpus.Queries)
                {
                    var (hits, _, _) = await SearchAsync(configuration, query, scope, null);
                    if (configuration.Mode == "semantic" && hits.Count != run.ExpectedExactHits(query, scope, eligibleCounts[scope]))
                        throw new InvalidOperationException("The exact baseline returned fewer hits than the eligible corpus requires.");
                    baselines.Add(new { mode = configuration.Name, scopePercent = scope, queryId = query.Id, hits });
                }
        if (!options.TracesOnly)
            Console.WriteLine("Exact baselines ready for all query/filter pairs.");
        var cases = (from configuration in selected
                     from scope in options.Scopes
                     from explore in options.Explorations.Select(e => (int?)e).Prepend(null)
                     select (configuration, scope, explore)).ToArray();
        new Random(1729).Shuffle(cases);
        List<object> results = [];
        List<object> traces = [];
        foreach (var (configuration, scope, explore) in cases)
        {
            var approximate = explore is not null;
            for (var i = 0; i < (options.TracesOnly ? 0 : options.Warmup); i++)
                await SearchAsync(configuration, run.Corpus.Queries[i % run.Corpus.Queries.Length], scope, explore);
            for (var repeat = 0; repeat < (options.TracesOnly ? 0 : options.Repeats); repeat++)
                foreach (var query in run.Corpus.Queries)
                {
                    var (hits, milliseconds, _) = await SearchAsync(configuration, query, scope, explore);
                    results.Add(new
                    {
                        mode = configuration.Name,
                        scopePercent = scope,
                        approximate,
                        explore,
                        repeat,
                        queryId = query.Id,
                        milliseconds,
                        hits
                    });
                }
            // Profiling requests are separate from latency measurements and excluded from them.
            if (approximate)
            {
                var (_, _, trace) = await SearchAsync(configuration, run.Corpus.Queries[0], scope, explore, trace: true);
                traces.Add(new { mode = configuration.Name, scopePercent = scope, explore, trace });
            }
            Console.WriteLine($"ANN: {configuration.Name}, scope={scope}, explore={explore?.ToString() ?? "exact"}: complete.");
        }
        await run.WriteReportAsync(options.TracesOnly ? "ann-traces.json" : "ann-results.json", new
        {
            run.DatasetSha256,
            run.CorpusSha256,
            completedAtUtc = DateTimeOffset.UtcNow,
            options.K,
            options.Scopes,
            options.Explorations,
            options.Repeats,
            options.Warmup,
            configurations = selected,
            baselines,
            results,
            traces,
            bucketDefinition = "first four SHA-256(id) bytes as unsigned big-endian integer, modulo 100",
            options.ServerLabel,
            run.SchemaSha256,
            runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            note = "approximate=true requests ANN; selective filters can cause Vespa to use exact search. Inspect recorded query traces."
        }, ct);

        async Task<(List<EvaluationHit> Hits, double Milliseconds, object? Trace)> SearchAsync(RetrievalSettings configuration,
            EvaluationQuery query, int scope, int? exploration, bool trace = false)
        {
            var settings = configuration with { HnswExploreAdditionalHits = exploration };
            var request = run.CreateRequest(settings, query, scope, traceDepth: trace ? 4 : 0, approximate: exploration is not null);
            var start = Stopwatch.GetTimestamp();
            var response = await client.Search.SearchWithFullCoverageAsync(request, ct);
            var hits = run.ReadHits(response, query, scope);

            return (hits, Stopwatch.GetElapsedTime(start).TotalMilliseconds, response.Trace);
        }
    }
}
