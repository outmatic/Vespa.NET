using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.VectorData;
using Vespa;
using Vespa.Feed;
using Vespa.Models;
using Vespa.NET.AgentFramework;
using Vespa.NET.RetrievalEvaluation;
using Vespa.VectorData;

if (args.Length == 0 || args is ["--help"])
{
    Console.WriteLine(EvaluationOptions.Help);

    return;
}

var options = new EvaluationOptions(args);
var output = options.Output;
var k = options.K;
var candidates = options.Candidates;
if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
    throw new IOException("Use a new or empty output directory; completed results must not be overwritten.");

var bytes = await File.ReadAllBytesAsync(options.DatasetPath);
var corpus = JsonSerializer.Deserialize<EvaluationCorpus>(bytes, EvaluationCorpus.Json)
    ?? throw new ArgumentException("Dataset is null.");
var dimensions = corpus.Validate();
if (!options.Native && corpus.Queries.Any(q => q.ExcludeDocumentId is not null))
    throw new ArgumentException("Identical-ID exclusion requires the native evaluation backend.");
var datasetSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
var runId = options.Native
    ? Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(corpus.Documents, EvaluationCorpus.Json)))
    : datasetSha256;
RetrievalSettings[] configurations = [];
string? configurationSha256 = null;
JsonElement? configurationSource = null;
if (options.NativeConfig is { } configPath)
{
    var configurationBytes = await File.ReadAllBytesAsync(configPath);
    configurationSha256 = Convert.ToHexStringLower(SHA256.HashData(configurationBytes));
    using var configurationFile = JsonDocument.Parse(configurationBytes);
    var root = configurationFile.RootElement;
    configurationSource = root.Clone();
    configurations = (root.ValueKind == JsonValueKind.Array ? root : root.GetProperty("configurations"))
        .Deserialize<RetrievalSettings[]>(EvaluationCorpus.Json) ?? throw new ArgumentException("Missing configurations.");
}
if (options.Native && (configurations.Length == 0 || configurations.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != configurations.Length))
    throw new ArgumentException("Native configurations need distinct names.");
foreach (var configuration in configurations)
    configuration.Validate(k);
if (options.Study == EvaluationStudy.Load && configurations.Any(c => c.Mode != "hybrid_normalized" || !c.Approximate))
    throw new ArgumentException("This load study accepts explicit normalized-hybrid ANN presets only.");
if (options.Study == EvaluationStudy.Ann && (configurations.Count(c => c.Mode == "semantic") != 1 ||
    configurations.Count(c => c.Mode == "hybrid_normalized") != 1))
    throw new ArgumentException("ANN evaluation needs exactly one semantic and one normalized-hybrid configuration.");
if (options.Native && corpus.Documents.Any(d => d.Title is null || d.Body is null))
    throw new ArgumentException("Native multi-field evaluation needs separate title and body fields.");
const string schema = EvaluationHit.DocumentType;
using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(options.TimeoutMinutes));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancellation.Cancel(); };
var ct = cancellation.Token;
await using var client = new VespaClient(new VespaClientOptions
{
    Endpoint = options.Endpoint,
    ConfigServerEndpoint = options.ConfigEndpoint,
    Timeout = TimeSpan.FromMinutes(2),
    EnableRetry = false
});
var schemaText = options.Native ? EvaluationApplication.NativeSchema(dimensions) : EvaluationApplication.Schema(dimensions, candidates * 2);
Directory.CreateDirectory(output);
await File.WriteAllTextAsync(Path.Combine(output, ".gitignore"), "*\n", ct);
await File.WriteAllTextAsync(Path.Combine(output, "schema.sd"), schemaText, ct);
if (options.ConfigEndpoint is { } configEndpoint)
{
    Console.WriteLine($"Replacing the WHOLE dedicated application at {configEndpoint}.");
    await using var config = new VespaClient(new VespaClientOptions { Endpoint = configEndpoint, Timeout = TimeSpan.FromSeconds(5) });
    await WaitUntilAsync(() => config.IsReadyAsync(ct), "config server");
    using var package = EvaluationApplication.Package(schemaText);
    await client.Admin.DeployAsync(package, cancellationToken: ct);
}
await WaitUntilAsync(() => client.IsReadyAsync(ct), "query service");
if (options.Feed)
{
    var fed = await client.Feed.BulkPutAsync(corpus.Documents.Select(d => new FeedDocument<Dictionary<string, object>>
    {
        Id = d.Id,
        Fields = DocumentFields(d)
    }), schema, schema, 8, ct);
    if (!fed.IsSuccess || fed.HadIgnoredFields)
        throw new InvalidOperationException("Corpus feed was not fully acknowledged: " + string.Join("; ", fed.Errors.Take(3).Select(e => e.Message)));
}
await WaitUntilAsync(async () =>
{
    var response = await client.Search.SearchWithFullCoverageAsync(new VespaSearchRequest
    {
        Yql = $"select documentid from sources {schema} where run_id contains \"{runId}\"",
        Hits = 0
    }, ct);

    return response.Root.Fields?.TotalCount == corpus.Documents.Length;
}, "complete corpus visibility");

var schemaHash = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(schemaText)));
if (options.Study != EvaluationStudy.Quality)
{
    var run = new MeasurementRun(corpus, runId, datasetSha256, schemaHash, options);
    await (options.Study switch
    {
        EvaluationStudy.Ann => AnnEvaluation.RunAsync(client, run, configurations, options.Scopes, options.Explorations, ct),
        EvaluationStudy.Latency => LatencyEvaluation.RunAsync(client, run, configurations, configurationSha256!, configurationSource!.Value, ct),
        EvaluationStudy.Load => LoadEvaluation.RunAsync(client, run, configurations, options.Scopes, options.Concurrencies,
            configurationSha256!, configurationSource!.Value, ct),
        _ => throw new InvalidOperationException("Unknown measurement study.")
    });
    var name = options.Study == EvaluationStudy.Ann ? "ANN" : options.Study.ToString().ToLowerInvariant();
    Console.WriteLine($"Completed {name} evaluation: {Path.GetFullPath(output)}");

    return;
}

var definition = new VectorStoreCollectionDefinition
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
using var vectorStore = options.Native ? null : CreateStore("hybrid_normalized");
using var rrfStore = options.Native ? null : CreateStore("hybrid_rrf");
using var collection = vectorStore?.GetCollection<string, EvaluationRecord>(schema, definition);
using var rrf = rrfStore?.GetCollection<string, EvaluationRecord>(schema, definition);
List<object> results = [];
var modes = options.Native ? configurations.Select(c => c.Name).ToArray()
    : ["lexical", "semantic", "hybrid_normalized", "hybrid_rrf"];
var random = new Random(1729);
foreach (var query in corpus.Queries)
{
    var order = modes.ToArray();
    random.Shuffle(order);
    foreach (var mode in order)
    {
        var start = Stopwatch.GetTimestamp();
        List<EvaluationHit> hits;
        if (options.Native)
        {
            var configuration = configurations.Single(c => c.Name == mode);
            var filter = EvaluationScope.Filter(runId, 100, query);
            var request = NativeRetrieval.CreateRequest(query.Text, query.Vector, schema, filter, configuration, k, approximate: false);
            hits = await SearchHitsAsync(request);
        }
        else if (mode == "lexical")
        {
            var terms = string.Join(", ", query.Keywords.Select(term => "text contains " + JsonSerializer.Serialize(term)));
            hits = await SearchHitsAsync(new VespaSearchRequest
            {
                Yql = $"select documentid from sources {schema} where (run_id contains \"{runId}\") and ({{totalTargetHits:{candidates}}}weakAnd({terms}))",
                Hits = k,
                Ranking = new() { Profile = "lexical" }
            }.WithTimeout(TimeSpan.FromSeconds(60)));
        }
        else
        {
            var selected = (mode == "hybrid_rrf" ? rrf : collection)!;
            var search = mode == "semantic"
                ? selected.SearchAsync(query.Vector, k, new() { Filter = d => d.RunId == runId }, ct)
                : ((IKeywordHybridSearchable<EvaluationRecord>)selected).HybridSearchAsync(query.Vector, query.Keywords, k,
                    new() { Filter = d => d.RunId == runId }, ct);
            hits = [];
            await foreach (var hit in search)
                hits.Add(new(hit.Record.Id, hit.Score ?? throw new InvalidOperationException("Missing score.")));
        }
        results.Add(new { queryId = query.Id, mode, milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds, hits });
    }
    var completed = results.Count / modes.Length;
    if (completed % 25 == 0 || completed == corpus.Queries.Length)
        Console.WriteLine($"{completed}/{corpus.Queries.Length}: {query.Id}");
}
// Publish the completed run only after every query/configuration succeeded.
await File.WriteAllTextAsync(Path.Combine(output, "results.json"), JsonSerializer.Serialize(new
{
    datasetSha256,
    corpusSha256 = runId,
    schemaSha256 = schemaHash,
    backend = options.Native ? "native" : "vectordata",
    configurations,
    configurationSha256,
    configurationSource,
    completedAtUtc = DateTimeOffset.UtcNow,
    k,
    candidates,
    modes,
    approximate = false,
    options.Endpoint,
    options.ServerLabel,
    runtime = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
    metadata = corpus.Metadata,
    results
}, EvaluationCorpus.Json), ct);
Console.WriteLine("Completed rankings: " + Path.GetFullPath(Path.Combine(output, "results.json")));

Dictionary<string, object> DocumentFields(EvaluationDocument document)
{
    var fields = new Dictionary<string, object>()
    {
        ["run_id"] = runId,
        ["text"] = document.Text,
        ["embedding"] = new Dictionary<string, object> { ["values"] = document.Vector }
    };
    if (options.Native)
    {
        fields["title"] = document.Title!;
        fields["body"] = document.Body!;
        fields["record_id"] = document.Id;
        fields["bucket"] = EvaluationScope.Bucket(document.Id);
    }

    return fields;
}

VespaVectorStore CreateStore(string hybridProfile) => new(client, new()
{
    Namespace = schema,
    RankProfile = "semantic",
    HybridRankProfile = hybridProfile,
    HybridVectorTargetHits = candidates,
    HybridKeywordTargetHits = candidates,
    Approximate = false,
    SummaryClass = "evaluation_data",
    SearchTimeout = TimeSpan.FromSeconds(60)
});

async Task WaitUntilAsync(Func<Task<bool>> ready, string description)
{
    var deadline = DateTimeOffset.UtcNow.AddMinutes(5);
    while (!await ready())
    {
        if (DateTimeOffset.UtcNow >= deadline)
            throw new TimeoutException("Waiting for " + description);
        await Task.Delay(500, ct);
    }
}

async Task<List<EvaluationHit>> SearchHitsAsync(VespaSearchRequest request)
{
    var response = await client.Search.SearchWithFullCoverageAsync(request, ct);

    return response.Root.Children.Select(EvaluationHit.From).ToList();
}
