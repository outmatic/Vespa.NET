using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vespa;
using Vespa.Models;
using Vespa.Models.Attributes;
using Vespa.Models.Schema;
using Vespa.Query;
using Vespa.Schema;

if (JsonSerializer.IsReflectionEnabledByDefault)
    throw new InvalidOperationException("Run the consumer with JSON reflection disabled.");

using var package = new MemoryStream();
new VespaSchemaMetadata().WithDocument<Product>().GenerateApplicationPackage(package,
    new ApplicationPackageOptions().WithDocumentSelection<Product>(p => p.Price > 0));
if (package.Length == 0)
    throw new InvalidOperationException("Empty application package.");

using var http = new HttpClient(new Fixture());
using var client = new VespaClient(http, new VespaClientOptions
{
    Endpoint = "http://vespa.test",
    JsonModels = new VespaJsonModels().WithFieldMaps().With(Contract.Default.Product)
});
var write = await client.Documents.PutAsync("one", new Product { Price = 3 }, "product");
if (!write.WasIgnored || !write.IsSuccess)
    throw new InvalidOperationException("Lost routing status.");
var page = await client.Documents.VisitPageAsync<Product>("product", options: new() { IncludeRemoves = true });
if (page.Documents is not [{ Fields.Price: 3, IsRemoved: false }, { Id: "old:1", IsRemoved: true }])
    throw new InvalidOperationException("Visit metadata mismatch.");
var query = new VespaSearchRequest { Yql = "select * from product where true" }.WithStreamingGroups("A");
var hits = await client.Search.SearchAsync<Product>(query);
if (hits.Root.Children is not [{ Fields.Price: 3 }])
    throw new InvalidOperationException("Search projection mismatch.");

[VespaDocument("product")]
internal sealed class Product
{
    [VespaField(Name = "unit_price"), JsonPropertyName("unit_price")]
    public int Price { get; init; }
}

[JsonSerializable(typeof(Product))]
internal partial class Contract : JsonSerializerContext;

internal sealed class Fixture : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.Method == HttpMethod.Get)
            return Json("""
                {"documentCount":2,"documents":[{"id":"id:ns:product::one","fields":{"unit_price":3}},{"remove":"id:ns:product::old:1"}]}
                """);

        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        if (request.RequestUri!.AbsolutePath == "/search/")
        {
            if (!body.RootElement.TryGetProperty("streaming.selection", out _))
                throw new InvalidOperationException("Missing selection.");

            return Json("""{"root":{"children":[{"id":"id:ns:product::one","fields":{"unit_price":3}}]}}""");
        }
        if (body.RootElement.GetProperty("fields").GetProperty("unit_price").GetInt32() != 3)
            throw new InvalidOperationException("Unexpected PUT body.");
        var response = Json("{}");
        response.Headers.Add("X-Vespa-Ignored-Operation", "true");

        return response;
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
}
