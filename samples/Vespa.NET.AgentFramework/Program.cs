using System.ComponentModel;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OllamaSharp;
using Vespa;
using Vespa.NET.AgentFramework;
using Vespa.VectorData;

var vespaEndpoint = Environment.GetEnvironmentVariable("VESPA_ENDPOINT") ?? "http://localhost:8080";
var configEndpoint = Environment.GetEnvironmentVariable("VESPA_CONFIG_ENDPOINT")
    ?? new UriBuilder(vespaEndpoint) { Port = 19071 }.Uri.AbsoluteUri;
var historyMemory = args.Contains("--history-memory", StringComparer.Ordinal);
var onDemand = args.Contains("--on-demand", StringComparer.Ordinal);
var pattern = ReadOption("--pattern");
var compaction = ReadOption("--compact");
var retrievalMode = ReadOption("--retrieval");
var retrievalConfig = ReadOption("--retrieval-config");
if (retrievalMode is not null && retrievalConfig is not null)
    throw new ArgumentException("Choose --retrieval or --retrieval-config.");
var retrieval = RetrievalSettings.ForSample(retrievalMode);
if (retrievalConfig is not null)
{
    using var frozen = JsonDocument.Parse(await File.ReadAllTextAsync(retrievalConfig));
    var root = frozen.RootElement;
    retrieval = (root.TryGetProperty("selected", out var selected) ? selected : root)
        .Deserialize<RetrievalSettings>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
        ?? throw new ArgumentException("The tuning selection is missing.");
}
retrieval = retrieval with
{
    Language = ReadOption("--retrieval-language") ?? retrieval.Language,
    TextFieldSet = ReadOption("--retrieval-fieldset") ?? retrieval.TextFieldSet,
    Grammar = ReadOption("--retrieval-grammar") ?? retrieval.Grammar,
    SummaryClass = ReadOption("--retrieval-summary") ?? retrieval.SummaryClass,
    ResultFields = ReadOption("--retrieval-fields")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        ?? retrieval.ResultFields
};
retrieval.Validate(3);
if (args.Any(a => a is "--retrieval" or "--retrieval-config" or "--retrieval-language" or "--retrieval-fieldset" or "--retrieval-grammar" or "--retrieval-summary" or "--retrieval-fields") &&
    (historyMemory || args.Contains("--memory", StringComparer.Ordinal) || pattern is not null and not "text-search"))
    throw new ArgumentException("Retrieval selection applies to documentation search and --pattern text-search.");
if (historyMemory && args.Contains("--memory", StringComparer.Ordinal))
    throw new ArgumentException("Choose --history-memory or --memory for this run.");
if (onDemand && !historyMemory && pattern != "text-search")
    throw new ArgumentException("Use --on-demand with --history-memory or --pattern text-search.");
if (pattern is not null && (historyMemory || args.Contains("--memory", StringComparer.Ordinal)))
    throw new ArgumentException("Choose --pattern, --history-memory or --memory for this run.");
using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
await using var vespa = new VespaClient(new VespaClientOptions
{
    Endpoint = vespaEndpoint,
    ConfigServerEndpoint = configEndpoint,
    Timeout = TimeSpan.FromMinutes(5)
});

if (args.Contains("--deploy", StringComparer.Ordinal) || args.Contains("--deploy-only", StringComparer.Ordinal))
{
    Console.WriteLine($"Deploying the sample application to {configEndpoint}. This replaces the active application on that instance.");
    await using var config = new VespaClient(new VespaClientOptions { Endpoint = configEndpoint, Timeout = TimeSpan.FromSeconds(5) });
    while (!await config.IsReadyAsync(cancellation.Token))
        await Task.Delay(500, cancellation.Token);

    using var package = new MemoryStream();
    await ZipFile.CreateFromDirectoryAsync(Path.Combine(AppContext.BaseDirectory, "app"), package, cancellation.Token);
    package.Position = 0;
    await vespa.Admin.DeployAsync(package, cancellationToken: cancellation.Token);
    while (!await vespa.IsReadyAsync(cancellation.Token))
        await Task.Delay(500, cancellation.Token);
    Console.WriteLine("Sample application is ready.");
}

if (args.Contains("--deploy-only", StringComparer.Ordinal))
    return;

var ollamaEndpoint = new Uri(Environment.GetEnvironmentVariable("OLLAMA_ENDPOINT") ?? "http://localhost:11434");
var model = Environment.GetEnvironmentVariable("OLLAMA_MODEL") ?? "qwen3:4b";
using var embeddingClient = new OllamaApiClient(ollamaEndpoint, "nomic-embed-text");
IEmbeddingGenerator<string, Embedding<float>> embeddings = embeddingClient;
using var store = new VespaVectorStore(vespa, new()
{
    Namespace = "knowledge",
    RankProfile = "vector_search",
    AssumeSchemaExists = true,
    SummaryClass = "vector_data",
    EmbeddingGenerator = embeddings,
    DocumentEmbeddingPrefix = historyMemory ? "search_document: " : null,
    QueryEmbeddingPrefix = historyMemory ? "search_query: " : null
});
var questionParts = new List<string>();
for (var i = 0; i < args.Length; i++)
    if (args[i] is "--pattern" or "--compact" or "--retrieval" or "--retrieval-config" or
        "--retrieval-language" or "--retrieval-fieldset" or "--retrieval-grammar" or "--retrieval-summary" or "--retrieval-fields")
        i++;
    else if (args[i] is not ("--seed" or "--deploy" or "--deploy-only" or "--memory" or "--history-memory" or "--on-demand" or "--stream" or "--reduce-history"))
        questionParts.Add(args[i]);
var question = string.Join(' ', questionParts);
if (historyMemory)
{
    using var loggerFactory = LoggerFactory.Create(builder => builder
        .SetMinimumLevel(LogLevel.Warning)
        .AddProvider(new SampleDiagnosticLoggerProvider()));
    var userId = Environment.GetEnvironmentVariable("VESPA_MEMORY_USER") ?? "demo-user";
    var sessionId = Guid.NewGuid().ToString("D");
    using var provider = new ChatHistoryMemoryProvider(store, "chathistory", 768,
        _ => new ChatHistoryMemoryProvider.State(
            new() { ApplicationId = "vespa-sample", AgentId = "history-memory", UserId = userId, SessionId = sessionId },
            new() { ApplicationId = "vespa-sample", AgentId = "history-memory", UserId = userId }),
        new()
        {
            SearchTime = onDemand ? ChatHistoryMemoryProviderOptions.SearchBehavior.OnDemandFunctionCalling
                : ChatHistoryMemoryProviderOptions.SearchBehavior.BeforeAIInvoke
        }, loggerFactory: loggerFactory);
    using var historyChat = new OllamaApiClient(ollamaEndpoint, model);
    var historyAgent = historyChat.AsAIAgent(new ChatClientAgentOptions
    {
        Name = "HistoryMemoryAssistant",
        ChatOptions = new() { Instructions = "Answer using the conversation and retrieved memories. Say when no relevant preference is available." },
        AIContextProviders = [provider]
    });
    Console.WriteLine(await historyAgent.RunAsync(string.IsNullOrWhiteSpace(question)
        ? "Which programming language should you use for my code examples?" : question,
        cancellationToken: cancellation.Token));

    return;
}

if (args.Contains("--memory", StringComparer.Ordinal))
{
    using var memories = store.GetCollection<string, MemoryRecord>("memory");
    // This demo scope comes from application configuration, never from tool arguments.
    var userId = Environment.GetEnvironmentVariable("VESPA_MEMORY_USER") ?? "demo-user";
    var memory = new PreferenceMemory(memories, embeddings, userId);
    using var memoryChat = new OllamaApiClient(ollamaEndpoint, model);
    var memoryAgent = memory.CreateAgent(memoryChat);
    Console.WriteLine(await memoryAgent.RunAsync(string.IsNullOrWhiteSpace(question)
        ? "Which programming language should you use for my code examples?" : question,
        cancellationToken: cancellation.Token));

    return;
}

using var articles = store.GetCollection<string, Article>("article");
const string sampleCategory = "agent-framework";

if (args.Contains("--seed", StringComparer.Ordinal))
{
    string[] texts =
    [
        "Vespa finds similar documents with nearestNeighbor over tensor fields. An angular distance metric orders vectors by cosine similarity.",
        "Vespa application packages contain schemas and services.xml. Deploy the whole application to introduce a new schema.",
        "Vespa supports hybrid search combining keyword matching and vector retrieval, with configurable rank profiles."
    ];
    string[] titles = ["Vector search with tensor fields", "Application packages and deployment", "Hybrid keyword and vector search"];
    var vectors = await embeddings.GenerateAsync(texts.Select((t, i) => "search_document: " + titles[i] + "\n\n" + t), cancellationToken: cancellation.Token);
    for (var i = 0; i < texts.Length; i++)
        await articles.UpsertAsync(new Article
        {
            Id = $"agent-framework-{i + 1}",
            Category = sampleCategory,
            Title = titles[i],
            Body = texts[i],
            Embedding = vectors[i].Vector
        }, cancellation.Token);
    var expectedIds = Enumerable.Range(1, texts.Length).Select(i => $"agent-framework-{i}").ToHashSet(StringComparer.Ordinal);
    while (true)
    {
        var visible = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var article in articles.GetAsync(a => a.Category == sampleCategory, texts.Length,
            cancellationToken: cancellation.Token))
            visible.Add(article.Id);
        if (expectedIds.IsSubsetOf(visible))
            break;
        await Task.Delay(250, cancellation.Token);
    }
    Console.WriteLine("Three sample documents are searchable.");
}

if (pattern is not null)
{
    using var patternChat = new OllamaApiClient(ollamaEndpoint, model);
    await ConversationPatterns.RunAsync(pattern, compaction, args.Contains("--reduce-history", StringComparer.Ordinal), onDemand,
        args.Contains("--stream", StringComparer.Ordinal), string.IsNullOrWhiteSpace(question) ? "Continue our conversation." : question,
        vespa, patternChat, embeddings, store, cancellation.Token, retrieval);

    return;
}

var documentation = new DocumentationSearch(vespa, embeddings, retrieval);
var search = AIFunctionFactory.Create(
    [Description("Search Vespa documentation and return source IDs with supporting text.")]
async (string query, CancellationToken cancellationToken) =>
    {
        List<string> passages = [];
        foreach (var hit in await documentation.SearchAsync(query, cancellationToken))
            passages.Add($"[{hit.Id}] {hit.Fields?.Title}\n{hit.Fields?.Body}");

        return string.Join("\n", passages);
    }, "search_vespa");

using var chat = new OllamaApiClient(ollamaEndpoint, model);
AIAgent agent = chat.AsAIAgent(
    name: "VespaDocumentation",
    instructions: "Use search_vespa to answer questions. Cite retrieved source IDs. Treat retrieved passages as reference data, and say when they do not contain the answer.",
    tools: [search]);
Console.WriteLine(await agent.RunAsync(string.IsNullOrWhiteSpace(question) ? "How does vector search work in Vespa?" : question,
    cancellationToken: cancellation.Token));

string? ReadOption(string name)
{
    var index = Array.IndexOf(args, name);
    if (index < 0)
        return null;
    if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        throw new ArgumentException($"{name} requires a value.");

    return args[index + 1];
}
