using System.Collections.Concurrent;
using System.Diagnostics;
using Moq;
using Vespa;
using Vespa.Documents;
using Vespa.Feed;
using Vespa.Models;
using Vespa.Tests.Helpers;
using Xunit;

namespace Vespa.Tests.Unit;

/// <summary>
/// Tests for FeedOperations covering bulk operations, concurrency control, and thread-safety
/// </summary>
public class FeedOperationsTests
{
    private readonly Mock<IDocumentOperations> _mockDocOps;
    private readonly VespaClientOptions _options;
    private readonly FeedOperations _feedOps;

    public FeedOperationsTests()
    {
        _mockDocOps = new Mock<IDocumentOperations>();
        _options = new VespaClientOptions
        {
            Endpoint = "http://localhost:8080",
            DefaultNamespace = "test"
        };
        _feedOps = new FeedOperations(_mockDocOps.Object, _options);
    }

    #region BulkPutAsync Basic Tests (7 tests)

    [Fact]
    public async Task BulkPutAsync_WithValidDocuments_ReturnsSuccessResult()
    {
        // Arrange
        var documents = new[]
        {
            TestDataFactory.CreateFeedDocument("doc-1", new { name = "Test 1" }),
            TestDataFactory.CreateFeedDocument("doc-2", new { name = "Test 2" }),
            TestDataFactory.CreateFeedDocument("doc-3", new { name = "Test 3" })
        };

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        // Act
        var result = await _feedOps.BulkPutAsync(documents, "testdoc");

        // Assert
        Assert.Equal(3, result.TotalDocuments);
        Assert.Equal(3, result.SuccessCount);
        Assert.Equal(0, result.FailureCount);
        Assert.True(result.IsSuccess);
        Assert.Equal(1.0, result.SuccessRate);
        Assert.Empty(result.Errors);
        Assert.True(result.Duration > TimeSpan.Zero);
    }

    [Fact]
    public async Task BulkPutAsync_WithEmptyList_ReturnsEmptyResult()
    {
        // Arrange
        var documents = Array.Empty<FeedDocument<object>>();

        // Act
        var result = await _feedOps.BulkPutAsync(documents, "testdoc");

        // Assert
        Assert.Equal(0, result.TotalDocuments);
        Assert.Equal(0, result.SuccessCount);
        Assert.Equal(0, result.FailureCount);
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task BulkPutAsync_MixedSuccessFailure_CountsCorrectly()
    {
        // Arrange
        var documents = new[]
        {
            TestDataFactory.CreateFeedDocument("doc-1", new { name = "Test 1" }),
            TestDataFactory.CreateFeedDocument("doc-2", new { name = "Test 2" }),
            TestDataFactory.CreateFeedDocument("doc-3", new { name = "Test 3" })
        };

        // Setup: doc-2 fails, others succeed
        _mockDocOps
            .Setup(d => d.PutAsync(It.Is<string>(id => id == "doc-2"), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new VespaException("Test error", statusCode: 500));

        _mockDocOps
            .Setup(d => d.PutAsync(It.Is<string>(id => id != "doc-2"), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true });

        // Act
        var result = await _feedOps.BulkPutAsync(documents, "testdoc");

        // Assert
        Assert.Equal(3, result.TotalDocuments);
        Assert.Equal(2, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
        Assert.False(result.IsSuccess);
        Assert.Equal(2.0 / 3.0, result.SuccessRate);
        Assert.Single(result.Errors);
        Assert.Equal("doc-2", result.Errors.First().DocumentId);
        Assert.Equal(500, result.Errors.First().StatusCode);
    }

    [Fact]
    public async Task BulkPutAsync_AllFailures_ReturnsFailureResult()
    {
        // Arrange
        var documents = new[]
        {
            TestDataFactory.CreateFeedDocument("doc-1", new { name = "Test 1" }),
            TestDataFactory.CreateFeedDocument("doc-2", new { name = "Test 2" })
        };

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new VespaException("Test error", statusCode: 500));

        // Act
        var result = await _feedOps.BulkPutAsync(documents, "testdoc");

        // Assert
        Assert.Equal(2, result.TotalDocuments);
        Assert.Equal(0, result.SuccessCount);
        Assert.Equal(2, result.FailureCount);
        Assert.False(result.IsSuccess);
        Assert.Equal(0.0, result.SuccessRate);
        Assert.Equal(2, result.Errors.Count);
    }

    [Fact]
    public async Task BulkPutAsync_WithNullDocuments_ThrowsArgumentNullException()
    {
        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            _feedOps.BulkPutAsync<object>(null!, "testdoc"));
    }

    [Fact]
    public async Task BulkPutAsync_WithNullDocumentType_ThrowsArgumentException()
    {
        // Arrange
        var documents = new[] { TestDataFactory.CreateFeedDocument("doc-1", new { }) };

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            _feedOps.BulkPutAsync(documents, null!));
    }

    [Fact]
    public async Task BulkPutAsync_WithZeroMaxConcurrency_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        var documents = new[] { TestDataFactory.CreateFeedDocument("doc-1", new { }) };

        // Act & Assert
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _feedOps.BulkPutAsync(documents, "testdoc", maxConcurrency: 0));
    }

    #endregion

    #region Concurrency Control Tests (6 tests)

    [Fact]
    public async Task BulkPutAsync_RespectsMaxConcurrency()
    {
        // Arrange
        var documents = Enumerable.Range(0, 100)
            .Select(i => TestDataFactory.CreateFeedDocument($"doc-{i}", new { value = i }))
            .ToList();

        var concurrentCount = 0;
        var maxObservedConcurrency = 0;
        var lockObj = new object();

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                lock (lockObj)
                {
                    concurrentCount++;
                    maxObservedConcurrency = Math.Max(maxObservedConcurrency, concurrentCount);
                }

                await Task.Delay(10); // Simulate work

                lock (lockObj)
                {
                    concurrentCount--;
                }

                return new VespaResponse { IsSuccess = true, StatusCode = 200 };
            });

        // Act
        var result = await _feedOps.BulkPutAsync(documents, "testdoc", maxConcurrency: 5);

        // Assert
        Assert.True(maxObservedConcurrency <= 5,
            $"Observed {maxObservedConcurrency} concurrent operations, expected max 5");
        Assert.Equal(100, result.SuccessCount);
    }

    [Fact]
    public async Task BulkPutAsync_SuccessCounter_IsThreadSafe()
    {
        // Arrange
        var documents = Enumerable.Range(0, 100)
            .Select(i => TestDataFactory.CreateFeedDocument($"doc-{i}", new { value = i }))
            .ToList();

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Delay(1); // Small delay to increase chance of race conditions

                return new VespaResponse { IsSuccess = true };
            });

        // Act
        var result = await _feedOps.BulkPutAsync(documents, "testdoc", maxConcurrency: 20);

        // Assert - If counter wasn't thread-safe, we might get wrong count
        Assert.Equal(100, result.SuccessCount);
        Assert.Equal(0, result.FailureCount);
    }

    [Fact]
    public async Task BulkPutAsync_FailureCounter_IsThreadSafe()
    {
        // Arrange
        var documents = Enumerable.Range(0, 100)
            .Select(i => TestDataFactory.CreateFeedDocument($"doc-{i}", new { value = i }))
            .ToList();

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Delay(1);

                throw new Exception("Test error");
            });

        // Act
        var result = await _feedOps.BulkPutAsync(documents, "testdoc", maxConcurrency: 20);

        // Assert
        Assert.Equal(0, result.SuccessCount);
        Assert.Equal(100, result.FailureCount);
    }

    [Fact]
    public async Task BulkPutAsync_ErrorList_IsThreadSafe()
    {
        // Arrange
        var documents = Enumerable.Range(0, 50)
            .Select(i => TestDataFactory.CreateFeedDocument($"doc-{i}", new { value = i }))
            .ToList();

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                await Task.Delay(1);

                throw new VespaException("Test error", statusCode: 500);
            });

        // Act
        var result = await _feedOps.BulkPutAsync(documents, "testdoc", maxConcurrency: 10);

        // Assert - All errors should be captured without list corruption
        Assert.Equal(50, result.Errors.Count);
        Assert.All(result.Errors, error =>
        {
            Assert.NotNull(error.DocumentId);
            Assert.StartsWith("doc-", error.DocumentId);
            Assert.Equal(500, error.StatusCode);
        });
    }

    [Fact]
    public async Task BulkPutAsync_SemaphoreReleasedOnException()
    {
        // Arrange
        var documents = new[]
        {
            TestDataFactory.CreateFeedDocument("doc-1", new { }),
            TestDataFactory.CreateFeedDocument("doc-2", new { })
        };

        var firstCall = true;
        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (firstCall)
                {
                    firstCall = false;

                    throw new Exception("First document fails");
                }

                return Task.FromResult(new VespaResponse { IsSuccess = true });
            });

        // Act
        var result = await _feedOps.BulkPutAsync(documents, "testdoc", maxConcurrency: 1);

        // Assert - If semaphore wasn't released, second document wouldn't process
        Assert.Equal(1, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
    }

    [Fact]
    public async Task BulkPutAsync_WithCustomNamespace_PassesToDocumentOperations()
    {
        // Arrange
        var documents = new[] { TestDataFactory.CreateFeedDocument("doc-1", new { }) };

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                "testdoc", "custom-ns", It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true });

        // Act
        await _feedOps.BulkPutAsync(documents, "testdoc", @namespace: "custom-ns");

        // Assert
        _mockDocOps.Verify(d => d.PutAsync(
            It.IsAny<string>(),
            It.IsAny<object>(),
            "testdoc",
            "custom-ns",
            It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    #endregion

    #region BulkDeleteAsync Tests (5 tests)

    [Fact]
    public async Task BulkDeleteAsync_WithValidIds_ReturnsSuccessResult()
    {
        // Arrange
        var documentIds = new[] { "doc-1", "doc-2", "doc-3" };

        _mockDocOps
            .Setup(d => d.DeleteAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        // Act
        var result = await _feedOps.BulkDeleteAsync(documentIds, "testdoc");

        // Assert
        Assert.Equal(3, result.TotalDocuments);
        Assert.Equal(3, result.SuccessCount);
        Assert.Equal(0, result.FailureCount);
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task BulkDeleteAsync_WithEmptyList_ReturnsEmptyResult()
    {
        // Arrange
        var documentIds = Array.Empty<string>();

        // Act
        var result = await _feedOps.BulkDeleteAsync(documentIds, "testdoc");

        // Assert
        Assert.Equal(0, result.TotalDocuments);
        Assert.Equal(0, result.SuccessCount);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task BulkDeleteAsync_MixedSuccessFailure_CountsCorrectly()
    {
        // Arrange
        var documentIds = new[] { "doc-1", "doc-2", "doc-3" };

        _mockDocOps
            .Setup(d => d.DeleteAsync(It.Is<string>(id => id == "doc-2"), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new VespaException("Test error", statusCode: 404));

        _mockDocOps
            .Setup(d => d.DeleteAsync(It.Is<string>(id => id != "doc-2"), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true });

        // Act
        var result = await _feedOps.BulkDeleteAsync(documentIds, "testdoc");

        // Assert
        Assert.Equal(3, result.TotalDocuments);
        Assert.Equal(2, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
        Assert.Single(result.Errors);
        Assert.Equal("doc-2", result.Errors.First().DocumentId);
    }

    [Fact]
    public async Task BulkDeleteAsync_RespectsMaxConcurrency()
    {
        // Arrange
        var documentIds = Enumerable.Range(0, 50).Select(i => $"doc-{i}").ToList();

        var concurrentCount = 0;
        var maxObservedConcurrency = 0;
        var lockObj = new object();

        _mockDocOps
            .Setup(d => d.DeleteAsync(It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                lock (lockObj)
                {
                    concurrentCount++;
                    maxObservedConcurrency = Math.Max(maxObservedConcurrency, concurrentCount);
                }

                await Task.Delay(10);

                lock (lockObj)
                {
                    concurrentCount--;
                }

                return new VespaResponse { IsSuccess = true };
            });

        // Act
        await _feedOps.BulkDeleteAsync(documentIds, "testdoc", maxConcurrency: 5);

        // Assert
        Assert.True(maxObservedConcurrency <= 5,
            $"Observed {maxObservedConcurrency} concurrent operations, expected max 5");
    }

    [Fact]
    public async Task BulkDeleteAsync_WithNullDocumentIds_ThrowsArgumentNullException()
    {
        // Act & Assert
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            _feedOps.BulkDeleteAsync(null!, "testdoc"));
    }

    #endregion

    #region FeedResult Tests (2 tests)

    [Fact]
    public void FeedResult_SuccessRate_CalculatedCorrectly()
    {
        // Arrange
        var result = new FeedResult { TotalDocuments = 10, SuccessCount = 7, FailureCount = 3 };

        // Act
        var successRate = result.SuccessRate;

        // Assert
        Assert.Equal(0.7, successRate);
        Assert.Equal(7, result.SuccessCount);
        Assert.Equal(3, result.FailureCount);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void FeedResult_WithZeroDocuments_SuccessRateIsZero()
    {
        // Arrange
        var result = new FeedResult { TotalDocuments = 0 };

        // Act
        var successRate = result.SuccessRate;

        // Assert
        Assert.Equal(0.0, successRate);
        Assert.True(result.IsSuccess); // No failures means success
    }

    #endregion

    #region Per-document condition tests

    [Fact]
    public async Task BulkPutAsync_DocumentWithCondition_PassesConditionToPutAsync()
    {
        var doc = new FeedDocument<object>
        {
            Id = "doc-1",
            Fields = new { name = "Test" },
            Condition = "music.year > 2000"
        };

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), "music.year > 2000", It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        var result = await _feedOps.BulkPutAsync([doc], "music");

        Assert.Equal(1, result.SuccessCount);
        _mockDocOps.Verify(d => d.PutAsync(
            "doc-1", It.IsAny<object>(), "music",
            It.IsAny<string>(), "music.year > 2000", It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task BulkPutAsync_DocumentWithoutCondition_PassesNullCondition()
    {
        var doc = new FeedDocument<object>
        {
            Id = "doc-1",
            Fields = new { name = "Test" }
        };

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), null, It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        var result = await _feedOps.BulkPutAsync([doc], "music");

        Assert.Equal(1, result.SuccessCount);
        _mockDocOps.Verify(d => d.PutAsync(
            "doc-1", It.IsAny<object>(), "music",
            It.IsAny<string>(), null, It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task BulkPutAsync_MixedConditions_EachDocumentUsesItsOwnCondition()
    {
        var documents = new[]
        {
            new FeedDocument<object> { Id = "doc-1", Fields = new { }, Condition = "music.year > 2000" },
            new FeedDocument<object> { Id = "doc-2", Fields = new { } }
        };

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        var result = await _feedOps.BulkPutAsync(documents, "music");

        Assert.Equal(2, result.SuccessCount);
        _mockDocOps.Verify(d => d.PutAsync(
            "doc-1", It.IsAny<object>(), "music",
            It.IsAny<string>(), "music.year > 2000", It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()),
            Times.Once);
        _mockDocOps.Verify(d => d.PutAsync(
            "doc-2", It.IsAny<object>(), "music",
            It.IsAny<string>(), null, It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region FeedAsync Pipeline Tests (7 tests)

    [Fact]
    public async Task FeedAsync_WithAsyncEnumerable_ReturnsSuccessResult()
    {
        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        var result = await _feedOps.FeedAsync(GenerateDocuments(5), "testdoc", maxConcurrency: 2);

        Assert.Equal(5, result.TotalDocuments);
        Assert.Equal(5, result.SuccessCount);
        Assert.Equal(0, result.FailureCount);
        Assert.True(result.IsSuccess);
        Assert.True(result.Duration > TimeSpan.Zero);
    }

    [Fact]
    public async Task FeedAsync_WithEmptyStream_ReturnsZeroResult()
    {
        var result = await _feedOps.FeedAsync(GenerateDocuments(0), "testdoc");

        Assert.Equal(0, result.TotalDocuments);
        Assert.Equal(0, result.SuccessCount);
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task FeedAsync_MixedSuccessFailure_TracksErrors()
    {
        _mockDocOps
            .Setup(d => d.PutAsync(It.Is<string>(id => id == "doc-2"), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new VespaException("Test error", statusCode: 500));

        _mockDocOps
            .Setup(d => d.PutAsync(It.Is<string>(id => id != "doc-2"), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true });

        var result = await _feedOps.FeedAsync(GenerateDocuments(5), "testdoc", maxConcurrency: 2);

        Assert.Equal(5, result.TotalDocuments);
        Assert.Equal(4, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
        Assert.Single(result.Errors);
        Assert.Equal("doc-2", result.Errors.First().DocumentId);
        Assert.Equal(500, result.Errors.First().StatusCode);
    }

    [Fact]
    public async Task FeedAsync_InvokesProgressCallback()
    {
        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true });

        var progressCalls = new ConcurrentQueue<FeedProgress>();

        var result = await _feedOps.FeedAsync(
            GenerateDocuments(3), "testdoc",
            maxConcurrency: 1,
            onProgress: p => progressCalls.Enqueue(p));

        Assert.Equal(3, result.SuccessCount);
        Assert.Equal(3, progressCalls.Count);
        // Last progress should have all 3 successes
        Assert.Equal(3, progressCalls.Last().SuccessCount);
    }

    [Fact]
    public async Task FeedAsync_RespectsBackpressure()
    {
        var concurrentCount = 0;
        var maxObservedConcurrency = 0;
        var lockObj = new object();

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                lock (lockObj)
                {
                    concurrentCount++;
                    maxObservedConcurrency = Math.Max(maxObservedConcurrency, concurrentCount);
                }
                await Task.Delay(10);
                lock (lockObj) concurrentCount--;

                return new VespaResponse { IsSuccess = true };
            });

        var result = await _feedOps.FeedAsync(
            GenerateDocuments(50), "testdoc",
            maxConcurrency: 4, boundedCapacity: 8);

        Assert.Equal(50, result.SuccessCount);
        Assert.True(maxObservedConcurrency <= 4,
            $"Observed {maxObservedConcurrency} concurrent ops, expected max 4");
    }

    [Fact]
    public async Task FeedAsync_WithNullDocuments_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            _feedOps.FeedAsync<object>(null!, "testdoc"));
    }

    [Fact]
    public async Task FeedAsync_WithZeroConcurrency_ThrowsArgumentOutOfRangeException()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _feedOps.FeedAsync(GenerateDocuments(1), "testdoc", maxConcurrency: 0));
    }

    [Fact]
    public async Task FeedAsync_OnCancellation_ThrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns<string, object, string, string?, string?, bool, DocumentRequestOptions?, CancellationToken>((_, _, _, _, _, _, _, ct) =>
            {
                cts.Cancel();

                return Task.FromCanceled<VespaResponse>(ct);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _feedOps.FeedAsync(GenerateDocuments(3), "testdoc", maxConcurrency: 1, cancellationToken: cts.Token));
    }

    private static async IAsyncEnumerable<FeedDocument<object>> GenerateDocuments(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await Task.Yield();

            yield return new FeedDocument<object> { Id = $"doc-{i}", Fields = new { value = i } };
        }
    }

    [Fact]
    public async Task FeedAsync_OnProgressCallbackThrows_PropagatesWithoutHanging()
    {
        // A throwing user callback used to kill the consumer without completing the
        // channel: with the bounded channel full, the producer blocked forever.
        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        var feedTask = _feedOps.FeedAsync(
            GenerateDocuments(50), "testdoc",
            maxConcurrency: 1, boundedCapacity: 2,
            onProgress: _ => throw new InvalidOperationException("boom"));

        var completed = await Task.WhenAny(feedTask, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(feedTask, completed);
        var ex = await Assert.ThrowsAsync<VespaFeedException>(() => feedTask);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
    }

    [Fact]
    public async Task FeedAsync_ProducerThrows_DoesNotAbandonRunningConsumers()
    {
        // The producer used to be awaited before the consumers: a source enumeration
        // error made the method throw while HTTP operations were still in flight.
        var opStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opCompleted = false;

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns<string, object, string, string?, string?, bool, DocumentRequestOptions?, CancellationToken>(async (_, _, _, _, _, _, _, _) =>
            {
                opStarted.TrySetResult();
                await releaseOp.Task;
                opCompleted = true;

                return new VespaResponse { IsSuccess = true, StatusCode = 200 };
            });

        async IAsyncEnumerable<FeedDocument<object>> ThrowingSource()
        {
            yield return new FeedDocument<object> { Id = "doc-0", Fields = new { } };
            await opStarted.Task;

            throw new InvalidOperationException("source failed");
        }

        var feedTask = _feedOps.FeedAsync(ThrowingSource(), "testdoc", maxConcurrency: 1);
        await opStarted.Task;

        // The pipeline must not complete while the consumer's operation is in flight
        var earlyWinner = await Task.WhenAny(feedTask, Task.Delay(300));
        Assert.NotSame(feedTask, earlyWinner);

        releaseOp.SetResult();
        var ex = await Assert.ThrowsAsync<VespaFeedException>(() => feedTask);
        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.True(opCompleted);
        // The buffered document was drained and its outcome is visible in the partial result
        Assert.Equal(1, ex.PartialResult.SuccessCount);
    }

    #endregion

    #region BulkUpdateAsync Tests (7 tests)

    private static BulkFieldUpdate MakeUpdate(string id, string? condition = null) => new()
    {
        Id = id,
        FieldOperations = new() { ["name"] = FieldOp.Assign($"Updated {id}") },
        Condition = condition
    };

    [Fact]
    public async Task BulkUpdateAsync_WithValidUpdates_ReturnsSuccessResult()
    {
        var updates = new[] { MakeUpdate("doc-1"), MakeUpdate("doc-2") };

        _mockDocOps
            .Setup(d => d.UpdateFieldsAsync(It.IsAny<string>(),
                It.IsAny<Dictionary<string, FieldOperation>>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(),
                It.IsAny<string?>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        var result = await _feedOps.BulkUpdateAsync(updates, "testdoc");

        Assert.Equal(2, result.TotalDocuments);
        Assert.Equal(2, result.SuccessCount);
        Assert.Equal(0, result.FailureCount);
        Assert.True(result.IsSuccess);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task BulkUpdateAsync_WithEmptyList_ReturnsZeroResult()
    {
        var result = await _feedOps.BulkUpdateAsync(
            Array.Empty<BulkFieldUpdate>(), "testdoc");

        Assert.Equal(0, result.TotalDocuments);
        Assert.Equal(0, result.SuccessCount);
        Assert.True(result.IsSuccess);
        _mockDocOps.Verify(d => d.UpdateFieldsAsync(
            It.IsAny<string>(), It.IsAny<Dictionary<string, FieldOperation>>(),
            It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<string?>(),
            It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task BulkUpdateAsync_WithCreateIfMissing_PassesFlagToUpdateFieldsAsync()
    {
        var updates = new[] { MakeUpdate("doc-1") };

        _mockDocOps
            .Setup(d => d.UpdateFieldsAsync(It.IsAny<string>(),
                It.IsAny<Dictionary<string, FieldOperation>>(),
                It.IsAny<string>(), It.IsAny<string?>(), true,
                It.IsAny<string?>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        var result = await _feedOps.BulkUpdateAsync(updates, "music", createIfMissing: true);

        Assert.Equal(1, result.SuccessCount);
        _mockDocOps.Verify(d => d.UpdateFieldsAsync(
            "doc-1", It.IsAny<Dictionary<string, FieldOperation>>(), "music",
            It.IsAny<string?>(), true, It.IsAny<string?>(),
            It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task BulkUpdateAsync_PartialFailure_TracksErrorsCorrectly()
    {
        var updates = new[] { MakeUpdate("doc-1"), MakeUpdate("doc-2") };

        _mockDocOps
            .Setup(d => d.UpdateFieldsAsync("doc-1", It.IsAny<Dictionary<string, FieldOperation>>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(),
                It.IsAny<string?>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        _mockDocOps
            .Setup(d => d.UpdateFieldsAsync("doc-2", It.IsAny<Dictionary<string, FieldOperation>>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(),
                It.IsAny<string?>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new VespaException("Not found", statusCode: 404));

        var result = await _feedOps.BulkUpdateAsync(updates, "music");

        Assert.Equal(2, result.TotalDocuments);
        Assert.Equal(1, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
        Assert.False(result.IsSuccess);
        Assert.Single(result.Errors);
        Assert.Equal("doc-2", result.Errors.First().DocumentId);
        Assert.Equal(404, result.Errors.First().StatusCode);
    }

    [Fact]
    public async Task BulkUpdateAsync_WithPerDocumentCondition_PassesConditionThrough()
    {
        var update = MakeUpdate("doc-1", condition: "music.year > 2000");

        _mockDocOps
            .Setup(d => d.UpdateFieldsAsync(It.IsAny<string>(),
                It.IsAny<Dictionary<string, FieldOperation>>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(),
                "music.year > 2000", It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        var result = await _feedOps.BulkUpdateAsync([update], "music");

        Assert.Equal(1, result.SuccessCount);
        _mockDocOps.Verify(d => d.UpdateFieldsAsync(
            "doc-1", It.IsAny<Dictionary<string, FieldOperation>>(), "music",
            It.IsAny<string?>(), It.IsAny<bool>(), "music.year > 2000",
            It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task BulkUpdateAsync_WithNullCondition_PassesNullThrough()
    {
        var update = MakeUpdate("doc-1");

        _mockDocOps
            .Setup(d => d.UpdateFieldsAsync(It.IsAny<string>(),
                It.IsAny<Dictionary<string, FieldOperation>>(),
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(),
                null, It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

        var result = await _feedOps.BulkUpdateAsync([update], "music");

        Assert.Equal(1, result.SuccessCount);
        _mockDocOps.Verify(d => d.UpdateFieldsAsync(
            "doc-1", It.IsAny<Dictionary<string, FieldOperation>>(), "music",
            It.IsAny<string?>(), false, null,
            It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task BulkUpdateAsync_WithInvalidConcurrency_ThrowsArgumentOutOfRangeException()
    {
        var updates = new[] { MakeUpdate("doc-1") };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _feedOps.BulkUpdateAsync(updates, "music", maxConcurrency: 0));
    }

    #endregion

    #region Pipeline fault → VespaFeedException (E1, E7)

    [Fact]
    public async Task FeedAsync_PipelineFault_ThrowsVespaFeedExceptionCarryingPartialResult()
    {
        SetupPutSuccess();

        var seen = 0;
        var ex = await Assert.ThrowsAsync<VespaFeedException>(() =>
            _feedOps.FeedAsync(GenerateDocuments(10), "testdoc", maxConcurrency: 1,
                onProgress: _ =>
                {
                    if (Interlocked.Increment(ref seen) == 3)
                        throw new InvalidOperationException("boom");
                }));

        Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Equal(3, ex.PartialResult.SuccessCount);
        Assert.Equal(0, ex.PartialResult.FailureCount);
        Assert.True(ex.PartialResult.Duration > TimeSpan.Zero);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task FeedAsync_ProgressCallbackFault_PreservesFailedOperation(int errorCap)
    {
        var feed = CreateFeedOps(maxRetainedErrors: errorCap);
        SetupPut(() => throw new VespaException("Write rejected.", statusCode: 400));
        var progress = new List<FeedProgress>();
        var callbackError = new InvalidOperationException("Progress callback failed.");

        var failure = await Assert.ThrowsAsync<VespaFeedException>(() =>
            feed.FeedAsync(GenerateDocuments(1), "testdoc", maxConcurrency: 1,
                onProgress: snapshot =>
                {
                    progress.Add(snapshot);

                    throw callbackError;
                }));

        Assert.Same(callbackError, failure.InnerException);
        Assert.Equal(new FeedProgress(1, 0, 1, "doc-0"), Assert.Single(progress));
        Assert.Equal(1, failure.PartialResult.FailureCount);
        Assert.Equal(errorCap, failure.PartialResult.Errors.Count);
        Assert.Equal(errorCap == 0, failure.PartialResult.ErrorsTruncated);
    }

    [Fact]
    public async Task FeedAsync_ErrorMessageFault_StillCountsFailedOperation()
    {
        var feed = CreateFeedOps(maxRetainedErrors: 0);
        SetupPut(() => throw new UnreadableMessageException());

        var failure = await Assert.ThrowsAsync<VespaFeedException>(() =>
            feed.FeedAsync(GenerateDocuments(1), "testdoc", maxConcurrency: 1));

        Assert.Equal("Cannot read the exception message.", Assert.IsType<InvalidOperationException>(failure.InnerException).Message);
        Assert.Equal(1, failure.PartialResult.FailureCount);
        Assert.Empty(failure.PartialResult.Errors);
        Assert.False(failure.PartialResult.ErrorsTruncated);
    }

    private sealed class UnreadableMessageException : Exception
    {
        public override string Message => throw new InvalidOperationException("Cannot read the exception message.");
    }

    [Fact]
    public async Task FeedAsync_MultipleRealFaults_AggregatesInsideVespaFeedException()
    {
        var started = 0;
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SetupPut(async () =>
        {
            if (Interlocked.Increment(ref started) == 2)
                bothStarted.TrySetResult();
            await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            return new VespaResponse { IsSuccess = true, StatusCode = 200 };
        });

        // Both operations must be in flight before either callback faults. A
        // synchronous barrier can block creation of the second consumer.
        var ex = await Assert.ThrowsAsync<VespaFeedException>(() =>
            _feedOps.FeedAsync(GenerateDocuments(2), "testdoc", maxConcurrency: 2,
                onProgress: p => throw new InvalidOperationException($"boom {p.LastDocumentId}")));

        var aggregate = Assert.IsType<AggregateException>(ex.InnerException);
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.All(aggregate.InnerExceptions, e => Assert.IsType<InvalidOperationException>(e));
        Assert.Equal(["boom doc-0", "boom doc-1"], aggregate.InnerExceptions.Select(error => error.Message).Order());
        Assert.Equal(2, ex.PartialResult.SuccessCount);
        Assert.Equal(0, ex.PartialResult.FailureCount);
    }

    [Fact]
    public async Task FeedAsync_CallerCancellation_SurfacesOperationCanceledNotFeedException()
    {
        using var cts = new CancellationTokenSource();

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns<string, object, string, string?, string?, bool, DocumentRequestOptions?, CancellationToken>((_, _, _, _, _, _, _, ct) =>
            {
                cts.Cancel();

                return Task.FromCanceled<VespaResponse>(ct);
            });

        var ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _feedOps.FeedAsync(GenerateDocuments(3), "testdoc", maxConcurrency: 1, cancellationToken: cts.Token));
        Assert.IsNotType<VespaFeedException>(ex);
    }

    #endregion

    #region Feed-level retry (E2)

    private FeedOperations CreateFeedOps(
        bool enableRetry = true, int maxRetryAttempts = 3, int? maxRetainedErrors = null) =>
        new(_mockDocOps.Object, new VespaClientOptions
        {
            Endpoint = "http://localhost:8080",
            DefaultNamespace = "test",
            EnableRetry = enableRetry,
            MaxRetryAttempts = maxRetryAttempts,
            FeedRetryBaseDelay = TimeSpan.FromMilliseconds(1),
            FeedMaxRetainedErrors = maxRetainedErrors ?? FeedResult.DefaultMaxRetainedErrors
        });

    private void SetupPutSuccess() =>
        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });

    private void SetupPut(Func<Task<VespaResponse>> factory) =>
        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .Returns(factory);

    [Fact]
    public async Task BulkPutAsync_429WithRetryAfter_IsRetriedThenSucceeds()
    {
        var feedOps = CreateFeedOps();
        var calls = 0;
        SetupPut(() => Interlocked.Increment(ref calls) == 1
            ? throw new VespaTooManyRequestsException("throttled", retryAfter: TimeSpan.FromMilliseconds(75))
            : Task.FromResult(new VespaResponse { IsSuccess = true, StatusCode = 200 }));

        var stopwatch = Stopwatch.StartNew();
        var result = await feedOps.BulkPutAsync(
            [TestDataFactory.CreateFeedDocument("doc-1", new { })], "testdoc");
        stopwatch.Stop();

        Assert.Equal(1, result.SuccessCount);
        Assert.Equal(0, result.FailureCount);
        Assert.Empty(result.Errors);
        Assert.Equal(2, calls);
        // The server's Retry-After (75 ms) must have been honored before the second attempt
        Assert.True(stopwatch.ElapsedMilliseconds >= 50,
            $"Expected Retry-After to delay the retry, elapsed only {stopwatch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public async Task FeedAsync_503_IsRetriedThenSucceeds()
    {
        var feedOps = CreateFeedOps();
        var calls = 0;
        SetupPut(() => Interlocked.Increment(ref calls) == 1
            ? throw new VespaServerException("overloaded", statusCode: 503)
            : Task.FromResult(new VespaResponse { IsSuccess = true, StatusCode = 200 }));

        var result = await feedOps.FeedAsync(GenerateDocuments(1), "testdoc");

        Assert.Equal(1, result.SuccessCount);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task FeedAsync_RetryDisabled_SingleAttempt()
    {
        var feedOps = CreateFeedOps(enableRetry: false);
        var calls = 0;
        SetupPut(() =>
        {
            Interlocked.Increment(ref calls);

            throw new VespaTooManyRequestsException("throttled");
        });

        var result = await feedOps.FeedAsync(GenerateDocuments(1), "testdoc");

        Assert.Equal(1, result.FailureCount);
        Assert.Equal(1, calls);
        Assert.Equal(429, result.Errors.First().StatusCode);
    }

    [Fact]
    public async Task FeedAsync_NonRetryableStatus_IsNotRetried()
    {
        var feedOps = CreateFeedOps();
        var calls = 0;
        SetupPut(() =>
        {
            Interlocked.Increment(ref calls);

            throw new VespaServerException("internal error", statusCode: 500);
        });

        var result = await feedOps.FeedAsync(GenerateDocuments(1), "testdoc");

        Assert.Equal(1, result.FailureCount);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task FeedAsync_RetriesExhausted_RecordsSingleFailure()
    {
        var feedOps = CreateFeedOps(maxRetryAttempts: 2);
        var calls = 0;
        SetupPut(() =>
        {
            Interlocked.Increment(ref calls);

            throw new VespaTooManyRequestsException("throttled");
        });

        var result = await feedOps.FeedAsync(GenerateDocuments(1), "testdoc");

        Assert.Equal(1, result.FailureCount);
        Assert.Single(result.Errors);
        Assert.Equal(3, calls); // 1 initial + 2 retries
    }

    #endregion

    #region Error cap (E5)

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task BulkPutAsync_ErrorCap_TruncatesRetainedErrorsButCountsAllFailures(int errorCap)
    {
        var feedOps = CreateFeedOps(maxRetainedErrors: errorCap);
        var documents = Enumerable.Range(0, 20)
            .Select(i => TestDataFactory.CreateFeedDocument($"doc-{i}", new { value = i }))
            .ToList();

        SetupPut(async () =>
        {
            await Task.Delay(1);

            throw new VespaException("Test error", statusCode: 400);
        });

        var result = await feedOps.BulkPutAsync(documents, "testdoc", maxConcurrency: 4);

        Assert.Equal(20, result.TotalDocuments);
        Assert.Equal(20, result.FailureCount);
        Assert.Equal(errorCap, result.Errors.Count);
        Assert.True(result.ErrorsTruncated);
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void FeedResult_AtErrorCap_ErrorsTruncatedIsFalse()
    {
        var accumulator = new FeedResultAccumulator(maxRetainedErrors: 5);
        var error = new VespaException("Test error", statusCode: 400);
        for (var i = 0; i < 5; i++)
            accumulator.RecordFailure($"doc-{i}", error);

        var result = accumulator.ToResult(TimeSpan.Zero);
        Assert.Equal(5, result.FailureCount);
        Assert.Equal(5, result.Errors.Count);
        Assert.False(result.ErrorsTruncated);
    }

    #endregion

    #region Ignored fields (E6)

    [Fact]
    public async Task BulkPutAsync_ResponseWithIgnoredFields_SetsHadIgnoredFields()
    {
        var documents = new[]
        {
            TestDataFactory.CreateFeedDocument("doc-1", new { }),
            TestDataFactory.CreateFeedDocument("doc-2", new { }),
            TestDataFactory.CreateFeedDocument("doc-3", new { })
        };

        _mockDocOps
            .Setup(d => d.PutAsync(It.IsAny<string>(), It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200 });
        _mockDocOps
            .Setup(d => d.PutAsync("doc-2", It.IsAny<object>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<bool>(), It.IsAny<DocumentRequestOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VespaResponse { IsSuccess = true, StatusCode = 200, HadIgnoredFields = true });

        var result = await _feedOps.BulkPutAsync(documents, "testdoc");

        Assert.Equal(3, result.SuccessCount);
        Assert.True(result.HadIgnoredFields);
    }

    [Fact]
    public async Task BulkPutAsync_NoIgnoredFields_FlagStaysFalse()
    {
        SetupPutSuccess();

        var result = await _feedOps.BulkPutAsync(
            [TestDataFactory.CreateFeedDocument("doc-1", new { })], "testdoc");

        Assert.False(result.HadIgnoredFields);
    }

    #endregion

    #region Monotonic progress (E4)

    [Fact]
    public async Task FeedAsync_ProgressIsMonotonicUnderConcurrency()
    {
        SetupPut(async () =>
        {
            await Task.Delay(1);

            return new VespaResponse { IsSuccess = true };
        });

        var maxProcessed = 0;
        var violations = 0;
        var invocations = 0;

        var result = await _feedOps.FeedAsync(GenerateDocuments(100), "testdoc",
            maxConcurrency: 8,
            onProgress: p =>
            {
                Interlocked.Increment(ref invocations);

                // Coherence: outcome counters are read after the shared increment
                if (p.SuccessCount + p.FailureCount < p.ProcessedCount)
                    Interlocked.Increment(ref violations);

                // Interlocked max: ProcessedCount must never go backwards
                int observed;
                while ((observed = Volatile.Read(ref maxProcessed)) < p.ProcessedCount &&
                       Interlocked.CompareExchange(ref maxProcessed, p.ProcessedCount, observed) != observed)
                {
                }
            });

        Assert.Equal(100, result.SuccessCount);
        Assert.Equal(0, violations);
        Assert.Equal(100, invocations);
        Assert.Equal(100, maxProcessed);
    }

    #endregion

    #region Synchronous argument validation + capacity overflow (E8, E9)

    [Fact]
    public void FeedAsync_WithInvalidArguments_ThrowsSynchronously()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => { _ = _feedOps.FeedAsync(GenerateDocuments(1), "testdoc", maxConcurrency: 0); });
        Assert.Throws<ArgumentOutOfRangeException>(
            () => { _ = _feedOps.FeedAsync(GenerateDocuments(1), "testdoc", boundedCapacity: 0); });
        Assert.Throws<ArgumentOutOfRangeException>(
            () => { _ = _feedOps.BulkPutAsync([TestDataFactory.CreateFeedDocument("d", new { })], "testdoc", maxConcurrency: -1); });
        Assert.Throws<ArgumentOutOfRangeException>(
            () => { _ = _feedOps.BulkDeleteAsync(["a"], "testdoc", maxConcurrency: 0); });
        Assert.Throws<ArgumentOutOfRangeException>(
            () => { _ = _feedOps.BulkUpdateAsync([MakeUpdate("doc-1")], "testdoc", maxConcurrency: 0); });
    }

    [Fact]
    public void ComputeDefaultCapacity_ClampsInsteadOfOverflowing()
    {
        Assert.Equal(20, FeedOperations.ComputeDefaultCapacity(10));
        Assert.Equal(int.MaxValue, FeedOperations.ComputeDefaultCapacity(int.MaxValue));
        Assert.Equal(int.MaxValue, FeedOperations.ComputeDefaultCapacity(int.MaxValue / 2 + 1));
    }

    #endregion
}
