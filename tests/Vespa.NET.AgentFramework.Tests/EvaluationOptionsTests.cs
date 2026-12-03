using Vespa.NET.RetrievalEvaluation;
using Xunit;

namespace Vespa.NET.AgentFramework.Tests;

public sealed class EvaluationOptionsTests
{
    [Fact]
    public void TraceOnlyAfterServerLabel_ReportsMissingLabelValue()
    {
        string[] args =
        [
            "--dataset", "dataset.json", "--endpoint", "http://localhost:8080", "--out", "results",
            "--native", "--config", "config.json", "--latency", "--server-label", "--trace-only"
        ];

        var error = Assert.Throws<ArgumentException>(() => new EvaluationOptions(args));
        Assert.Contains("Missing value for --server-label", error.Message);
    }
}
