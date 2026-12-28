using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Vespa.Models;

namespace Vespa.Feed;

public sealed partial class FeedOperations
{
    public Task<FeedResult> FeedAsync(
        IEnumerable<FeedOperation> operations,
        FeedOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operations);

        return FeedAsync(operations.ToAsyncEnumerable(cancellationToken), options, cancellationToken);
    }

    public Task<FeedResult> FeedAsync(
        IAsyncEnumerable<FeedOperation> operations,
        FeedOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operations);
        options ??= new();
        options.Validate();

        return ExecuteMixedPipelineAsync(operations, options, cancellationToken);
    }

    private async Task<FeedResult> ExecuteMixedPipelineAsync(
        IAsyncEnumerable<FeedOperation> operations,
        FeedOptions options,
        CancellationToken cancellationToken)
    {
        if (_logger is not null)
            LogPipelineStart(_logger, options.MaxConcurrency, options.BoundedCapacity);
        using var activity = VespaActivitySource.Instance.StartActivity(VespaActivitySource.FeedPipeline);
        using var pipelineCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var scheduler = new MixedFeedScheduler(options.MaxConcurrency, options.BoundedCapacity);
        var pipelineToken = pipelineCts.Token;
        var accumulator = new FeedResultAccumulator(_options.FeedMaxRetainedErrors);
        var processedCount = 0;
        var stopwatch = Stopwatch.StartNew();
        var executeOperation = ExecuteMixedOperationAsync;

        var tasks = new List<Task> { ProduceMixedFeedAsync(operations, scheduler, accumulator, pipelineToken) };
        for (var i = 0; i < options.MaxConcurrency; i++)
            tasks.Add(ConsumeAsync(scheduler, pipelineCts));

        var result = await CompletePipelineAsync(tasks, accumulator, stopwatch, cancellationToken);
        activity?.SetTag(VespaActivitySource.TagFeedCount, result.TotalOperations);
        activity?.SetTag(VespaActivitySource.TagFeedSuccess, result.SuccessCount);
        if (_logger is not null)
            LogPipelineComplete(_logger, result.SuccessCount, result.TotalOperations, stopwatch.ElapsedMilliseconds);

        return result;

        async Task ConsumeAsync(MixedFeedScheduler feedScheduler, CancellationTokenSource pipelineCancellation)
        {
            try
            {
                await foreach (var queue in feedScheduler.Ready.ReadAllAsync(pipelineToken))
                {
                    var item = feedScheduler.Take(queue);
                    var operation = item.Operation;
                    var ns = operation.Namespace ?? _options.DefaultNamespace;
                    if (await ExecuteFeedItemAsync(operation, operation.Id, executeOperation, accumulator, pipelineToken,
                        canRetry: static op => op.CanRetry) is { } error)
                    {
                        accumulator.RecordFailure(operation.Id, error, operation.Kind, operation.DocumentType, ns, item.Index);
                        if (_logger is not null)
                            LogMixedOperationFailed(_logger, operation.Kind, operation.Id, operation.DocumentType, ns, error);
                    }

                    var processed = Interlocked.Increment(ref processedCount);
                    options.OnProgress?.Invoke(new(processed, accumulator.SuccessCount, accumulator.FailureCount, operation.Id)
                    {
                        LastOperationKind = operation.Kind,
                        LastDocumentType = operation.DocumentType,
                        LastNamespace = ns,
                        OperationIndex = item.Index
                    });

                    feedScheduler.CompleteOperation(queue);
                }
            }
            catch
            {
                await pipelineCancellation.CancelAsync();

                throw;
            }
        }
    }

    private async Task ProduceMixedFeedAsync(
        IAsyncEnumerable<FeedOperation> operations,
        MixedFeedScheduler scheduler,
        FeedResultAccumulator accumulator,
        CancellationToken cancellationToken)
    {
        var count = 0;
        try
        {
            await foreach (var operation in operations.WithCancellation(cancellationToken))
            {
                ArgumentNullException.ThrowIfNull(operation);
                var key = operation.GetDocumentKey(_options.DefaultNamespace);
                await scheduler.EnqueueAsync(key, new(operation, count), cancellationToken);
                count++;
            }
        }
        finally
        {
            accumulator.SetTotalDocuments(count);
            scheduler.CompleteSource();
        }
    }

    private Task<VespaResponse> ExecuteMixedOperationAsync(FeedOperation operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return operation.ExecuteAsync(_documentOperations, _options.DefaultNamespace, cancellationToken);
    }

    private sealed class MixedFeedScheduler(int maxConcurrency, int capacity) : IDisposable
    {
        private readonly object _gate = new();
        private readonly Dictionary<FeedOperation.DocumentKey, MixedDocumentQueue> _documents = new();
        private readonly Channel<MixedDocumentQueue> _ready = Channel.CreateUnbounded<MixedDocumentQueue>(new UnboundedChannelOptions
        {
            SingleReader = maxConcurrency == 1,
            AllowSynchronousContinuations = false
        });
        // Each queued operation holds a slot, including those waiting behind an active document.
        private readonly SemaphoreSlim _slots = new(capacity, capacity);
        private bool _sourceCompleted;

        internal ChannelReader<MixedDocumentQueue> Ready => _ready.Reader;

        internal async ValueTask EnqueueAsync(FeedOperation.DocumentKey key, MixedFeedItem item, CancellationToken cancellationToken)
        {
            await _slots.WaitAsync(cancellationToken);
            lock (_gate)
            {
                if (_documents.TryGetValue(key, out var queue))
                {
                    (queue.Pending ??= new()).Enqueue(item);

                    return;
                }

                // An existing queue is already ready or owned by a consumer.
                queue = new MixedDocumentQueue(key, item);
                _documents.Add(key, queue);
                _ready.Writer.TryWrite(queue);
            }
        }

        internal MixedFeedItem Take(MixedDocumentQueue queue)
        {
            // The ready channel transfers exclusive ownership of Current to this consumer.
            _slots.Release();

            return queue.Current;
        }

        internal void CompleteOperation(MixedDocumentQueue queue)
        {
            lock (_gate)
            {
                // Return to the end of the ready channel after each operation for fairness.
                if (queue.Pending?.TryDequeue(out var next) == true)
                {
                    queue.Current = next;
                    _ready.Writer.TryWrite(queue);
                }
                else
                    _documents.Remove(queue.Key);

                CompleteIfDrained();
            }
        }

        internal void CompleteSource()
        {
            lock (_gate)
            {
                _sourceCompleted = true;
                CompleteIfDrained();
            }
        }

        // Both callers hold _gate. The dictionary includes active queues until their last operation finishes.
        private void CompleteIfDrained()
        {
            if (_sourceCompleted && _documents.Count == 0)
                _ready.Writer.TryComplete();
        }

        public void Dispose() => _slots.Dispose();
    }

    private sealed class MixedDocumentQueue(FeedOperation.DocumentKey key, MixedFeedItem first)
    {
        internal FeedOperation.DocumentKey Key { get; } = key;
        internal MixedFeedItem Current { get; set; } = first;
        internal Queue<MixedFeedItem>? Pending { get; set; }
    }

    private readonly record struct MixedFeedItem(FeedOperation Operation, int Index);

    [LoggerMessage(218, LogLevel.Error, "Failed feed operation {Kind} for {DocumentId} [{DocType}, {Namespace}]")]
    static partial void LogMixedOperationFailed(ILogger logger, FeedOperationKind kind, string documentId, string docType, string @namespace, Exception exception);
}
