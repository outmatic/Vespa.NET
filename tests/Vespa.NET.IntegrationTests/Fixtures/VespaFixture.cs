using Vespa.Models.Attributes;
using Vespa.Models.Schema;
using Vespa.Models.Tensors;
using Vespa.Testcontainers;
using Xunit;

namespace Vespa.IntegrationTests.Fixtures;

/// <summary>
/// Shared xUnit collection fixture that starts a single Vespa container, deploys the
/// application package, and exposes a ready-to-use <see cref="VespaClient"/>.
/// Enable with: VESPA_INTEGRATION_TESTS=1
/// </summary>
public sealed class VespaFixture : IAsyncLifetime
{
    public static bool IntegrationEnabled =>
        Environment.GetEnvironmentVariable("VESPA_INTEGRATION_TESTS") == "1";

    internal static string Image =>
        Environment.GetEnvironmentVariable("VESPA_INTEGRATION_IMAGE") ?? VespaContainer.DefaultImage;

    /// <summary>
    /// Every document type in the deployed application package. Tests that redeploy
    /// must use this full list: a package missing any of these schemas is rejected
    /// by the config server's schema-removal validation (data-loss protection).
    /// </summary>
    public static readonly Type[] SchemaTypes =
    [
        typeof(TestProduct),
        typeof(BaseItem),
        typeof(SpecialItem),
        typeof(ComplexItem),
        typeof(TargetItem),
        typeof(ExpiringItem),
        typeof(TestEvent)
    ];

    private VespaContainer? _vespa;
    private HttpClient? _http;

    private VespaClient? _client;

    public VespaClient Client => _client ?? throw new InvalidOperationException("The Vespa fixture has not been initialized.");

    public async Task InitializeAsync()
    {
        var expectedVersion = Environment.GetEnvironmentVariable("VESPA_EXPECTED_VERSION");
        if (!IntegrationEnabled)
        {
            Assert.True(expectedVersion is null, "VESPA_EXPECTED_VERSION requires VESPA_INTEGRATION_TESTS=1.");

            return;
        }

        await InitializeAsync(Environment.GetEnvironmentVariable("VESPA_ENDPOINT"),
            Environment.GetEnvironmentVariable("VESPA_CONFIG_ENDPOINT"));
        if (expectedVersion is not null)
            Assert.Equal(expectedVersion, await Client.GetVersionAsync());
    }

    internal async Task InitializeAsync(string? explicitEndpoint, string? explicitConfigEndpoint)
    {
        if (explicitEndpoint is not null)
        {
            var configEndpoint = explicitConfigEndpoint
                ?? new UriBuilder(explicitEndpoint) { Port = 19071 }.Uri.ToString();

            var options = new VespaClientOptions
            {
                Endpoint = explicitEndpoint,
                ConfigServerEndpoint = configEndpoint,
                DefaultNamespace = "test",
                EnableRetry = false
            };
            var handler = VespaServiceCollectionExtensions.BuildSocketsHttpHandler(options);
            _http = new HttpClient(handler, disposeHandler: true);
            _client = new VespaClient(_http, options);
        }
        else
        {
            _vespa = new VespaContainer(Image);
            await _vespa.StartAsync();
            (_client, _http) = _vespa.CreateClientWithHttp("test");
        }

        // One application package with every document type — a single deploy validates
        // the whole schema-generation matrix (inheritance, complex fields, predicate,
        // GC selection, streaming mode) while the existing product tests keep working.
        await Client.Admin.DeploySchemaAsync(SchemaTypes);
        await WaitForReadyAsync();
    }

    public async Task DisposeAsync()
    {
        try
        {
            if (_client is not null)
                await _client.DisposeAsync();
        }
        finally
        {
            try
            {
                _http?.Dispose();
            }
            finally
            {
                if (_vespa is not null)
                    await _vespa.DisposeAsync();
            }
        }
    }

    /// <summary>The Vespa endpoint URL (for container-level assertions).</summary>
    public string? Endpoint => _vespa?.Endpoint;

    private async Task WaitForReadyAsync()
    {
        // Cold-start of a fresh vespa:latest image + schema deploy + cluster convergence
        // routinely needs 30-60s on a warm host, more on the first run.
        // Override via VESPA_READY_TIMEOUT_SECONDS when needed.
        var maxWaitSeconds = int.TryParse(
            Environment.GetEnvironmentVariable("VESPA_READY_TIMEOUT_SECONDS"),
            out var parsed) && parsed > 0 ? parsed : 300;

        var deadline = DateTime.UtcNow.AddSeconds(maxWaitSeconds);

        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (await Client.IsReadyAsync())
                    return;
            }
            catch { /* not ready yet */ }

            await Task.Delay(2000);
        }

        throw new TimeoutException(
            $"Vespa did not become ready within {maxWaitSeconds}s. " +
            "Set VESPA_READY_TIMEOUT_SECONDS=<n> to override.");
    }
}

[CollectionDefinition("Vespa")]
public class VespaCollection : ICollectionFixture<VespaFixture> { }

// ── Shared test model ─────────────────────────────────────────────────────────

[VespaDocument("product", Namespace = "test")]
[VespaRankProfile("closeness_profile", Inherits = "default",
    FirstPhase = "closeness(field, embedding)")]
[VespaRankProfile("features_profile", Inherits = "default",
    FirstPhase = "attribute(price)",
    MatchFeatures = "attribute(price) attribute(quantity)",
    SummaryFeatures = "attribute(quantity)")]
public sealed record TestProduct
{
    [VespaField(Name = "product_name", IndexingMode = IndexingMode.SummaryIndex)]
    public string Name { get; init; } = "";

    [VespaField(Name = "price", IndexingMode = IndexingMode.AttributeSummary)]
    public double Price { get; init; }

    [VespaField(Name = "single_value", IndexingMode = IndexingMode.Summary)]
    public float? SingleValue { get; init; }

    [VespaField(Name = "category", IndexingMode = IndexingMode.IndexAttributeSummary)]
    public string Category { get; init; } = "";

    [VespaField(Name = "description", IndexingMode = IndexingMode.SummaryIndex)]
    public string Description { get; init; } = "";

    [VespaField(Name = "in_stock", IndexingMode = IndexingMode.AttributeSummary)]
    public bool InStock { get; init; } = true;

    [VespaField(Name = "quantity", IndexingMode = IndexingMode.AttributeSummary, FastSearch = true)]
    public int Quantity { get; init; }

    [VespaField(Name = "tag", IndexingMode = IndexingMode.AttributeSummary)]
    public string Tag { get; init; } = "";

    /// <summary>weightedset&lt;string&gt; — exercises wand/weightedSet operators.</summary>
    [VespaField(Name = "term_weights", IndexingMode = IndexingMode.AttributeSummary)]
    public Dictionary<string, int>? TermWeights { get; init; }

    /// <summary><c>match: gram</c> index field — substring matching in indexed mode.</summary>
    [VespaField(Name = "gram_text", IndexingMode = IndexingMode.SummaryIndex, MatchMode = MatchMode.Gram)]
    public string GramText { get; init; } = "";

    [VespaField(Name = "embedding", IndexingMode = IndexingMode.AttributeSummary)]
    [VespaTensor("tensor<float>(x[4])", EnableIndex = true, DistanceMetric = DistanceMetric.Euclidean)]
    public VespaTensor? Embedding { get; init; }

    /// <summary>Mapped tensor — exercises tensor field-update ops and mapped round-trips.</summary>
    [VespaField(Name = "weights")]
    [VespaTensor("tensor<float>(cat{})", IncludeInSummary = true,
        IndexType = TensorIndexType.None, DistanceMetric = DistanceMetric.None)]
    public VespaTensor? Weights { get; init; }

    /// <summary>Dense double tensor — hex-value renders without a type, decoding as double.</summary>
    [VespaField(Name = "dense_double")]
    [VespaTensor("tensor<double>(x[3])", IncludeInSummary = true,
        IndexType = TensorIndexType.None, DistanceMetric = DistanceMetric.None)]
    public VespaTensor? DenseDouble { get; init; }

    [VespaField(Name = "block_scores")]
    [VespaTensor("tensor<float>(cat{},x[2])", IncludeInSummary = true,
        IndexType = TensorIndexType.None, DistanceMetric = DistanceMetric.None)]
    public VespaTensor? BlockScores { get; init; }

    /// <summary>Mixed tensor with two mapped dimensions — exercises the blocks form.</summary>
    [VespaField(Name = "block_weights")]
    [VespaTensor("tensor<float>(a{},b{},x[2])", IncludeInSummary = true,
        IndexType = TensorIndexType.None, DistanceMetric = DistanceMetric.None)]
    public VespaTensor? BlockWeights { get; init; }
}
