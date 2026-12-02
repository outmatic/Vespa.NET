using System.Text.Json;
using Vespa.NET.RetrievalEvaluation;
using Xunit;

namespace Vespa.NET.AgentFramework.Tests;

public sealed class EvaluationCorpusTests
{
    [Fact]
    public void DeclaredEmptySourceDocument_RemainsAvailableWithItsPositiveJudgment()
    {
        var corpus = Create();
        Assert.Equal(2, corpus.Validate(native: false));
        Assert.Contains(corpus.Documents, document => document.Id == "empty");
        Assert.Equal(1, corpus.Queries[0].Relevance["empty"]);
    }

    [Fact]
    public void UndeclaredEmptySourceDocument_IsRejected()
    {
        var corpus = Create() with { Metadata = JsonSerializer.SerializeToElement(new { }) };
        Assert.Throws<ArgumentException>(() => corpus.Validate(native: false));
    }

    [Fact]
    public void DeclaringAnEmptyDocument_DoesNotPermitAnEmptyQuery()
    {
        var corpus = Create();
        corpus.Queries[0] = corpus.Queries[0] with { Text = " " };
        Assert.Throws<ArgumentException>(() => corpus.Validate(native: false));
    }

    [Fact]
    public void DeclaredEmptySourceIds_MustMatchTheActualEmptyDocuments()
    {
        var corpus = Create() with
        {
            Metadata = JsonSerializer.SerializeToElement(new { emptyDocumentIds = new[] { "empty", "unknown" } })
        };
        Assert.Throws<ArgumentException>(() => corpus.Validate(native: false));
    }

    [Fact]
    public void MissingJudgments_AreRejectedDuringQueryValidation()
    {
        var corpus = Create();
        corpus.Queries[0] = corpus.Queries[0] with { Relevance = null! };
        var error = Assert.Throws<ArgumentException>(() => corpus.Validate(native: false));
        Assert.Contains("judgments", error.Message);
    }

    [Fact]
    public void NullEntriesFromJsonAreRejectedDuringValidation()
    {
        var corpus = Create();
        corpus.Documents[1] = null!;
        Assert.Throws<ArgumentNullException>(() => corpus.Validate(native: false));
        corpus = Create();
        corpus.Queries[0] = null!;
        Assert.Throws<ArgumentNullException>(() => corpus.Validate(native: false));
    }

    [Theory]
    [InlineData(null, "body")]
    [InlineData("title", null)]
    public void NativeDocumentsRequireBothSourceFields(string? title, string? body)
    {
        var corpus = Create();
        corpus.Documents[0] = corpus.Documents[0] with { Title = "", Body = "" };
        corpus.Documents[1] = corpus.Documents[1] with { Title = title, Body = body };
        Assert.Equal(2, corpus.Validate(native: false));
        var error = Assert.Throws<ArgumentException>(() => corpus.Validate(native: true));
        Assert.Contains("answer", error.Message);
        corpus.Documents[1] = corpus.Documents[1] with { Title = "", Body = "Supporting text" };
        Assert.Equal(2, corpus.Validate(native: true));
    }

    [Fact]
    public void DiagnosticQueries_SelectDistinctLengthDecilesBreakingTiesById()
    {
        var corpus = Create();
        var query = corpus.Queries[0];
        corpus = corpus with
        {
            Queries =
            [
                query with { Id = "b", Text = "short" },
                query with { Id = "long", Text = "several words here" },
                query with { Id = "a", Text = "short" }
            ]
        };

        Assert.Equal(["a", "b", "long"], corpus.DiagnosticQueries(1, 2, 5, 9).Select(q => q.Id));
    }

    private static EvaluationCorpus Create() => new(
        [new("empty", "", [1, 0]), new("answer", "Supporting text", [0, 1])],
        [new("question", "Find supporting text", ["supporting"], [1, 0], new() { ["empty"] = 1 })],
        JsonSerializer.SerializeToElement(new { emptyDocumentIds = new[] { "empty" } }));
}
