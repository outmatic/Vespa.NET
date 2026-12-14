using System.Net;
using System.Text;
using Vespa.Models.Tensors;
using Vespa.Tests.Helpers;
using Xunit;

namespace Vespa.Tests.Unit;

public sealed class FragmentedJsonTests
{
    private sealed record Product(string Title, VespaTensor? Vector);

    [Fact]
    public async Task SearchAsync_OneByteReads_PreserveHitsAndFeatures()
    {
        using var handler = new MockHttpMessageHandler();
        handler.QueueResponse(Response("""
            {"root":{"children":[
              {"id":"id:ns:product::1","fields":{"title":"caffè","vector":{"type":"tensor<float>(x[2])","values":"3f800000c0000000"}}},
              {"id":"id:ns:product::2","fields":{"title":"🚀","matchfeatures":{"score":1.5}},"relevance":2.5}
            ]}}
            """, "application/json"));
        using var http = new HttpClient(handler);
        using var client = new VespaClient(http, new VespaClientOptions { Endpoint = "http://vespa.test" });

        var result = await client.Search.QueryAsync<Product>("select * from product where true");

        var hits = result.Root.Children;
        Assert.Equal(2, hits.Count);
        Assert.Equal("caffè", hits[0].Fields!.Title);
        Assert.Equal(new float[] { 1, -2 }, hits[0].Fields!.Vector!.GetDenseValues<float>());
        Assert.Equal("🚀", hits[1].Fields!.Title);
        Assert.Equal(1.5, hits[1].MatchFeatures!["score"].GetDouble());
        Assert.Equal(2.5, hits[1].Relevance);
        Assert.Equal("application/json; charset=utf-8", Assert.Single(handler.Requests).Content!.Headers.ContentType!.ToString());
    }

    [Fact]
    public async Task VisitJsonlAsync_OneByteReads_PreserveLongLinesAndFinalUnterminatedLine()
    {
        var title = new string('a', 8192) + "€";
        using var handler = new MockHttpMessageHandler();
        handler.QueueResponse(Response($$$"""
            {"put":"id:ns:product::1","fields":{"title":"{{{title}}}"}}
            {"put":"id:ns:product::2","fields":{"title":"fine"}}
            {"continuation":{"percentFinished":100}}
            """, "application/jsonl"));
        using var http = new HttpClient(handler);
        using var client = new VespaClient(http, new VespaClientOptions { Endpoint = "http://vespa.test" });

        var titles = new List<string>();
        await foreach (var doc in client.Documents.VisitJsonlAsync<Product>("product"))
            titles.Add(doc.Fields!.Title);

        Assert.Equal([title, "fine"], titles);
    }

    private static HttpResponseMessage Response(string text, string mediaType) => new(HttpStatusCode.OK)
    {
        Content = new StreamContent(new FragmentedStream(Encoding.UTF8.GetBytes(text)))
        {
            Headers = { ContentType = new(mediaType) }
        }
    };

    private sealed class FragmentedStream(byte[] data) : MemoryStream(data)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);
    }
}
