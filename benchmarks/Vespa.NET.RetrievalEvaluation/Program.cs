using System.Security.Cryptography;
using System.Text.Json;
using Vespa;
using Vespa.Benchmarks;
using Vespa.Feed;
using Vespa.Models;
using Vespa.NET.RetrievalEvaluation;

if (args.Length == 0 || args is ["--help"])
{
    Console.WriteLine(EvaluationOptions.Help);

    return;
}

var options = new EvaluationOptions(args);
var output = options.Output;
if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
    throw new IOException("Use a new or empty output directory; completed results must not be overwritten.");

var bytes = await File.ReadAllBytesAsync(options.DatasetPath);
var corpus = JsonSerializer.Deserialize<EvaluationCorpus>(bytes, EvaluationCorpus.Json)
    ?? throw new ArgumentException("Dataset is null.");
var dimensions = corpus.Validate(options.Native);
var datasetSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
var runId = options.Native
    ? Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(corpus.Documents, EvaluationCorpus.Json)))
    : datasetSha256;
var profiles = options.NativeConfig is { } configPath ? await EvaluationProfiles.ReadAsync(configPath, options) : null;
const string schema = EvaluationHit.DocumentType;
using var benchmark = new BenchmarkRun(TimeSpan.FromMinutes(options.TimeoutMinutes));
var ct = benchmark.Token;
await using var client = new VespaClient(new VespaClientOptions
{
    Endpoint = options.Endpoint,
    ConfigServerEndpoint = options.ConfigEndpoint,
    Timeout = TimeSpan.FromMinutes(2),
    EnableRetry = false
});
var schemaText = options.Native ? EvaluationApplication.NativeSchema(dimensions) : EvaluationApplication.Schema(dimensions, options.Candidates * 2);
Directory.CreateDirectory(output);
await File.WriteAllTextAsync(Path.Combine(output, ".gitignore"), "*\n", ct);
await File.WriteAllTextAsync(Path.Combine(output, "schema.sd"), schemaText, ct);
if (options.ConfigEndpoint is { } configEndpoint)
{
    Console.WriteLine($"Replacing the WHOLE dedicated application at {configEndpoint}.");
    await using var config = new VespaClient(new VespaClientOptions { Endpoint = configEndpoint, Timeout = TimeSpan.FromSeconds(5) });
    await benchmark.WaitUntilAsync(() => config.IsReadyAsync(ct), "config server");
    using var package = EvaluationApplication.Package(schemaText);
    await client.Admin.DeployAsync(package, cancellationToken: ct);
}
await benchmark.WaitUntilAsync(() => client.IsReadyAsync(ct), "query service");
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
await benchmark.WaitUntilAsync(async () =>
{
    var response = await client.Search.SearchWithFullCoverageAsync(new VespaSearchRequest
    {
        Yql = $"select documentid from sources {schema} where run_id contains \"{runId}\"",
        Hits = 0
    }, ct);

    return response.Root.Fields?.TotalCount == corpus.Documents.Length;
}, "complete corpus visibility");

var schemaHash = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(schemaText)));
var run = new EvaluationRun(corpus, runId, datasetSha256, schemaHash, options);
if (options.Study == EvaluationStudy.Quality)
    await QualityEvaluation.RunAsync(client, run, profiles, ct);
else
{
    ArgumentNullException.ThrowIfNull(profiles);
    await (options.Study switch
    {
        EvaluationStudy.Ann => AnnEvaluation.RunAsync(client, run, profiles, ct),
        EvaluationStudy.Latency => LatencyEvaluation.RunAsync(client, run, profiles, ct),
        EvaluationStudy.Load => LoadEvaluation.RunAsync(client, run, profiles, ct),
        _ => throw new InvalidOperationException("Unknown measurement study.")
    });
    var name = options.Study == EvaluationStudy.Ann ? "ANN" : options.Study.ToString().ToLowerInvariant();
    Console.WriteLine($"Completed {name} evaluation: {Path.GetFullPath(output)}");
}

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
