using System.Text.Json;
using System.Text.Json.Serialization;
using Vespa.Models;
using Vespa.Query;
using Xunit;

namespace Vespa.Tests.Unit;

public class SearchRequestSerializationTests
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    // --- Hit matchfeatures ---

    [Fact]
    public void SearchHit_TensorMatchFeature_Deserializes()
    {
        // Tensor-valued match features render as JSON objects - a double-typed
        // dictionary made the whole search response deserialization throw.
        var json = """
        {
            "id": "id:test:music::1",
            "relevance": 1.0,
            "matchfeatures": {
                "bm25(title)": 1.5,
                "closeness(field,embedding)": {"type": "tensor<float>(x[2])", "values": [1.0, 2.0]}
            }
        }
        """;

        var hit = JsonSerializer.Deserialize<SearchHit<Dictionary<string, object>>>(json, JsonOpts);

        Assert.NotNull(hit);
        Assert.Equal(1.5, hit.GetMatchFeature("bm25(title)"));
        Assert.Null(hit.GetMatchFeature("closeness(field,embedding)"));
        Assert.Equal(JsonValueKind.Object, hit.MatchFeatures!["closeness(field,embedding)"].ValueKind);
    }

    // --- D19: new request parameters ---

    [Fact]
    public void ModelLanguage_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", ModelLanguage = "en_US" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"model.language\":\"en_US\"", json);
    }

    [Fact]
    public void ModelEncoding_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", ModelEncoding = "utf-8" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"model.encoding\":\"utf-8\"", json);
    }

    [Fact]
    public void CollapseSummary_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", CollapseSummary = "compact" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"collapse.summary\":\"compact\"", json);
    }

    [Fact]
    public void PresentationTemplate_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", PresentationTemplate = "mypage" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"presentation.template\":\"mypage\"", json);
    }

    [Fact]
    public void Timezone_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", Timezone = "Europe/Oslo" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"timezone\":\"Europe/Oslo\"", json);
    }

    [Fact]
    public void Select_Serializes()
    {
        var req = new VespaSearchRequest
        {
            Yql = "select * from music;",
            Select = "all(group(category) each(output(count())))"
        };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"select\":\"all(group(category) each(output(count())))\"", json);
    }

    [Fact]
    public void TraceQuery_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", TraceQuery = false };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"trace.query\":false", json);
    }

    // --- Model parameters ---

    [Fact]
    public void ModelRestrict_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", ModelRestrict = "music,video" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"model.restrict\":\"music,video\"", json);
    }

    [Fact]
    public void ModelSources_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", ModelSources = "cluster1,cluster2" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"model.sources\":\"cluster1,cluster2\"", json);
    }

    [Fact]
    public void ModelType_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", ModelType = "weakAnd" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"model.type\":\"weakAnd\"", json);
    }

    [Fact]
    public void ModelDefaultIndex_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", ModelDefaultIndex = "title" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"model.defaultIndex\":\"title\"", json);
    }

    [Fact]
    public void ModelFilter_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", ModelFilter = "year:2000" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"model.filter\":\"year:2000\"", json);
    }

    [Fact]
    public void ModelLocale_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", ModelLocale = "en-US" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"model.locale\":\"en-US\"", json);
    }

    [Fact]
    public void ModelQueryString_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", ModelQueryString = "rock and roll" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"model.queryString\":\"rock and roll\"", json);
    }

    [Fact]
    public void ModelSearchPath_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", ModelSearchPath = "0/0" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"model.searchPath\":\"0/0\"", json);
    }

    // --- Trace / diagnostics ---

    [Fact]
    public void TraceExplainLevel_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", TraceExplainLevel = 2 };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"trace.explainLevel\":2", json);
    }

    [Fact]
    public void TraceProfileDepth_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", TraceProfileDepth = 3 };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"trace.profileDepth\":3", json);
    }

    [Fact]
    public void TraceTimestamps_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", TraceTimestamps = true };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"trace.timestamps\":true", json);
    }

    // --- Presentation extras ---

    [Fact]
    public void PresentationTiming_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", PresentationTiming = true };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"presentation.timing\":true", json);
    }

    [Fact]
    public void PresentationFormatTensors_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", PresentationFormatTensors = "short" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"presentation.format.tensors\":\"short\"", json);
    }

    // --- Grouping tuning ---

    [Fact]
    public void GroupingDefaultMaxGroups_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", GroupingDefaultMaxGroups = 50 };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"grouping.defaultMaxGroups\":50", json);
    }

    [Fact]
    public void GroupingDefaultMaxHits_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", GroupingDefaultMaxHits = 20 };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"grouping.defaultMaxHits\":20", json);
    }

    [Fact]
    public void GroupingGlobalMaxGroups_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", GroupingGlobalMaxGroups = 5000 };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"grouping.globalMaxGroups\":5000", json);
    }

    // --- Other ---

    [Fact]
    public void SearchChain_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", SearchChain = "mychain" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"searchChain\":\"mychain\"", json);
    }

    [Fact]
    public void Recall_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", Recall = "+title:rock" };
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(req, JsonOpts));
        Assert.Equal("+title:rock", json.RootElement.GetProperty("recall").GetString());
    }

    [Fact]
    public void NoCache_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", NoCache = true };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"noCache\":true", json);
    }

    [Fact]
    public void HitCountEstimate_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", HitCountEstimate = true };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"hitcountestimate\":true", json);
    }

    // --- Null fields not emitted ---

    [Fact]
    public void NullFields_NotEmitted()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;" };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.DoesNotContain("model.restrict", json);
        Assert.DoesNotContain("model.sources", json);
        Assert.DoesNotContain("searchChain", json);
        Assert.DoesNotContain("recall", json);
        Assert.DoesNotContain("noCache", json);
        Assert.DoesNotContain("trace.explainLevel", json);
        Assert.DoesNotContain("presentation.timing", json);
        Assert.DoesNotContain("grouping.defaultMaxGroups", json);
    }

    // --- RankingConfig new fields ---

    [Fact]
    public void RankingConfig_SoftTimeout_Serializes()
    {
        var config = new RankingConfig { SoftTimeoutEnable = true, SoftTimeoutFactor = 0.7 };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"softtimeout.enable\":true", json);
        Assert.Contains("\"softtimeout.factor\":0.7", json);
    }

    [Fact]
    public void RankingConfig_Freshness_Serializes()
    {
        var config = new RankingConfig { Freshness = "1709596800" };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"freshness\":\"1709596800\"", json);
    }

    [Fact]
    public void RankingConfig_QueryCache_Serializes()
    {
        var config = new RankingConfig { QueryCache = true };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"queryCache\":true", json);
    }

    [Fact]
    public void RankingConfig_KeepRankCount_Serializes()
    {
        var config = new RankingConfig { KeepRankCount = 500 };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"keepRankCount\":500", json);
    }

    [Fact]
    public void RankingConfig_RankScoreDropLimit_Serializes()
    {
        var config = new RankingConfig { RankScoreDropLimit = 0.001 };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"rankScoreDropLimit\":0.001", json);
    }

    [Fact]
    public void RankingConfig_GlobalPhaseRerankCount_Serializes()
    {
        var config = new RankingConfig { GlobalPhaseRerankCount = 1000 };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"globalPhase.rerankCount\":1000", json);
    }

    [Fact]
    public void RankingConfig_MatchPhase_Serializes()
    {
        var config = new RankingConfig
        {
            MatchPhaseAttribute = "timestamp",
            MatchPhaseMaxHits = 10000,
            MatchPhaseAscending = true,
            MatchPhaseDiversityAttribute = "category",
            MatchPhaseDiversityMinGroups = 5
        };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"matchPhase.attribute\":\"timestamp\"", json);
        Assert.Contains("\"matchPhase.maxHits\":10000", json);
        Assert.Contains("\"matchPhase.ascending\":true", json);
        Assert.Contains("\"matchPhase.diversity.attribute\":\"category\"", json);
        Assert.Contains("\"matchPhase.diversity.minGroups\":5", json);
    }

    [Fact]
    public void RankingConfig_Sorting_Serializes()
    {
        var config = new RankingConfig { Sorting = "year -relevance" };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"sorting\":\"year -relevance\"", json);
    }

    [Fact]
    public void RankingConfig_NullNewFields_NotEmitted()
    {
        var config = new RankingConfig { Profile = "default" };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.DoesNotContain("softtimeout", json);
        Assert.DoesNotContain("freshness", json);
        Assert.DoesNotContain("queryCache", json);
        Assert.DoesNotContain("keepRankCount", json);
        Assert.DoesNotContain("rankScoreDropLimit", json);
        Assert.DoesNotContain("matchPhase", json);
        Assert.DoesNotContain("sorting", json);
    }

    // --- M13: New search request parameters ---

    [Fact]
    public void GroupingSessionCache_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", GroupingSessionCache = true };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"groupingSessionCache\":true", json);
    }

    [Fact]
    public void DispatchTopKProbability_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", DispatchTopKProbability = 0.99 };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"dispatch.topKProbability\":0.99", json);
    }

    [Fact]
    public void WeakAndReplace_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", WeakAndReplace = true };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"weakAnd.replace\":true", json);
    }

    [Fact]
    public void WandHits_Serializes()
    {
        var req = new VespaSearchRequest { Yql = "select * from music;", WandHits = 500 };
        var json = JsonSerializer.Serialize(req, JsonOpts);
        Assert.Contains("\"wand.hits\":500", json);
    }

    // --- M13: Ranking matching parameters ---

    [Fact]
    public void RankingConfig_MatchingNumThreadsPerSearch_Serializes()
    {
        var config = new RankingConfig { MatchingNumThreadsPerSearch = 4 };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"matching.numThreadsPerSearch\":4", json);
    }

    [Fact]
    public void RankingConfig_MatchingMinHitsPerThread_Serializes()
    {
        var config = new RankingConfig { MatchingMinHitsPerThread = 100 };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"matching.minHitsPerThread\":100", json);
    }

    [Fact]
    public void RankingConfig_MatchingTermwiseLimit_Serializes()
    {
        var config = new RankingConfig { MatchingTermwiseLimit = 0.01 };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"matching.termwiseLimit\":0.01", json);
    }

    [Fact]
    public void RankingConfig_MatchingApproximateThreshold_Serializes()
    {
        var config = new RankingConfig { MatchingApproximateThreshold = 0.05 };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"matching.approximateThreshold\":0.05", json);
    }

    [Fact]
    public void RankingConfig_SignificanceUseModel_Serializes()
    {
        var config = new RankingConfig { SignificanceUseModel = true };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains("\"significance.useModel\":true", json);
    }

    [Fact]
    public void RankingConfig_NullMatchingFields_NotEmitted()
    {
        var config = new RankingConfig { Profile = "default" };
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.DoesNotContain("matching.", json);
        Assert.DoesNotContain("significance.", json);
    }

    [Fact]
    public void WithUserInput_OverwritesParameterAtTheTopLevel()
    {
        const string text = """caffè "filtro" """;
        var request = new VespaSearchRequest { Yql = "select * from music where userInput(@text)" }
            .WithParameter("text", 42)
            .WithParameter("clientTag", "original");
        var updated = request.WithUserInput(paramName: "text", value: text);
        Assert.Equal(42, request.CustomParameters!["text"]);

        var json = JsonSerializer.SerializeToElement(updated, JsonOpts);
        Assert.Equal(text, json.GetProperty("text").GetString());
        Assert.Equal("original", json.GetProperty("clientTag").GetString());
        Assert.False(json.TryGetProperty("input", out _));
    }

    [Fact]
    public void SearchRequest_SnapshotsCallerOwnedDictionaries()
    {
        var rankingValues = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["weight"] = 2.0 };
        var input = new Dictionary<string, object?> { ["query(embedding)"] = 1.0 };
        var parameters = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["term"] = "original" };
        var request = new VespaSearchRequest
        {
            Input = input,
            CustomParameters = parameters,
            Ranking = new RankingConfig { Features = rankingValues, Properties = rankingValues }
        };

        input["query(embedding)"] = 4.0;
        rankingValues["weight"] = 5.0;
        parameters["term"] = "changed";
        var refined = request.WithParameter("TERM", "refined");

        Assert.Equal(1.0, request.Input!["query(embedding)"]);
        Assert.Equal(2.0, request.Ranking.Features!["WEIGHT"]);
        Assert.Equal(2.0, request.Ranking.Properties!["WEIGHT"]);
        Assert.Equal("original", Assert.Single(request.CustomParameters!).Value);
        Assert.Equal("refined", Assert.Single(refined.CustomParameters!).Value);
    }

    [Fact]
    public void WithRankProfile_LeavesOriginalRequestUnchanged()
    {
        var request = new VespaSearchRequest
        {
            Ranking = new RankingConfig { TotalRerankCount = 25 }
        };
        var original = request.WithRankProfile("original_profile");

        var refined = original.WithRankProfile("refined_profile");

        Assert.Equal("original_profile", original.Ranking!.Profile);
        Assert.Equal("refined_profile", refined.Ranking!.Profile);
        Assert.Equal(25, refined.Ranking.TotalRerankCount);
        Assert.Null(refined.Ranking.Features);
        Assert.Null(refined.Ranking.Properties);
    }

    [Fact]
    public void WithRankFeatureAndQueryTensor_LeaveOriginalDictionariesUnchanged()
    {
        var original = new VespaSearchRequest
        {
            Ranking = new RankingConfig
            {
                Features = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["query(weight)"] = 2.0 },
                Properties = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase) { ["scale"] = 1 }
            }
        }.WithQueryTensor("original", 1.0);

        var refined = original.WithRankFeature("threshold", 0.5).WithQueryTensor("refined", 2.0);

        Assert.Single(original.Ranking!.Features!);
        Assert.Single(original.Input!);
        Assert.Equal(2.0, refined.Ranking!.Features!["query(WEIGHT)"]);
        Assert.Equal(0.5, refined.Ranking.Features["query(threshold)"]);
        Assert.Equal(1, refined.Ranking.Properties!["SCALE"]);
        Assert.Equal(1.0, refined.Input!["query(original)"]);
        Assert.Equal(2.0, refined.Input["query(refined)"]);

        var withPropertyOverride = refined with
        {
            Ranking = refined.Ranking with { Properties = new Dictionary<string, object> { ["scale"] = 5 } }
        };
        Assert.Equal(1, original.Ranking.Properties!["scale"]);
        Assert.Equal(5, withPropertyOverride.Ranking.Properties!["scale"]);
    }

    [Fact]
    public void WithExpression_PreservesUnsetDictionaries()
    {
        var original = new VespaSearchRequest { Yql = "select * from doc" };

        var refined = original with { Hits = 5 };

        Assert.Null(refined.CustomParameters);
        Assert.Null(refined.Input);
        Assert.Null(refined.Ranking);
        Assert.Equal(original.Yql, refined.Yql);
    }

    [Fact]
    public void FluentSearchRequest_UsesTheSameReflectionJsonAsAnInitializer()
    {
        var (fluent, initializer) = EquivalentSearchRequests();
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(initializer, VespaJsonOptions.Default),
            JsonSerializer.SerializeToUtf8Bytes(fluent, VespaJsonOptions.Default));
    }

    [Fact]
    public void GeneratedSearchRequestJson_MatchesReflectionAndFlattensCustomParameters()
    {
        var (fluent, initializer) = EquivalentSearchRequests();
        var json = JsonSerializer.SerializeToUtf8Bytes(initializer, VespaProtocolJsonContext.Default.VespaSearchRequest);
        Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(fluent, VespaJsonOptions.Default), json);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.True(root.TryGetProperty("continue", out var continuation), "Expected a top-level continuation key.");
        Assert.Equal("AAAA", continuation.GetString());
        Assert.Equal(0.5, root.GetProperty("input.query(q)").GetDouble());
        Assert.Equal(1, root.GetProperty("ranking").GetProperty("features").GetProperty("query(weight)").GetInt32());
        Assert.False(root.TryGetProperty("custom_parameters", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SearchRequest_RoundTripsCustomParametersWithoutSharingMutableState(bool useSourceGeneration)
    {
        const string json = """
            {"yql":"select * from music where userInput(@text)","hits":5,"text":"caffè","nested":{"value":7},"optional":null}
            """;
        var metadata = TestSearchRequestJson.Default.VespaSearchRequest;
        var request = useSourceGeneration
            ? JsonSerializer.Deserialize(json, metadata)!
            : JsonSerializer.Deserialize<VespaSearchRequest>(json, JsonOpts)!;
        var parameters = request.CustomParameters!;

        Assert.Equal(5, request.Hits);
        Assert.Equal("caffè", Assert.IsType<JsonElement>(parameters["text"]).GetString());
        Assert.Equal(7, Assert.IsType<JsonElement>(parameters["nested"]).GetProperty("value").GetInt32());
        Assert.Null(parameters["optional"]);
        var updated = request.WithParameter("text", "replacement");
        Assert.Equal("caffè", Assert.IsType<JsonElement>(parameters["text"]).GetString());

        var outbound = useSourceGeneration
            ? JsonSerializer.SerializeToElement(updated, metadata)
            : JsonSerializer.SerializeToElement(updated, JsonOpts);
        Assert.Equal("replacement", outbound.GetProperty("text").GetString());
        Assert.Equal(7, outbound.GetProperty("nested").GetProperty("value").GetInt32());
        Assert.Equal(JsonValueKind.Null, outbound.GetProperty("optional").ValueKind);
        Assert.Throws<InvalidOperationException>(() => request.ExtensionData = new Dictionary<string, object?>());
    }

    private static (VespaSearchRequest Fluent, VespaSearchRequest Initializer) EquivalentSearchRequests()
    {
        var builder = YqlBuilder.Select().From("music").Limit(3).Offset(1);
        var fluent = new VespaSearchRequest()
            .WithYql(builder)
            .WithRankProfile("default")
            .WithRankFeature("weight", 1)
            .WithParameter("continue", "AAAA")
            .WithParameter("input.query(q)", 0.5);
        var initializer = new VespaSearchRequest
        {
            Yql = builder.Build(includeLimitOffset: false),
            Hits = 3,
            Offset = 1,
            Ranking = new RankingConfig
            {
                Profile = "default",
                Features = new Dictionary<string, object> { ["query(weight)"] = 1 }
            },
            CustomParameters = new Dictionary<string, object?>
            {
                ["continue"] = "AAAA",
                ["input.query(q)"] = 0.5
            }
        };

        return (fluent, initializer);
    }
}

[JsonSerializable(typeof(VespaSearchRequest))]
[JsonSerializable(typeof(JsonElement))]
internal sealed partial class TestSearchRequestJson : JsonSerializerContext;
