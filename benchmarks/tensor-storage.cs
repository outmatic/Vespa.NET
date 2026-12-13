#:project ../src/Vespa.NET.Models/Vespa.NET.Models.csproj
#:property PublishAot=false
#:property IsPackable=false

// dotnet run --file benchmarks/tensor-storage.cs -c Release
// Compare two revisions with the same SDK and runtime. Reuse payloads to isolate
// the tensor allocation. The JSON cases include the cost of the converter.
using System.Diagnostics;
using System.Text.Json;
using Vespa.Models.Tensors;

var dense = new float[384];
var mapped = new Dictionary<string, float> { ["a"] = 2 };
var mixed = new Dictionary<string, float[]> { ["a"] = dense };
var blocks = new List<TensorBlock>();
var cells = new List<TensorCell>();
var json = new JsonSerializerOptions { Converters = { new VespaTensorConverter() } };
var tensor = VespaTensor.FromDenseValues(dense);
var buffer = JsonSerializer.SerializeToUtf8Bytes(tensor, json);

Console.WriteLine($"Runtime {Environment.Version}, 384 dense cells, median of 9 batches");
Measure("Dense", () => VespaTensor.FromDenseValues(dense));
Measure("Mapped", () => VespaTensor.FromMappedValues(mapped));
Measure("Mixed", () => VespaTensor.FromMixedSingleSparse(mixed));
Measure("Blocks", () => VespaTensor.FromBlocks(blocks));
Measure("Cells", () => VespaTensor.FromCells(cells));
Measure("Dense + mapped", () =>
{
    var result = VespaTensor.FromDenseValues(dense);
    result.SetMappedValues(mapped);

    return result;
});
Measure("Dense getter", () => tensor.GetDenseValues<float>()!);
Measure("JSON write", () => JsonSerializer.SerializeToUtf8Bytes(tensor, json), 2500);
Measure("JSON read", () => JsonSerializer.Deserialize<VespaTensor>(buffer, json)!, 2500);

static void Measure(string name, Func<object> operation, int iterations = 500_000)
{
    const int warmup = 3;
    var sink = new object[1024];
    var times = new double[9];
    var allocations = new double[times.Length];
    for (var batch = -warmup; batch < times.Length; batch++)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        for (var i = 0; i < iterations; i++)
            sink[i & (sink.Length - 1)] = operation();

        var elapsed = Stopwatch.GetElapsedTime(start);
        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        if (batch < 0)
            continue;

        times[batch] = elapsed.TotalNanoseconds / iterations;
        allocations[batch] = (double)bytes / iterations;
    }

    GC.KeepAlive(sink);
    Array.Sort(times);
    Array.Sort(allocations);
    Console.WriteLine($"{name,-18} {allocations[allocations.Length / 2],8:F0} B/op {times[times.Length / 2],10:F2} ns/op");
}
