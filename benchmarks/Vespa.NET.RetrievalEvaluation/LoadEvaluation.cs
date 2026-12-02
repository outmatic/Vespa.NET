using System.Diagnostics;
using System.Text.Json;
using Vespa.Models;
using Vespa.NET.AgentFramework;

namespace Vespa.NET.RetrievalEvaluation;

internal static class LoadEvaluation
{
    internal static async Task RunAsync(IVespaClient client, MeasurementRun run,
        RetrievalSettings[] configurations, int[] scopes, int[] concurrencies, string configurationHash,
        JsonElement configurationSource, CancellationToken ct)
    {
        var options = run.Options;
        var diagnostic = run.Corpus.DiagnosticQueries(5, 9);
        List<object> traces = [];
        foreach (var configuration in configurations)
            foreach (var scope in scopes)
                foreach (var query in diagnostic)
                {
                    var (result, trace) = await SearchAsync(configuration, query, scope, profile: true);
                    if (!result.Success || trace is null)
                        throw new InvalidOperationException("Profiling failed: " + result.Error);
                    traces.Add(new { mode = configuration.Name, scopePercent = scope, queryId = query.Id, trace });
                }
        await run.WriteReportAsync("load-traces.json", new
        {
            run.DatasetSha256,
            run.SchemaSha256,
            configurationSha256 = configurationHash,
            configurations,
            scopes,
            options.K,
            traces,
            options.ServerLabel
        }, ct);
        if (options.TracesOnly)
            return;

        List<(EvaluationQuery Query, int Repeat)> jobs = [];
        var random = new Random(1729);
        for (var repeat = 0; repeat < options.Repeats; repeat++)
        {
            var queries = run.Corpus.Queries.ToArray();
            random.Shuffle(queries);
            jobs.AddRange(queries.Select(q => (q, repeat)));
        }
        var scenarios = (from configuration in configurations
                         from scope in scopes
                         from concurrency in concurrencies
                         select (configuration, scope, concurrency)).ToArray();
        new Random(1730).Shuffle(scenarios);
        List<object> results = [];
        List<object> cases = [];
        foreach (var (configuration, scope, concurrency) in scenarios)
        {
            var parallelOptions = new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = ct };
            var warmupFailures = 0;
            await Parallel.ForEachAsync(Enumerable.Range(0, options.Warmup), parallelOptions, async (index, _) =>
            {
                var (result, _) = await SearchAsync(configuration, jobs[index % jobs.Count].Query, scope);
                if (!result.Success)
                    Interlocked.Increment(ref warmupFailures);
            });
            var measurements = new Attempt[jobs.Count];
            var started = Stopwatch.GetTimestamp();
            await Parallel.ForEachAsync(Enumerable.Range(0, jobs.Count), parallelOptions, async (index, _) =>
            {
                var (attempt, _) = await SearchAsync(configuration, jobs[index].Query, scope);
                measurements[index] = attempt;
            });
            var elapsedMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            for (var index = 0; index < jobs.Count; index++)
            {
                var attempt = measurements[index];
                results.Add(new
                {
                    mode = configuration.Name,
                    scopePercent = scope,
                    concurrency,
                    queryId = jobs[index].Query.Id,
                    repeat = jobs[index].Repeat,
                    attempt.Success,
                    attempt.ErrorCode,
                    attempt.Error,
                    attempt.Milliseconds,
                    attempt.Hits
                });
            }
            var failures = measurements.Count(m => !m.Success);
            cases.Add(new
            {
                mode = configuration.Name,
                scopePercent = scope,
                concurrency,
                elapsedMilliseconds,
                attempts = jobs.Count,
                successful = jobs.Count - failures,
                warmupFailures
            });
            Console.WriteLine($"Load: {configuration.Name}, scope={scope}, concurrency={concurrency}: {jobs.Count} attempts, {failures} failures.");
        }
        await run.WriteReportAsync("load-results.json", new
        {
            run.DatasetSha256,
            run.CorpusSha256,
            run.SchemaSha256,
            configurationSha256 = configurationHash,
            configurationSource,
            configurations,
            scopes,
            concurrencies,
            options.K,
            options.Repeats,
            options.Warmup,
            options.ServerLabel,
            runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            completedAtUtc = DateTimeOffset.UtcNow,
            cases,
            results,
            note = "Closed-loop active-request concurrency; no fixed arrival rate or external queue. Timers include native request construction, summaries and response validation, excluding embeddings, warmups, profiling and pre-slot scheduling. Failures stay in denominators with empty hits; caller cancellation and identity/scope violations abort."
        }, ct);

        async Task<(Attempt Result, object? Trace)> SearchAsync(RetrievalSettings configuration, EvaluationQuery query, int scope, bool profile = false)
        {
            var start = Stopwatch.GetTimestamp();
            try
            {
                var request = run.CreateRequest(configuration, query, scope, traceDepth: profile ? 4 : 0);
                var response = await client.Search.SearchAsync<Dictionary<string, JsonElement>>(request, ct);
                if (response.Root.Errors is { Count: > 0 } errors)
                    return Failed("backend", string.Join("; ", errors.Select(e => e.Message)));
                var coverage = response.Root.Coverage;
                if (coverage is not { Full: true } || coverage.Degraded is { } degraded &&
                    (degraded.Timeout || degraded.AdaptiveTimeout || degraded.AnnTimeout || degraded.MatchPhase || degraded.NonIdealState))
                    return Failed("coverage", JsonSerializer.Serialize(coverage, EvaluationCorpus.Json));
                var hits = run.ReadHits(response, query, scope);

                return (new(true, null, null, Stopwatch.GetElapsedTime(start).TotalMilliseconds, hits), response.Trace);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return Failed("timeout", "Request timed out.");
            }
            catch (HttpRequestException error) when (!ct.IsCancellationRequested)
            {
                return Failed("transport", error.Message);
            }
            catch (VespaException error) when (!ct.IsCancellationRequested)
            {
                return Failed("vespa", error.Message);
            }

            (Attempt, object?) Failed(string code, string error) =>
                (new(false, code, error[..Math.Min(error.Length, 2000)], Stopwatch.GetElapsedTime(start).TotalMilliseconds, []), null);
        }
    }

    private sealed record Attempt(bool Success, string? ErrorCode, string? Error, double Milliseconds, List<EvaluationHit> Hits);
}
