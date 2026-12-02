using Vespa.Documents;
using Vespa.IntegrationTests.Fixtures;
using Vespa.Models;
using Vespa.Models.Attributes;
using Vespa.Models.Schema;
using Vespa.Testcontainers;
using Xunit;

namespace Vespa.IntegrationTests.E2E;

// Start the separate two-cluster application after other collections release their containers.
[CollectionDefinition("Selection copy", DisableParallelization = true)]
public sealed class SelectionCopyCollection { }

[Collection("Selection copy")]
[Trait("Category", "E2E")]
public sealed class TypedSelectionCopyE2ETests
{
    private const string Namespace = "copy_tenant";
    private const string Source = "source";
    private const string Destination = "destination";
    private const string DocumentType = "copy_item";

    private const string Services = """
        <services version="1.0">
          <container id="api" version="1.0">
            <document-api/>
          </container>
          <content id="source" version="1.0">
            <redundancy>1</redundancy>
            <documents><document type="copy_item" mode="store-only"/></documents>
            <nodes><node hostalias="node1" distribution-key="0"/></nodes>
          </content>
          <content id="destination" version="1.0">
            <redundancy>1</redundancy>
            <documents><document type="copy_item" mode="store-only"/></documents>
            <nodes><node hostalias="node1" distribution-key="1"/></nodes>
          </content>
        </services>
        """;

    [Fact]
    public async Task TypedCopy_PreservesSourceAndCopiesOnlyMatchingDocumentsAcrossClusters()
    {
        if (!VespaFixture.IntegrationEnabled) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(7));
        var token = deadline.Token;

        await using var container = new VespaContainer(VespaFixture.Image);
        await container.StartAsync(token);
        // CreateClient makes the container responsible for disposing both the client and its HTTP transport.
        var client = container.CreateClient(Namespace);
        await client.Admin.DeploySchemaAsync<CopyItem>(new() { CustomServicesXml = Services }, cancellationToken: token);
        await WaitForClustersAsync(client, token);

        var documents = client.Documents;
        var items = Enumerable.Range(0, 130).Select(i => new CopyItem
        {
            Batch = i switch { 0 or 1 => "automatic", 2 => "leave", _ => "manual" },
            Sequence = i
        }).ToArray();
        var writeToSource = new DocumentRequestOptions { Route = $"[Content:cluster={Source}]" };
        await Parallel.ForEachAsync(items, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = token },
            async (item, ct) =>
            {
                await documents.PutAsync(Id(item), item, documentType: DocumentType,
                    requestOptions: writeToSource, cancellationToken: ct);
            });

        var probeId = Id(items[0]);
        var sourceDoc = await documents.GetAsync<CopyItem>(probeId, requestOptions: new() { Cluster = Source }, cancellationToken: token);
        Assert.Equal(items[0], sourceDoc?.Fields);
        Assert.Null(await documents.GetAsync<CopyItem>(probeId, requestOptions: new() { Cluster = Destination }, cancellationToken: token));
        await AssertContentsAsync(documents, Destination, [], token);

        var automatic = await documents.CopyBySelectionAsync<CopyItem>(cluster: Source, destinationCluster: Destination,
            selection: p => p.Batch == "automatic", cancellationToken: token);
        Assert.True(automatic.IsSuccess);
        Assert.Equal(2L, automatic.DocumentCount);
        await AssertContentsAsync(documents, Destination, items.Where(p => p.Batch == "automatic"), token);

        // A short first chunk encourages a continuation, but Vespa may finish within its time target.
        var batch = "manual";
        var frozen = DocumentSelection.For<CopyItem>(p => p.Batch == batch);
        var page = await documents.CopyBySelectionPageAsync<CopyItem>(cluster: Source, destinationCluster: Destination,
            selection: p => p.Batch == batch, requestOptions: new() { TimeChunk = TimeSpan.FromMilliseconds(1) }, cancellationToken: token);
        var total = page.DocumentCount;
        batch = "leave";
        while (!page.IsComplete)
        {
            page = await documents.CopyBySelectionPageAsync<CopyItem>(cluster: Source, destinationCluster: Destination,
                rawSelection: frozen, continuation: page.Continuation, cancellationToken: token);
            total += page.DocumentCount;
        }

        Assert.Equal(items.LongCount(p => p.Batch == "manual"), total);
        await AssertContentsAsync(documents, Destination, items.Where(p => p.Batch != "leave"), token);
        await AssertContentsAsync(documents, Source, items, token);
    }

    [Fact]
    public async Task SelectionPaths_RestrictGroupsAndReachOtherNamespacesAtRoot()
    {
        if (!VespaFixture.IntegrationEnabled) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        var ct = deadline.Token;
        await using var container = new VespaContainer(VespaFixture.Image);
        await container.StartAsync(ct);
        var client = container.CreateClient(Namespace);
        await client.Admin.DeploySchemaAsync<CopyItem>(new() { CustomServicesXml = Services }, cancellationToken: ct);
        await WaitForClustersAsync(client, ct);
        var documents = client.Documents;
        var sourceRoute = new DocumentRequestOptions { Route = $"[Content:cluster={Source}]" };
        const string otherNamespace = "other_tenant";

        var group = $"id:{Namespace}:{DocumentType}:g=team_a:group-document";
        var otherGroup = $"id:{Namespace}:{DocumentType}:g=team_b:other-group";
        var number = $"id:{Namespace}:{DocumentType}:n=117:number-document";
        var otherNumber = $"id:{Namespace}:{DocumentType}:n=349:other-number";
        var root = $"id:{Namespace}:{DocumentType}::local-namespace";
        var otherRoot = $"id:{otherNamespace}:{DocumentType}::other-namespace";
        foreach (var (id, ns, batch) in new[]
        {
            (group, Namespace, "scoped"), (otherGroup, Namespace, "scoped"),
            (number, Namespace, "scoped"), (otherNumber, Namespace, "scoped"),
            (root, Namespace, "root"), (otherRoot, otherNamespace, "root")
        })
            await documents.PutAsync(id, new CopyItem { Batch = batch, Sequence = 1 },
                DocumentType, ns, requestOptions: sourceRoute, cancellationToken: ct);

        var updated = await documents.UpdateBySelectionAsync<CopyItem>(
            update => update.Field(p => p.Sequence, FieldOp.Assign(2)),
            selection: p => p.Batch == "scoped", cluster: Source,
            requestOptions: new() { Group = "team_a" }, cancellationToken: ct);
        Assert.Equal(1, updated.DocumentCount);
        await WaitForSourceAsync(group, Namespace, expectedSequence: 2);
        Assert.Equal(1, (await ReadAsync(otherGroup, Namespace, Source))?.Sequence);

        var copied = await documents.CopyBySelectionAsync<CopyItem>(Source, Destination,
            p => p.Batch == "scoped", requestOptions: new() { Number = 117 }, cancellationToken: ct);
        Assert.Equal(1, copied.DocumentCount);
        Assert.Equal(1, (await ReadAsync(number, Namespace, Destination))?.Sequence);
        Assert.Null(await ReadAsync(otherNumber, Namespace, Destination));

        var removed = await documents.DeleteBySelectionAsync<CopyItem>(selection: p => p.Batch == "scoped",
            cluster: Source, requestOptions: new() { Number = 117 }, cancellationToken: ct);
        Assert.Equal(1, removed.DocumentCount);
        await WaitForSourceAsync(number, Namespace, expectedSequence: null);
        Assert.Equal(1, (await ReadAsync(otherNumber, Namespace, Source))?.Sequence);

        var rootCopy = await documents.CopyAllBySelectionAsync<CopyItem>(
            Source, Destination, p => p.Batch == "root", cancellationToken: ct);
        Assert.Equal(2, rootCopy.DocumentCount);
        List<string> ids = [];
        var completed = false;
        await foreach (var item in documents.VisitAllJsonlEventsAsync<CopyItem, CopyItem>(
                           Destination, p => p.Batch == "root", cancellationToken: ct))
        {
            if (item.Document is { } doc)
                ids.Add(doc.FullId);
            if (item.Checkpoint is { IsComplete: true, PercentFinished: 100 })
                completed = true;
        }
        Assert.Equal(new[] { root, otherRoot }.Order(), ids.Order());
        Assert.True(completed);

        var rootDelete = await documents.DeleteAllBySelectionAsync<CopyItem>(
            Source, p => p.Batch == "root", cancellationToken: ct);
        Assert.Equal(2, rootDelete.DocumentCount);
        await WaitForSourceAsync(root, Namespace, expectedSequence: null);
        await WaitForSourceAsync(otherRoot, otherNamespace, expectedSequence: null);
        Assert.Equal(1, (await ReadAsync(otherRoot, otherNamespace, Destination))?.Sequence);
        Assert.Equal(1, (await ReadAsync(otherGroup, Namespace, Source))?.Sequence);

        async Task<CopyItem?> ReadAsync(string id, string ns, string cluster) =>
            (await documents.GetAsync<CopyItem>(id, DocumentType, ns, requestOptions: new() { Cluster = cluster },
                cancellationToken: ct))?.Fields;

        async Task WaitForSourceAsync(string id, string ns, int? expectedSequence)
        {
            for (var attempt = 0; attempt < 50; attempt++)
            {
                if ((await ReadAsync(id, ns, Source))?.Sequence == expectedSequence)
                    return;
                await Task.Delay(200, ct);
            }

            Assert.Equal(expectedSequence, (await ReadAsync(id, ns, Source))?.Sequence);
        }
    }

    private static async Task WaitForClustersAsync(VespaClient client, CancellationToken cancellationToken)
    {
        while (true)
        {
            if (await client.IsReadyAsync(cancellationToken))
            {
                try
                {
                    foreach (var cluster in new[] { Source, Destination })
                        await client.Documents.GetAsync<CopyItem>("readiness",
                            requestOptions: new() { Cluster = cluster }, cancellationToken: cancellationToken);

                    return;
                }
                catch (VespaException ex) when (ex.StatusCode is 429 or 503 or 504)
                {
                    // The HTTP container is up while the content cluster is still converging.
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        }
    }

    private static async Task AssertContentsAsync(IDocumentOperations documents, string cluster,
        IEnumerable<CopyItem> expected, CancellationToken cancellationToken)
    {
        var actual = new Dictionary<string, CopyItem>();
        await foreach (var doc in documents.VisitAsync<CopyItem>(DocumentType, cluster: cluster, @namespace: Namespace,
                           cancellationToken: cancellationToken))
            actual.Add(doc.FullId, Assert.IsType<CopyItem>(doc.Fields));
        var wanted = expected.ToDictionary(item => $"id:{Namespace}:{DocumentType}::{Id(item)}");
        Assert.Equal(wanted.OrderBy(pair => pair.Key, StringComparer.Ordinal), actual.OrderBy(pair => pair.Key, StringComparer.Ordinal));
    }

    private static string Id(CopyItem item) => $"item-{item.Sequence}";

    // The client supplies its default namespace for all model-aware writes and selection requests.
    [VespaDocument(DocumentType, Mode = DocumentMode.StoreOnly)]
    private sealed record CopyItem
    {
        [VespaField(IndexingMode = IndexingMode.Summary)]
        public string Batch { get; init; } = "";
        [VespaField(IndexingMode = IndexingMode.Summary)]
        public int Sequence { get; init; }
    }
}
