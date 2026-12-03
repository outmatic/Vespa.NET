#pragma warning disable MAAI001
using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Vespa.AgentFramework;
using Vespa.Models;
using Vespa.NET.RetrievalEvaluation;
using Vespa.Query;
using Vespa.Testcontainers;
using Xunit;

namespace Vespa.NET.AgentFramework.Tests;

public sealed class LiveVespaTests
{
    private const string BenchmarkSchema = "retrieval_evaluation";
    private const string ConnectorBenchmarkSchema = "retrieval_connector";
    private const int EmbeddingDimensions = GeneratedArticleRanking.EmbeddingDimensions;
    private static readonly int[] _rrfConstants = [10, 17, 30, 60, 100];

    [AgentPersistenceFact]
    public async Task OrderedHistorySessionsFileMemoryAndConditionalWrites_WorkAgainstRealVespa()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var ct = timeout.Token;
        await using var container = new VespaContainer(Environment.GetEnvironmentVariable("VESPA_VECTOR_DATA_IMAGE") ?? VespaContainer.DefaultImage);
        await container.StartAsync(ct);
        await using var client = container.CreateClient("knowledge");
        await using var configClient = new VespaClient(new VespaClientOptions { Endpoint = container.ConfigEndpoint });
        Assert.True(Version.TryParse(await configClient.GetVersionAsync(ct), out var serverVersion));
        using var package = new MemoryStream();
        await using (var archive = new ZipArchive(package, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "app"), "*", SearchOption.AllDirectories))
            {
                var entry = Path.GetRelativePath(Path.Combine(AppContext.BaseDirectory, "app"), path).Replace('\\', '/');
                var text = await File.ReadAllTextAsync(path, ct);
                if (entry == "services.xml")
                {
                    text = text.Replace("</documents>", $"""
                        <document type="{BenchmarkSchema}" mode="index" />
                        <document type="{ConnectorBenchmarkSchema}" mode="index" />
                        <document type="{GeneratedArticleRanking.SchemaName}" mode="index" />
                        </documents>
                        """, StringComparison.Ordinal);
                    text = text.Replace("</content>", "<tuning><resource-limits><disk>0.95</disk></resource-limits></tuning></content>", StringComparison.Ordinal);
                }
                await WriteEntryAsync(archive, entry, text, ct);
            }
            await WriteEntryAsync(archive, $"schemas/{BenchmarkSchema}.sd",
                EvaluationApplication.NativeSchema(EmbeddingDimensions), ct);
            await WriteEntryAsync(archive, $"schemas/{ConnectorBenchmarkSchema}.sd",
                EvaluationApplication.Schema(EmbeddingDimensions, 200).Replace(BenchmarkSchema, ConnectorBenchmarkSchema, StringComparison.Ordinal), ct);
            await WriteEntryAsync(archive, $"schemas/{GeneratedArticleRanking.SchemaName}.sd", GeneratedArticleRanking.GenerateSchema(serverVersion), ct);

            await WriteReferenceRrfProfilesAsync(archive, "article", NativeRrf, ct);
            await WriteReferenceRrfProfilesAsync(archive, BenchmarkSchema, NativeRrf, ct);
            await WriteReferenceRrfProfilesAsync(archive, ConnectorBenchmarkSchema, k =>
                $"reciprocal_rank(bm25(text), {k}) + reciprocal_rank(closeness(field, embedding), {k})", ct);

            static string NativeRrf(string k) =>
                $"(1-query(vector_weight)) * reciprocal_rank(lexical_score, {k}) + query(vector_weight) * has_semantic_score * reciprocal_rank(rrf_semantic_score, {k})";
        }
        package.Position = 0;
        await client.Admin.DeployAsync(package, cancellationToken: ct);
        while (!await client.IsReadyAsync(ct))
            await Task.Delay(500, ct);

        var store = new VespaAgentStateStore(client, new() { Namespace = "knowledge", Scope = "alice" });
        var first = await store.WriteAsync("concurrency", JsonSerializer.SerializeToElement("first"), null, ct);
        await store.WriteAsync("concurrency", JsonSerializer.SerializeToElement("next"), first.Revision, ct);
        await Assert.ThrowsAsync<VespaConditionNotMetException>(() => store.WriteAsync("concurrency", first.Payload, first.Revision, ct));
        await Assert.ThrowsAsync<VespaConditionNotMetException>(() => store.WriteAsync("concurrency", first.Payload, null, ct));

        var history = new VespaChatHistoryProvider(store, _ => new() { ConversationId = "conversation" });
        using var model = new PatternChatClient();
        var agent = model.AsAIAgent(new ChatClientAgentOptions { Name = "persisted", ChatHistoryProvider = history });
        var session = await agent.CreateSessionAsync(ct);
        await agent.RunAsync("My project is Apollo.", session, cancellationToken: ct);
        var sessions = new VespaAgentSessionStore(store);
        var key = new AgentSessionStoreKey("conversation");
        await sessions.SaveSessionAsync(agent, key, session, ct);

        await using var newClient = container.CreateClient("knowledge");
        var newStore = new VespaAgentStateStore(newClient, new() { Namespace = "knowledge", Scope = "alice" });
        var newHistory = new VespaChatHistoryProvider(newStore);
        var newAgent = model.AsAIAgent(new ChatClientAgentOptions { Name = "persisted", ChatHistoryProvider = newHistory });
        var newSessions = new VespaAgentSessionStore(newStore);
        var resumed = await newSessions.GetSessionAsync(newAgent, key, ct);
        Assert.NotNull(resumed);
        await newAgent.RunAsync("Continue Apollo.", resumed, cancellationToken: ct);
        Assert.Equal(new[] { "My project is Apollo.", "Acknowledged.", "Continue Apollo." }, model.LastMessages.Select(m => m.Text));
        Assert.Equal(4, (await newHistory.GetMessagesAsync(resumed, ct)).Count);
        await newSessions.SaveSessionAsync(newAgent, key, resumed, ct);
        await newSessions.DeleteSessionAsync(newAgent, key, ct);
        Assert.Null(await newSessions.GetSessionAsync(newAgent, key, ct));

        var files = new VespaAgentFileStore(store);
        using (var provider = new FileMemoryProvider(files))
        using (var writerModel = new PatternChatClient("file_memory_write", new() { ["fileName"] = "preferences.md", ["content"] = "Use C# examples.\r\nKeep source IDs." }))
        {
            var fileAgent = writerModel.AsAIAgent(new ChatClientAgentOptions { Name = "files", AIContextProviders = [provider] });
            await fileAgent.RunAsync("Save my preferences.", cancellationToken: ct);
        }
        var nextFiles = new VespaAgentFileStore(newStore);
        Assert.Contains("Use C# examples.", await nextFiles.ReadAsync("preferences.md", ct));
        var matches = await nextFiles.SearchAsync("", "source IDs", cancellationToken: ct);
        Assert.Equal(2, Assert.Single(Assert.Single(matches).MatchingLines).LineNumber);
        Assert.True(await nextFiles.DeleteAsync("preferences.md", ct));
        Assert.Null(await new VespaAgentStateStore(newClient, new() { Namespace = "knowledge", Scope = "bob" }).ReadAsync("concurrency", ct));
        await VerifyHybridWithoutEmbeddingAsync(newClient, ct);
        await VerifyExplicitTensorAndDocumentSummaryAsync(newClient, ct);
        await VerifyBenchmarkRrfAsync(newClient, ct);
        await VerifyNativeRetrievalAsync(newClient, ct);
        await VerifyLexicalMatchingAsync(newClient, ct);
    }

    private static async Task WriteEntryAsync(ZipArchive archive, string entry, string text, CancellationToken ct)
    {
        await using var writer = new StreamWriter(await archive.CreateEntry(entry).OpenAsync(ct));
        await writer.WriteAsync(text.AsMemory(), ct);
    }

    private static async Task WriteReferenceRrfProfilesAsync(
        ZipArchive archive, string schema, Func<string, string> expression, CancellationToken ct)
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "RankProfiles");
        var tenantProfile = await File.ReadAllTextAsync(Path.Combine(fixtures, "tenant_rrf.profile"), ct);
        var referenceTemplate = await File.ReadAllTextAsync(Path.Combine(fixtures, "reference_rrf.profile.template"), ct);
        await WriteEntryAsync(archive, $"schemas/{schema}/tenant_rrf.profile", tenantProfile, ct);
        foreach (var constant in _rrfConstants)
        {
            var k = constant.ToString(CultureInfo.InvariantCulture);
            var reference = referenceTemplate.Replace("$RRF_K$", k, StringComparison.Ordinal)
                .Replace("$EXPRESSION$", expression(k), StringComparison.Ordinal);
            await WriteEntryAsync(archive, $"schemas/{schema}/reference_rrf_{k}.profile", reference, ct);
        }
    }

    private static async Task VerifyBenchmarkRrfAsync(IVespaClient client, CancellationToken ct)
    {
        const string query = "quasar";
        const string filter = "run_id contains \"rrf-reference\"";
        var vector = new float[EmbeddingDimensions];
        vector[0] = 1;
        foreach (var schema in new[] { BenchmarkSchema, ConnectorBenchmarkSchema })
        {
            var native = schema == BenchmarkSchema;
            foreach (var (id, title, body, x, y) in new[]
            {
                ("rrf-keyword", "Quasar quasar", "Quasar guide", 0f, 1f),
                ("rrf-vector", "Configuration", "Troubleshooting", 1f, 0f),
                ("rrf-mixed", "Quasar", "Application setup", .6f, .8f)
            })
            {
                var embedding = new float[EmbeddingDimensions];
                embedding[0] = x;
                embedding[1] = y;
                var fields = new Dictionary<string, object>
                {
                    ["run_id"] = "rrf-reference",
                    ["text"] = $"{title} {body}",
                    ["embedding"] = new Dictionary<string, object> { ["values"] = embedding }
                };
                if (native)
                {
                    fields["title"] = title;
                    fields["body"] = body;
                }

                var response = await client.Documents.PutAsync(id, fields, schema, "knowledge", cancellationToken: ct);
                Assert.False(response.HadIgnoredFields);
            }

            var visibility = new VespaSearchRequest { Yql = $"select documentid from {schema} where {filter}", Hits = 0 };
            while ((await client.Search.SearchAsync<Dictionary<string, JsonElement>>(visibility, ct)).Root.Fields?.TotalCount != 3)
                await Task.Delay(250, ct);

            foreach (var k in _rrfConstants)
            {
                var request = NativeRetrieval.CreateRequest(query, vector, schema, filter, new()
                {
                    Mode = "hybrid_rrf",
                    RrfK = k,
                    RankProfileOverride = k == 17 ? "tenant_rrf" : null,
                    VectorWeight = .35,
                    VectorCandidates = 3,
                    KeywordCandidates = 3,
                    Grammar = "tokenize",
                    Approximate = false,
                    TextFieldSet = native ? "default" : "text",
                    ResultFields = native ? ["title", "body"] : ["text"]
                });
                if (!native)
                    request = request with
                    {
                        Input = request.Input!.Where(input => input.Key is "query(query_embedding)" or "query(rrf_k)").ToDictionary()
                    };
                await VerifyRrfMatchesReferenceAsync(client, request, k, ct);
                if (k == 60)
                    await VerifyRrfMatchesReferenceAsync(client, request with
                    {
                        Input = request.Input!.Where(input => input.Key != "query(rrf_k)").ToDictionary()
                    }, k, ct);
            }
        }
    }

    private static async Task VerifyRrfMatchesReferenceAsync(IVespaClient client, VespaSearchRequest request, int k, CancellationToken ct)
    {
        var reference = request with
        {
            Ranking = request.Ranking! with { Profile = $"reference_rrf_{k.ToString(CultureInfo.InvariantCulture)}" },
            Input = request.Input!.Where(input => input.Key != "query(rrf_k)").ToDictionary()
        };
        var expected = await client.Search.SearchAsync<Dictionary<string, JsonElement>>(reference, ct);
        var actual = await client.Search.SearchAsync<Dictionary<string, JsonElement>>(request, ct);
        Assert.True(expected.Root.Coverage is { Full: true });
        Assert.True(actual.Root.Coverage is { Full: true });
        Assert.Equal(request.Hits, expected.Root.Children.Count);
        Assert.All(expected.Root.Children, hit => Assert.True(double.IsFinite(hit.Relevance)));
        Assert.Equal(expected.Root.Children.Select(hit => (hit.Id, hit.Relevance)),
            actual.Root.Children.Select(hit => (hit.Id, hit.Relevance)));
    }

    private static async Task VerifyHybridWithoutEmbeddingAsync(IVespaClient client, CancellationToken ct)
    {
        const string query = "quasar";
        var vector = new float[EmbeddingDimensions];
        vector[0] = 1;
        var negative = new float[EmbeddingDimensions];
        negative[0] = -1;
        foreach (var schema in new[] { "article", BenchmarkSchema, GeneratedArticleRanking.SchemaName })
        {
            foreach (var (id, title, embedding) in new[]
            {
                ("hybrid-dense", "Configuration guide", vector),
                ("hybrid-negative", "Archive record", negative),
                ("hybrid-missing", "Quasar", null)
            })
            {
                var fields = new Dictionary<string, object> { ["title"] = title, ["body"] = title };
                if (schema == "article")
                    fields["language"] = "en";
                if (embedding is not null)
                    fields["embedding"] = new Dictionary<string, object> { ["values"] = embedding };
                var response = await client.Documents.PutAsync(id, fields, schema, "knowledge", cancellationToken: ct);
                Assert.False(response.HadIgnoredFields);
            }

            var visibility = new VespaSearchRequest { Yql = $"select documentid from {schema} where true", Hits = 0 };
            while ((await client.Search.SearchAsync<Article>(visibility, ct)).Root.Fields?.TotalCount != 3)
                await Task.Delay(250, ct);
        }

        var cases = new[] { ("hybrid_normalized", 60) }.Concat(_rrfConstants.Select(k => ("hybrid_rrf", k)));
        foreach (var (mode, rrfK) in cases)
            foreach (var (weight, expectZeroForMissing) in new[] { (1d, true), (.35, false) })
            {
                var settings = new RetrievalSettings
                {
                    Mode = mode,
                    RrfK = rrfK,
                    VectorWeight = weight,
                    VectorCandidates = 3,
                    KeywordCandidates = 3,
                    Approximate = false
                };
                var request = NativeRetrieval.CreateRequest(query, vector, "article", "true", settings);
                var sample = await client.Search.SearchAsync<Article>(request, ct);
                var benchmark = await client.Search.SearchAsync<Article>(
                    NativeRetrieval.CreateRequest(query, vector, BenchmarkSchema, "true", settings), ct);
                var generated = await client.Search.SearchAsync<Article>(
                    NativeRetrieval.CreateRequest(query, vector, GeneratedArticleRanking.SchemaName, "true",
                        settings with { ResultFields = ["title", "body", "summaryfeatures"] }), ct);

                Assert.True(sample.Root.Coverage is { Full: true });
                Assert.Equal(3, sample.Root.Children.Count);
                foreach (var response in new[] { benchmark, generated })
                {
                    Assert.True(response.Root.Coverage is { Full: true });
                    Assert.Equal(sample.Root.Children.Select(hit => (hit.Id, hit.Relevance)),
                        response.Root.Children.Select(hit => (hit.Id, hit.Relevance)));
                }
                foreach (var response in new[] { sample, benchmark, generated })
                {
                    var missing = Assert.Single(response.Root.Children, hit => hit.Id == "hybrid-missing");
                    Assert.True(missing.GetMatchFeature("lexical_score") > 0);
                    Assert.Equal(-1d, missing.GetMatchFeature("semantic_score"));
                    Assert.Equal(0d, missing.GetMatchFeature("has_semantic_score"));
                    if (expectZeroForMissing)
                        Assert.Equal(0d, missing.Relevance);

                    var antipodal = Assert.Single(response.Root.Children, hit => hit.Id == "hybrid-negative");
                    Assert.Equal(-1d, antipodal.GetMatchFeature("semantic_score"));
                    Assert.Equal(1d, antipodal.GetMatchFeature("has_semantic_score"));
                    if (expectZeroForMissing && mode == "hybrid_rrf")
                        Assert.Equal(1d / (rrfK + 2), antipodal.Relevance);
                }

                var generatedMissing = Assert.Single(generated.Root.Children, hit => hit.Id == "hybrid-missing");
                Assert.Equal(generatedMissing.GetMatchFeature("lexical_score"), generatedMissing.GetSummaryFeature("lexical_score"));
                if (mode == "hybrid_rrf")
                    await VerifyRrfMatchesReferenceAsync(client, request, rrfK, ct);
            }

        var fusion = NativeRetrieval.CreateRequest(query, vector, GeneratedArticleRanking.SchemaName, "true", new()
        {
            Mode = "hybrid_rrf",
            RankProfileOverride = GeneratedArticleRanking.FusionProfile,
            VectorCandidates = 3,
            KeywordCandidates = 3,
            Approximate = false
        });
        var fused = await client.Search.SearchAsync<Article>(fusion, ct);
        var summed = await client.Search.SearchAsync<Article>(fusion with
        {
            Ranking = fusion.Ranking! with { Profile = GeneratedArticleRanking.FusionReferenceProfile }
        }, ct);
        Assert.True(fused.Root.Coverage is { Full: true });
        Assert.True(summed.Root.Coverage is { Full: true });
        Assert.Equal(3, summed.Root.Children.Count);
        Assert.Equal(summed.Root.Children.Select(hit => (hit.Id, hit.Relevance)),
            fused.Root.Children.Select(hit => (hit.Id, hit.Relevance)));
    }

    private static async Task VerifyExplicitTensorAndDocumentSummaryAsync(IVespaClient client, CancellationToken ct)
    {
        var vector = new float[EmbeddingDimensions];
        vector[0] = 1;
        var request = YqlBuilder<GeneratedArticleRanking>.Select()
            .Where(where => where.NearestNeighbor(article => article.Embedding, "search_vector",
                mode: NearestNeighborMode.Exact, totalTargetHits: 3))
            .Limit(1).ToSearchRequest()
            .WithRankProfile(GeneratedArticleRanking.ExplicitVectorProfile)
            .WithQueryTensor("search_vector", vector);
        var full = Assert.Single((await client.Search.SearchAsync<Dictionary<string, JsonElement>>(request, ct)).Root.Children);
        var compact = Assert.Single((await client.Search.SearchAsync<Dictionary<string, JsonElement>>(
            request with { PresentationSummary = GeneratedArticleRanking.CompactSummary }, ct)).Root.Children);

        Assert.Equal("Configuration guide", full.Fields!["title"].GetString());
        Assert.Equal(full.Id, compact.Id);
        Assert.Equal(full.Relevance, compact.Relevance);
        Assert.Equal(full.Fields["title"].GetString(), compact.Fields!["title"].GetString());
        Assert.Contains("body", full.Fields);
        Assert.NotEmpty(full.SummaryFeatures!);
        Assert.DoesNotContain("body", compact.Fields);
        Assert.DoesNotContain("embedding", compact.Fields);
        Assert.Empty(compact.SummaryFeatures ?? []);
    }

    private static async Task VerifyLexicalMatchingAsync(IVespaClient client, CancellationToken ct)
    {
        foreach (var (id, title, body, identifier) in new[]
        {
            ("it-coffee", "Il caffè di Giulia Rossi", "I gatti dormono vicino alla pompa di calore.", "ZX-881"),
            ("it-other", "Il tè di Giulia Bianchi", "Il calore della pompa è descritto.", "ZX-882"),
            ("it-case", "Manuale", "Nessun termine in comune.", "zx-881")
        })
        {
            var response = await client.Documents.PutAsync(id, new Dictionary<string, object>
            {
                ["language"] = "it",
                ["identifier"] = identifier,
                ["title"] = title,
                ["body"] = body,
                ["category"] = "lexical-cases",
                ["published"] = true
            }, "article", "knowledge", cancellationToken: ct);
            Assert.False(response.HadIgnoredFields);
        }
        const string filter = "published = true and category contains \"lexical-cases\"";
        var settings = new RetrievalSettings { Mode = "lexical", Language = "it", RankProfileOverride = "unranked" };
        while (true)
        {
            var visible = await client.Search.SearchAsync<Dictionary<string, JsonElement>>(new()
            {
                Yql = "select documentid from sources article where " + filter,
                Hits = 0
            }, ct);
            if (visible.Root.Fields?.TotalCount == 3)
                break;
            await Task.Delay(250, ct);
        }
        await AssertMatchesAsync("ZX-881", settings with { TextFieldSet = "identifier", Grammar = "raw" }, "it-coffee");
        await AssertMatchesAsync("zx-881", settings with { TextFieldSet = "identifier", Grammar = "raw" }, "it-case");
        await AssertMatchesAsync("ZX-88", settings with { TextFieldSet = "identifier", Grammar = "raw" });
        await AssertMatchesAsync("Giulia Rossi", settings with { TextFieldSet = "title", Grammar = "phrase" }, "it-coffee");
        await AssertMatchesAsync("caffe", settings with { TextFieldSet = "title" }, "it-coffee");
        await AssertMatchesAsync("caffe", settings with
        {
            TextFieldSet = "title",
            WeakAndStopwordLimit = 1,
            WeakAndAdjustTarget = 0
        }, "it-coffee");
        await AssertMatchesAsync("gatto", settings with { TextFieldSet = "body" }, "it-coffee");
        await AssertMatchesAsync("pompa di calore", settings with { TextFieldSet = "body", Grammar = "phrase" }, "it-coffee");
        await AssertMatchesAsync("pompa calore", settings with { TextFieldSet = "body", Grammar = "all" }, "it-coffee", "it-other");
        await AssertMatchesAsync("pompa", settings with { TextFieldSet = "title" });
        await AssertMatchesAsync("\"" + string.Join(" ", Enumerable.Repeat("and", 12)) + "\" pompa",
            settings with { TextFieldSet = "body", Grammar = "tokenize" }, "it-coffee", "it-other");
        var projected = await client.Search.SearchAsync<Dictionary<string, JsonElement>>(NativeRetrieval.CreateRequest(
            "caffe", null, "article", filter, settings with
            {
                TextFieldSet = "title",
                ResultFields = ["body"],
                SummaryClass = "vector_data"
            }), ct);
        var fields = Assert.Single(projected.Root.Children).Fields!;
        Assert.Contains("pompa di calore", fields["body"].GetString(), StringComparison.Ordinal);
        Assert.False(fields.ContainsKey("title"));

        async Task AssertMatchesAsync(string query, RetrievalSettings options, params string[] expected)
        {
            var response = await client.Search.SearchAsync<Dictionary<string, JsonElement>>(
                NativeRetrieval.CreateRequest(query, null, "article", filter, options, hits: 10), ct);
            Assert.Empty(response.Root.Errors ?? []);
            Assert.True(response.Root.Coverage?.Full);
            Assert.Equal(expected.Order(StringComparer.Ordinal), response.Root.Children.Select(h => h.Id).Order(StringComparer.Ordinal));
        }
    }

    private static async Task VerifyNativeRetrievalAsync(IVespaClient client, CancellationToken ct)
    {
        foreach (var (id, title, body, first, published) in new[]
        {
            ("native-exact", "ZX-881 repair manual", "Recovery instructions for ZX-881.", false, true),
            ("native-dense", "General service guide", "An overview of service procedures.", true, true),
            ("native-hidden", "ZX-881 repair manual", "Unpublished ZX-881 recovery instructions.", true, false)
        })
        {
            var vector = new float[768];
            vector[first ? 0 : 1] = 1;
            var response = await client.Documents.PutAsync(id, new Dictionary<string, object>
            {
                ["title"] = title,
                ["body"] = body,
                ["category"] = "agent-framework",
                ["published"] = published,
                ["embedding"] = new Dictionary<string, object> { ["values"] = vector }
            }, "article", "knowledge", cancellationToken: ct);
            Assert.False(response.HadIgnoredFields);
        }
        using var embeddings = new NativeRetrievalTests.CountingEmbeddings();
        var lexical = new DocumentationSearch(client, embeddings, new() { Mode = "lexical" });
        while ((await lexical.SearchAsync("ZX-881", ct)).All(h => h.Id != "native-exact"))
            await Task.Delay(250, ct);
        Assert.Equal("native-exact", Assert.Single(await lexical.SearchAsync("ZX-881", ct)).Id);
        Assert.Equal(0, embeddings.Calls);
        var hybrid = new DocumentationSearch(client, embeddings, new() { Mode = "hybrid_normalized", VectorWeight = .1 });
        var hits = await hybrid.SearchAsync("ZX-881", ct);
        Assert.Equal("native-exact", hits[0].Id);
        Assert.DoesNotContain(hits, h => h.Id == "native-hidden");
        Assert.True(hits[0].GetMatchFeature("lexical_score") > 0);

        using var model = new PatternChatClient();
        var documentation = new DocumentationSearch(client, embeddings, RetrievalSettings.ForSample());
        var provider = new TextSearchProvider(async (query, token) =>
            (await documentation.SearchAsync(query, token)).Select(hit => new TextSearchProvider.TextSearchResult
            {
                Text = hit.Fields!.Title + "\n" + hit.Fields.Body,
                SourceName = hit.Id
            }));
        var agent = model.AsAIAgent(new ChatClientAgentOptions { Name = "native-retrieval", AIContextProviders = [provider] });
        await agent.RunAsync("ZX-881", cancellationToken: ct);
        Assert.Contains(model.LastMessages, m => m.Text.Contains("Recovery instructions for ZX-881", StringComparison.Ordinal));
        Assert.DoesNotContain(model.LastMessages, m => m.Text.Contains("Unpublished", StringComparison.Ordinal));
    }
}

public sealed class AgentPersistenceFactAttribute : FactAttribute
{
    public AgentPersistenceFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("VESPA_AGENT_FRAMEWORK_INTEGRATION_TESTS") != "1")
            Skip = "Set VESPA_AGENT_FRAMEWORK_INTEGRATION_TESTS=1 to run against a dedicated Vespa container.";
    }
}
