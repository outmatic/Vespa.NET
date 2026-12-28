using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Vespa.Feed;
using Vespa.Models;
using Vespa.Tests.Helpers;
using Xunit;

namespace Vespa.Tests.Unit;

public sealed class UpdateRetryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LostResponseAfterIncrement_DoesNotApplyTheUpdateTwice(bool generated)
    {
        var handler = new LostResponseHandler();
        await using var provider = CreateProvider(handler, generated);
        var documents = provider.GetRequiredService<IVespaClient>().Documents;

        await Assert.ThrowsAsync<HttpRequestException>(() => documents.UpdateFieldsAsync("item",
            new() { ["price"] = FieldOp.Assign(12), ["views"] = FieldOp.Increment() }, "product"));

        Assert.Equal(1, handler.Views);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssignAndRemove_RetainHttpRetries(bool generated)
    {
        var handler = TransientThenSuccess(HttpStatusCode.ServiceUnavailable);
        await using var provider = CreateProvider(handler, generated);
        var documents = provider.GetRequiredService<IVespaClient>().Documents;

        var response = await documents.UpdateFieldsAsync("item",
            new() { ["price"] = FieldOp.Assign(12), ["tags"] = FieldOp.Remove(new[] { "old" }) }, "product");

        Assert.True(response.IsSuccess);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(await handler.Requests[0].Content!.ReadAsStringAsync(), await handler.Requests[1].Content!.ReadAsStringAsync());
    }

    [Fact]
    public async Task RemovingAnArrayElementByIndex_DoesNotRemoveItsSuccessorOnRetry()
    {
        var handler = TransientThenSuccess(HttpStatusCode.ServiceUnavailable);
        await using var provider = CreateProvider(handler);
        var documents = provider.GetRequiredService<IVespaClient>().Documents;

        await Assert.ThrowsAsync<VespaServerException>(() => documents.UpdateFieldsAsync("item",
            new() { [FieldPath.Array("tags", 1)] = FieldOp.Remove(0) }, "product"));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("group")]
    [InlineData("number")]
    [InlineData("selection")]
    [InlineData("page")]
    public async Task NonIdempotentUpdates_DoNotRetryTransientResponses(string target)
    {
        var handler = TransientThenSuccess(HttpStatusCode.ServiceUnavailable);
        await using var provider = CreateProvider(handler);
        var docs = provider.GetRequiredService<IVespaClient>().Documents;
        var fields = new Dictionary<string, FieldOperation> { ["views"] = FieldOp.Increment() };

        await Assert.ThrowsAsync<VespaServerException>(() => target switch
        {
            "group" => docs.UpdateFieldsByGroupAsync("team", "item", fields, "product"),
            "number" => docs.UpdateFieldsByNumberAsync(1, "item", fields, "product"),
            "selection" => docs.UpdateBySelectionAsync("product", fields, "product", cluster: "content"),
            "page" => docs.UpdateBySelectionPageAsync("product", fields, "product", cluster: "content"),
            _ => throw new ArgumentOutOfRangeException(nameof(target))
        });
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(false, HttpStatusCode.TooManyRequests)]
    [InlineData(false, HttpStatusCode.ServiceUnavailable)]
    [InlineData(true, HttpStatusCode.TooManyRequests)]
    [InlineData(true, HttpStatusCode.ServiceUnavailable)]
    public async Task Feed_DoesNotReplayAnUnsafeUpdateAtEitherLevel(bool mixed, HttpStatusCode status)
    {
        var handler = TransientThenSuccess(status);
        await using var provider = CreateProvider(handler);
        var feed = provider.GetRequiredService<IVespaClient>().Feed;
        var fields = new Dictionary<string, FieldOperation> { ["tags"] = FieldOp.Add(new[] { "new" }) };

        var result = mixed
            ? await feed.FeedAsync([FeedOperation.Update("item", fields, "product")])
            : await feed.BulkUpdateAsync([new() { Id = "item", FieldOperations = fields }], "product");

        Assert.Single(handler.Requests);
        Assert.Equal(0, result.SuccessCount);
        Assert.Equal(1, result.FailureCount);
        Assert.Equal((int)status, Assert.Single(result.Errors).StatusCode);
    }

    private static ServiceProvider CreateProvider(HttpMessageHandler handler, bool generated = false)
    {
        var services = new ServiceCollection();
        services.AddVespaClient(new VespaClientOptions
        {
            Endpoint = "http://localhost:8080",
            MaxRetryAttempts = 1,
            FeedRetryBaseDelay = TimeSpan.FromMilliseconds(1),
            JsonModels = generated ? new VespaJsonModels().WithFieldMaps() : null
        }).ConfigurePrimaryHttpMessageHandler(() => handler);

        return services.BuildServiceProvider();
    }

    private static MockHttpMessageHandler TransientThenSuccess(HttpStatusCode status)
    {
        var handler = new MockHttpMessageHandler();
        handler.QueueResponses(new(status), new(HttpStatusCode.OK) { Content = new StringContent("""{"documentCount":1}""") });

        return handler;
    }

    private sealed class LostResponseHandler : HttpMessageHandler
    {
        internal int Views { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Views += body.RootElement.GetProperty("fields").GetProperty("views").GetProperty("increment").GetInt32();
            if (Views == 1)
                throw new HttpRequestException("Response lost after applying the update.");

            return new(HttpStatusCode.OK);
        }
    }
}
