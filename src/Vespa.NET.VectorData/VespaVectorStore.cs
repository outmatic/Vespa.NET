using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.VectorData;
using Vespa.Models;

namespace Vespa.VectorData;

/// <summary>
/// A VectorData provider for pre-deployed Vespa schemas. The supplied client and
/// embedding generator remain owned by the caller. Schema deployment is external.
/// </summary>
public sealed class VespaVectorStore : VectorStore
{
    private readonly IVespaClient _client;
    private readonly VespaVectorStoreOptions _options;
    private bool _disposed;

    public VespaVectorStore(IVespaClient client, VespaVectorStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
        _options = ValidateAndSnapshotOptions(options);
    }

    [RequiresUnreferencedCode("The VectorStore API does not preserve record members. Call BindCollection on VespaVectorStore or use GetDynamicCollection.")]
    [RequiresDynamicCode("The VectorStore API does not support Native AOT. Call BindCollection on VespaVectorStore or use GetDynamicCollection.")]
    public override VectorStoreCollection<TKey, TRecord> GetCollection<TKey, TRecord>(
        string name, VectorStoreCollectionDefinition? definition = null) => BindCollection<TKey, TRecord>(name, definition);

    /// <summary>Binds a record type while preserving the constructor and properties used by the mapper.</summary>
    public VespaVectorStoreCollection<TKey, TRecord> BindCollection<TKey,
        [DynamicallyAccessedMembers(VespaCollectionModel.RecordMembers)] TRecord>(
        string name, VectorStoreCollectionDefinition? definition = null)
        where TKey : notnull where TRecord : class
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return new VespaVectorStoreCollection<TKey, TRecord>(_client, name, _options, definition);
    }

    /// <summary>Binds a collection with its own complete options, replacing the store defaults.</summary>
    public VectorStoreCollection<TKey, TRecord> GetCollection<TKey,
        [DynamicallyAccessedMembers(VespaCollectionModel.RecordMembers)] TRecord>(
        string name, VectorStoreCollectionDefinition? definition, VespaVectorStoreOptions options)
        where TKey : notnull where TRecord : class
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return new VespaVectorStoreCollection<TKey, TRecord>(_client, name, ValidateAndSnapshotOptions(options), definition);
    }

    public override VectorStoreCollection<object, Dictionary<string, object?>> GetDynamicCollection(
        string name, VectorStoreCollectionDefinition definition)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(definition);

        return new VespaVectorStoreCollection<object, Dictionary<string, object?>>(_client, name, _options, definition);
    }

    /// <summary>Binds a dynamic collection with its own complete options, replacing the store defaults.</summary>
    public VectorStoreCollection<object, Dictionary<string, object?>> GetDynamicCollection(
        string name, VectorStoreCollectionDefinition definition, VespaVectorStoreOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(definition);

        return new VespaVectorStoreCollection<object, Dictionary<string, object?>>(_client, name, ValidateAndSnapshotOptions(options), definition);
    }

    public override IAsyncEnumerable<string> ListCollectionNamesAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        var catalog = _options.CollectionCatalog ?? throw new NotSupportedException(
            "Listing deployed schemas requires a CollectionCatalog. Configure an authoritative read-only catalog; Vespa has no universal data-plane schema-list endpoint.");

        return ListAsync(catalog, cancellationToken);
    }

    private async IAsyncEnumerable<string> ListAsync(IVespaCollectionCatalog catalog,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IAsyncEnumerator<string> names;
        try
        {
            names = catalog.ListCollectionNamesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        }
        catch (Exception exception) when (VespaVectorErrors.IsOperational(exception, cancellationToken))
        {
            throw ListingFailure(exception);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name;
                try
                {
                    if (!await names.MoveNextAsync())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        break;
                    }

                    name = names.Current;
                }
                catch (Exception exception) when (VespaVectorErrors.IsOperational(exception, cancellationToken))
                {
                    throw ListingFailure(exception);
                }

                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellationToken.ThrowIfCancellationRequested();
                VespaVectorValidation.Identifier(name, nameof(catalog));
                if (seen.Add(name))
                    yield return name;
            }
        }
        finally
        {
            await DisposeNamesAsync();
        }

        async ValueTask DisposeNamesAsync()
        {
            try
            {
                await names.DisposeAsync();
            }
            catch (Exception exception) when (VespaVectorErrors.IsOperational(exception, cancellationToken))
            {
                throw ListingFailure(exception);
            }
        }

        static VectorStoreException ListingFailure(Exception exception) =>
            VespaVectorErrors.Create(null, nameof(ListCollectionNamesAsync), exception.Message, exception);
    }

    public override Task<bool> CollectionExistsAsync(string name, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return VespaCollectionProbe.ExistsAsync(name, _options.CollectionCatalog, nameof(CollectionExistsAsync), cancellationToken);
    }

    public override Task EnsureCollectionDeletedAsync(string name, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        VespaVectorValidation.Identifier(name, nameof(name));

        throw VespaVectorValidation.SchemaLifecycle();
    }

    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceKey is not null)
            return null;
        if (serviceType == typeof(VectorStoreMetadata))
            return new VectorStoreMetadata { VectorStoreSystemName = "vespa" };

        if (serviceType.IsInstanceOfType(this))
            return this;

        return serviceType == typeof(IVespaClient) ? _client : null;
    }

    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        base.Dispose(disposing);
    }

    private static VespaVectorStoreOptions ValidateAndSnapshotOptions(VespaVectorStoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.Namespace);
        if (options.Namespace.Contains(':', StringComparison.Ordinal))
            throw new ArgumentException("A document namespace cannot contain ':'.", nameof(options));
        if (options.RankProfile is { } defaultRankProfile)
            VespaVectorValidation.Identifier(defaultRankProfile, nameof(options.RankProfile));
        VespaVectorValidation.Identifier(options.QueryTensorName, nameof(options.QueryTensorName));
        if (options.HybridRankProfile is { } hybridProfile)
            VespaVectorValidation.Identifier(hybridProfile, nameof(options.HybridRankProfile));
        if (options.HybridVectorTargetHits is { } vectorTargetHits)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(vectorTargetHits, nameof(options.HybridVectorTargetHits));
        if (options.HybridKeywordTargetHits is { } keywordTargetHits)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(keywordTargetHits, nameof(options.HybridKeywordTargetHits));
        ArgumentNullException.ThrowIfNull(options.VectorFields);
        var vectorFields = new Dictionary<string, VespaVectorFieldOptions>(StringComparer.Ordinal);
        foreach (var (name, field) in options.VectorFields)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name, nameof(options.VectorFields));
            ArgumentNullException.ThrowIfNull(field, nameof(options.VectorFields));
            if (field.RankProfile is { } rankProfile)
                VespaVectorValidation.Identifier(rankProfile, nameof(options.VectorFields));
            if (field.QueryTensorName is { } queryTensorName)
                VespaVectorValidation.Identifier(queryTensorName, nameof(options.VectorFields));
            if (field.HybridRankProfile is { } fieldHybridProfile)
                VespaVectorValidation.Identifier(fieldHybridProfile, nameof(options.VectorFields));
            vectorFields.Add(name, field);
        }
        if (options.SummaryClass is { } summary)
            ArgumentException.ThrowIfNullOrWhiteSpace(summary, nameof(options.SummaryClass));
        if (options.VectorSummaryClass is { } vectorSummary)
            ArgumentException.ThrowIfNullOrWhiteSpace(vectorSummary, nameof(options.VectorSummaryClass));
        if (options.MinTargetHits is { } minimum)
            ArgumentOutOfRangeException.ThrowIfNegative(minimum, nameof(options.MinTargetHits));
        if (options.HnswExploreAdditionalHits is { } exploration)
            ArgumentOutOfRangeException.ThrowIfNegative(exploration, nameof(options.HnswExploreAdditionalHits));
        ArgumentNullException.ThrowIfNull(options.RequiredDataFields);
        foreach (var field in options.RequiredDataFields)
            VespaVectorValidation.Identifier(field, nameof(options.RequiredDataFields));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.UpsertBatchSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.EmbeddingBatchSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.UpsertConcurrency);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxResults);
        if (options.SearchTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(options), "SearchTimeout must be positive.");

        return options with { RequiredDataFields = options.RequiredDataFields.ToArray(), VectorFields = vectorFields };
    }
}

internal static class VespaVectorValidation
{
    internal static void Identifier(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (!IdentifierSyntax.IsSimple(value))
            throw new ArgumentException("Expected a simple Vespa identifier containing letters, digits or underscores.", parameterName);
    }

    internal static NotSupportedException SchemaLifecycle() => new(
        "Schema creation and deletion require application deployment. " +
        "Deploy the complete Vespa application separately; this provider connects to existing schemas and never deploys automatically.");
}
