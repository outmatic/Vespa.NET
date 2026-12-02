using System.Diagnostics;
using System.Text.Json;
using Vespa.NET.AgentFramework;

namespace Vespa.NET.RetrievalEvaluation;

internal static class LatencyEvaluation
{
    internal static async Task RunAsync(IVespaClient client, MeasurementRun run,
        RetrievalSettings[] configurations, string configurationHash, JsonElement configurationSource,
        CancellationToken ct)
    {
        var options = run.Options;
        var diagnosticQueries = run.Corpus.DiagnosticQueries(1, 5, 9);
        List<object> traces = [];
        foreach (var query in diagnosticQueries)
            foreach (var configuration in configurations)
            {
                var (_, _, trace) = await SearchAsync(configuration, query, profile: true);
                traces.Add(new { queryId = query.Id, mode = configuration.Name, words = query.WordCount, trace });
            }
        await run.WriteReportAsync("latency-traces.json", new
        {
            run.DatasetSha256,
            run.CorpusSha256,
            run.SchemaSha256,
            configurationSha256 = configurationHash,
            configurationSource,
            configurations,
            options.K,
            options.ServerLabel,
            runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            traces
        }, ct);
        if (options.TracesOnly)
            return;

        foreach (var configuration in configurations)
            for (var i = 0; i < options.Warmup; i++)
                await SearchAsync(configuration, run.Corpus.Queries[i % run.Corpus.Queries.Length]);
        List<object> results = [];
        var random = new Random(1729);
        for (var repeat = 0; repeat < options.Repeats; repeat++)
        {
            var queries = run.Corpus.Queries.ToArray();
            random.Shuffle(queries);
            for (var i = 0; i < queries.Length; i++)
            {
                var order = configurations.ToArray();
                random.Shuffle(order);
                foreach (var configuration in order)
                {
                    var (hits, milliseconds, _) = await SearchAsync(configuration, queries[i]);
                    results.Add(new { queryId = queries[i].Id, mode = configuration.Name, repeat, milliseconds, hits });
                }
                if ((i + 1) % 100 == 0 || i + 1 == queries.Length)
                    Console.WriteLine($"Latency repeat {repeat + 1}/{options.Repeats}: {i + 1}/{queries.Length} queries, every configuration.");
            }
        }
        await run.WriteReportAsync("latency-results.json", new
        {
            run.DatasetSha256,
            run.CorpusSha256,
            run.SchemaSha256,
            configurationSha256 = configurationHash,
            configurationSource,
            configurations,
            options.K,
            options.Repeats,
            options.Warmup,
            options.ServerLabel,
            completedAtUtc = DateTimeOffset.UtcNow,
            runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            note = "Warmed serial client latency, including native request/response processing and summaries, excluding embeddings. Query and configuration order shuffled seed 1729; traces excluded.",
            results
        }, ct);

        async Task<(List<EvaluationHit> Hits, double Milliseconds, object? Trace)> SearchAsync(RetrievalSettings configuration,
            EvaluationQuery query, bool profile = false)
        {
            var start = Stopwatch.GetTimestamp();
            var request = run.CreateRequest(configuration, query, 100, traceDepth: profile ? 8 : 0);
            var response = await client.Search.SearchWithFullCoverageAsync(request, ct);
            if (profile && response.Trace is null)
                throw new InvalidOperationException("The profiling request returned no trace.");
            var hits = run.ReadHits(response, query, 100);
            if (configuration.Mode == "semantic" && !configuration.Approximate && hits.Count != run.ExpectedExactHits(query, 100, run.Corpus.Documents.Length))
                throw new InvalidOperationException("Incomplete exact semantic result set.");

            return (hits, Stopwatch.GetElapsedTime(start).TotalMilliseconds, response.Trace);
        }
    }
}
