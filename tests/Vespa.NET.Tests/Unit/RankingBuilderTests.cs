using System.Text.Json;
using Vespa.Models;
using Vespa.Models.Attributes;
using Vespa.Query;
using Xunit;

namespace Vespa.Tests.Unit;

/// <summary>
/// Tests for RankingBuilder: fluent construction, serialization, and extension methods
/// </summary>
public class RankingBuilderTests
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    [Fact]
    public void WeakAnd_SerializesNativeParametersAndRejectsInvalidFrequencies()
    {
        var ranking = RankingBuilder.Create().WeakAnd(.6, .01).Build();
        var json = JsonSerializer.SerializeToElement(ranking, JsonOpts);
        Assert.Equal(.6, json.GetProperty("matching.weakand.stopwordLimit").GetDouble());
        Assert.Equal(.01, json.GetProperty("matching.weakand.adjustTarget").GetDouble());
        Assert.Throws<ArgumentOutOfRangeException>("stopwordLimit", () => RankingBuilder.Create().WeakAnd(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>("adjustTarget", () => RankingBuilder.Create().WeakAnd(adjustTarget: 1.01));
    }

    [Fact]
    public void WeakAnd_WritesExplicitDropAllOverridesAndOmitsTheDefault()
    {
        const string parameter = "matching.weakand.allowDropAll";
        var builder = RankingBuilder.WithProfile("hybrid");
        Assert.True(SerializeRanking(builder.WeakAnd(allowDropAll: true)).GetProperty(parameter).GetBoolean());
        Assert.False(SerializeRanking(builder.WeakAnd(allowDropAll: false)).GetProperty(parameter).GetBoolean());
        Assert.False(SerializeRanking(builder.WeakAnd(stopwordLimit: .6)).TryGetProperty(parameter, out _));

        static JsonElement SerializeRanking(RankingBuilder builder) =>
            JsonSerializer.SerializeToElement(new VespaSearchRequest().WithRanking(builder),
                VespaProtocolJsonContext.Default.VespaSearchRequest).GetProperty("ranking");
    }

    // --- Profile ---

    [Fact]
    public void WithProfile_SetsProfileName()
    {
        var config = RankingBuilder.WithProfile("semantic").Build();
        Assert.Equal("semantic", config.Profile);
    }

    [Fact]
    public void Create_ThenProfile_SetsProfileName()
    {
        var config = RankingBuilder.Create().Profile("bm25").Build();
        Assert.Equal("bm25", config.Profile);
    }

    [Fact]
    public void WithProfile_NoOtherFields_ReturnsMinimalConfig()
    {
        var config = RankingBuilder.WithProfile("default").Build();
        Assert.Null(config.Features);
        Assert.Null(config.RerankCount);
        Assert.Null(config.ListFeatures);
        Assert.Null(config.Properties);
    }

    // --- Features ---

    [Fact]
    public void Feature_ScalarDouble_SetInFeaturesDict()
    {
        var config = RankingBuilder.WithProfile("p")
            .Feature("query(threshold)", 0.8)
            .Build();

        Assert.NotNull(config.Features);
        Assert.Equal(0.8, config.Features["query(threshold)"]);
    }

    [Fact]
    public void Feature_MultipleFeatures_AllPresent()
    {
        var config = RankingBuilder.Create()
            .Feature("query(a)", 1.0)
            .Feature("query(b)", 2.0)
            .Build();

        Assert.Equal(2, config.Features!.Count);
        Assert.Equal(1.0, config.Features["query(a)"]);
        Assert.Equal(2.0, config.Features["query(b)"]);
    }

    [Fact]
    public void Feature_OverwritesSameKey()
    {
        var config = RankingBuilder.Create()
            .Feature("query(x)", 1.0)
            .Feature("query(x)", 99.0)
            .Build();

        Assert.Equal(99.0, config.Features!["query(x)"]);
    }

    [Fact]
    public void Feature_NoFeatures_FeaturesIsNull()
    {
        var config = RankingBuilder.WithProfile("p").Build();
        Assert.Null(config.Features);
    }

    [Fact]
    public void Feature_ObjectValue_StoredAsObject()
    {
        var tensor = new[] { 0.1, 0.2, 0.3 };
        var config = RankingBuilder.Create().Feature("query(embedding)", tensor).Build();
        Assert.Same(tensor, config.Features!["query(embedding)"]);
    }

    // --- RerankCount ---

    [Fact]
    public void RerankCount_SetsValue()
    {
        var config = RankingBuilder.WithProfile("p").RerankCount(200).Build();
        Assert.Equal(200, config.RerankCount);
    }

    [Fact]
    public void RerankCount_NotSet_IsNull()
    {
        var config = RankingBuilder.WithProfile("p").Build();
        Assert.Null(config.RerankCount);
    }

    // --- ListAllFeatures ---

    [Fact]
    public void ListAllFeatures_DefaultTrue()
    {
        var config = RankingBuilder.Create().ListAllFeatures().Build();
        Assert.True(config.ListFeatures);
    }

    [Fact]
    public void ListAllFeatures_ExplicitFalse()
    {
        var config = RankingBuilder.Create().ListAllFeatures(false).Build();
        Assert.False(config.ListFeatures);
    }

    [Fact]
    public void ListAllFeatures_NotCalled_IsNull()
    {
        var config = RankingBuilder.Create().Build();
        Assert.Null(config.ListFeatures);
    }

    // --- Property ---

    [Fact]
    public void Property_SetsRankProperty()
    {
        var config = RankingBuilder.Create().Property("vespa.matching.numthreadsperSearch", 4).Build();
        Assert.NotNull(config.Properties);
        Assert.Equal(4, config.Properties["vespa.matching.numthreadsperSearch"]);
    }

    [Fact]
    public void Property_None_IsNull()
    {
        var config = RankingBuilder.Create().Build();
        Assert.Null(config.Properties);
    }

    // --- Full pipeline ---

    [Fact]
    public void Build_FullConfig_AllFieldsSet()
    {
        var config = RankingBuilder
            .WithProfile("semantic")
            .Feature("query(threshold)", 0.7)
            .RerankCount(100)
            .ListAllFeatures(false)
            .Build();

        Assert.Equal("semantic", config.Profile);
        Assert.Equal(0.7, config.Features!["query(threshold)"]);
        Assert.Equal(100, config.RerankCount);
        Assert.False(config.ListFeatures);
    }

    // --- Implicit conversion operator ---

    [Fact]
    public void ImplicitConversion_ToRankingConfig()
    {
        RankingConfig config = RankingBuilder.WithProfile("bm25");
        Assert.Equal("bm25", config.Profile);
    }

    // --- WithRanking extension ---

    [Fact]
    public void WithRanking_SetsRankingOnRequest()
    {
        var request = new VespaSearchRequest { Yql = "select * from music;" }
            .WithRanking(RankingBuilder.WithProfile("semantic").RerankCount(50));

        Assert.NotNull(request.Ranking);
        Assert.Equal("semantic", request.Ranking!.Profile);
        Assert.Equal(50, request.Ranking.RerankCount);
    }

    [Fact]
    public void WithRanking_ReturnsNewRequest_ForChaining()
    {
        var request = new VespaSearchRequest { Yql = "select * from music;" };
        var returned = request.WithRanking(RankingBuilder.WithProfile("p"));
        Assert.Null(request.Ranking);
        Assert.Equal("p", returned.Ranking!.Profile);
        Assert.Equal(request.Yql, returned.Yql);
    }

    // --- WithRankFeature normalization (symmetry with RankingBuilder.Feature) ---

    [Fact]
    public void WithRankFeature_BareName_WrapsInQuery()
    {
        var request = new VespaSearchRequest { Yql = "select * from music;" }.WithRankFeature("threshold", 0.8);

        Assert.True(request.Ranking!.Features!.ContainsKey("query(threshold)"));
    }

    [Fact]
    public void WithRankFeature_FullFeatureReference_UsedAsIs()
    {
        // "query(x)" must not become "query(query(x))"
        var request = new VespaSearchRequest { Yql = "select * from music;" }.WithRankFeature("query(threshold)", 0.8);

        Assert.True(request.Ranking!.Features!.ContainsKey("query(threshold)"));
        Assert.Single(request.Ranking.Features);
    }

    // --- JSON serialization ---

    [Fact]
    public void Serialization_Profile_EmitsProfileField()
    {
        var request = new VespaSearchRequest
        {
            Yql = "select * from music;",
            Ranking = RankingBuilder.WithProfile("semantic")
        };

        var json = JsonSerializer.Serialize(request, JsonOpts);
        Assert.Contains(@"""profile"":""semantic""", json);
    }

    [Fact]
    public void Serialization_RerankCount_EmitsSecondPhaseField()
    {
        // Documented parameter is ranking.secondPhase.rerankCount (bare rerankCount is not)
        var config = RankingBuilder.Create().RerankCount(200).Build();
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains(@"""secondPhase.rerankCount"":200", json);
    }

    [Fact]
    public void Serialization_TotalRerankCount_EmitsSecondPhaseField()
    {
        var config = RankingBuilder.Create().TotalRerankCount(500).Build();
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains(@"""secondPhase.totalRerankCount"":500", json);
    }

    [Fact]
    public void Serialization_SecondPhaseRankScoreDropLimit_EmitsDottedKey()
    {
        var config = RankingBuilder.Create().SecondPhaseRankScoreDropLimit(0.5).Build();
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains(@"""secondPhase.rankScoreDropLimit"":0.5", json);
    }

    [Fact]
    public void Serialization_GlobalPhaseRankScoreDropLimit_EmitsDottedKey()
    {
        var config = RankingBuilder.Create().GlobalPhaseRankScoreDropLimit(0.25).Build();
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains(@"""globalPhase.rankScoreDropLimit"":0.25", json);
    }

    [Fact]
    public void Serialization_TotalKeepRankCount_EmitsField()
    {
        var config = RankingBuilder.Create().TotalKeepRankCount(4000).Build();
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains(@"""totalKeepRankCount"":4000", json);
    }

    [Fact]
    public void Serialization_MatchPhaseTotalMaxHits_EmitsDottedKey()
    {
        var config = RankingBuilder.Create().MatchPhase("popularity", totalMaxHits: 10000).Build();
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains(@"""matchPhase.totalMaxHits"":10000", json);
    }

    [Fact]
    public void Serialization_NullFields_NotEmitted()
    {
        var config = RankingBuilder.WithProfile("p").Build();
        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.DoesNotContain("matchFeatures", json);
        Assert.DoesNotContain("rerankCount", json);
        Assert.DoesNotContain("features", json);
    }

    [Fact]
    public void Serialization_Features_EmittedUnderFeaturesKey()
    {
        var config = RankingBuilder.Create()
            .Feature("query(threshold)", 0.8)
            .Build();

        var json = JsonSerializer.Serialize(config, JsonOpts);
        Assert.Contains(@"""features""", json);
        Assert.Contains("query(threshold)", json);
    }

    // --- Immutability: Build creates new dict copies ---

    [Fact]
    public void Build_CalledTwice_ReturnsSeparateInstances()
    {
        var builder = RankingBuilder.WithProfile("p").Feature("query(x)", 1.0);
        var c1 = builder.Build();
        var c2 = builder.Build();
        Assert.NotSame(c1, c2);
        Assert.NotSame(c1.Features, c2.Features);
    }

    // --- M8: New RankingBuilder methods ---

    [Fact]
    public void Sorting_SetsSortingSpec()
    {
        var config = RankingBuilder.WithProfile("p").Sorting("+year -relevance").Build();
        Assert.Equal("+year -relevance", config.Sorting);
    }

    [Fact]
    public void SortingBuilder_PreservesKeyOrderAndMappedNamesInTheRequest()
    {
        var sorting = new SortingBuilder()
            .OrderBy<SortProduct>(product => product.Price)
            .OrderByRelevance()
            .OrderBy("labels.key", SortDirection.Descending);
        var request = YqlBuilder.Select().From("product").ToSearchRequest()
            .WithRanking(RankingBuilder.WithProfile("semantic")
                .Sorting(sorting.Build())
                .Feature("query(weight)", 0.8));

        sorting.OrderBy("quantity");
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(request, JsonOpts));
        var ranking = json.RootElement.GetProperty("ranking");
        Assert.Equal("+unit_price -[relevance] -labels.key", ranking.GetProperty("sorting").GetString());
        Assert.Equal("semantic", ranking.GetProperty("profile").GetString());
        Assert.Equal(0.8, ranking.GetProperty("features").GetProperty("query(weight)").GetDouble());
    }

    [Theory]
    [InlineData("")]
    [InlineData("price -quantity")]
    [InlineData("lowercase(title)")]
    [InlineData("labels{\"some key\"}")]
    public void SortingBuilder_RejectsValuesOtherThanAttributeNames(string attribute)
    {
        var exception = Assert.Throws<ArgumentException>(() => new SortingBuilder().OrderBy(attribute));
        Assert.Equal("attribute", exception.ParamName);
    }

    [Fact]
    public void SortingBuilder_RequiresAKey()
    {
        Assert.Throws<InvalidOperationException>(() => new SortingBuilder().Build());
    }

    [Fact]
    public void SortingBuilder_AllowsExplicitAscendingRelevance()
    {
        var sorting = new SortingBuilder().OrderByRelevance(SortDirection.Ascending);

        Assert.Equal("+[relevance]", sorting.Build());
    }

    [Fact]
    public void SortingBuilder_RejectsUndefinedDirectionBeforeAddingTheKey()
    {
        var sorting = new SortingBuilder().OrderBy("price");

        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => sorting.OrderBy("quantity", (SortDirection)42));
        Assert.Equal("direction", exception.ParamName);
        Assert.Equal("+price", sorting.Build());
    }

    private sealed record SortProduct
    {
        [VespaField(Name = "unit_price")]
        public double Price { get; init; }
    }

    [Fact]
    public void SoftTimeout_SetsEnableAndFactor()
    {
        var config = RankingBuilder.WithProfile("p").SoftTimeout(true, 0.6).Build();
        Assert.True(config.SoftTimeoutEnable);
        Assert.Equal(0.6, config.SoftTimeoutFactor);
    }

    [Fact]
    public void SoftTimeout_EnableOnly()
    {
        var config = RankingBuilder.WithProfile("p").SoftTimeout().Build();
        Assert.True(config.SoftTimeoutEnable);
        Assert.Null(config.SoftTimeoutFactor);
    }

    [Fact]
    public void Freshness_SetsValue()
    {
        var config = RankingBuilder.Create().Freshness("1709596800").Build();
        Assert.Equal("1709596800", config.Freshness);
    }

    [Fact]
    public void QueryCache_SetsTrue()
    {
        var config = RankingBuilder.Create().QueryCache().Build();
        Assert.True(config.QueryCache);
    }

    [Fact]
    public void KeepRankCount_SetsValue()
    {
        var config = RankingBuilder.Create().KeepRankCount(500).Build();
        Assert.Equal(500, config.KeepRankCount);
    }

    [Fact]
    public void RankScoreDropLimit_SetsValue()
    {
        var config = RankingBuilder.Create().RankScoreDropLimit(0.001).Build();
        Assert.Equal(0.001, config.RankScoreDropLimit);
    }

    [Fact]
    public void GlobalPhaseRerankCount_SetsValue()
    {
        var config = RankingBuilder.Create().GlobalPhaseRerankCount(1000).Build();
        Assert.Equal(1000, config.GlobalPhaseRerankCount);
    }

    [Fact]
    public void MatchPhase_SetsAllFields()
    {
        var config = RankingBuilder.Create()
            .MatchPhase("timestamp", maxHits: 10000, direction: SortDirection.Ascending)
            .Build();
        Assert.Equal("timestamp", config.MatchPhaseAttribute);
        Assert.Equal(10000, config.MatchPhaseMaxHits);
        Assert.True(config.MatchPhaseAscending);
    }

    [Theory]
    [InlineData(SortDirection.Ascending, JsonValueKind.True)]
    [InlineData(SortDirection.Descending, JsonValueKind.False)]
    [InlineData(null, JsonValueKind.Undefined)]
    public void MatchPhase_SerializesDirectionAsTheNativeBoolean(SortDirection? direction, JsonValueKind expected)
    {
        var ranking = RankingBuilder.Create()
            .MatchPhase("timestamp", direction: direction, totalMaxHits: 100)
            .Build();

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ranking, JsonOpts));
        json.RootElement.TryGetProperty("matchPhase.ascending", out var ascending);
        Assert.Equal(expected, ascending.ValueKind);
    }

    [Fact]
    public void MatchPhase_RejectsUnknownDirectionBeforeUpdatingTheBuilder()
    {
        var builder = RankingBuilder.Create().MatchPhase("price", direction: SortDirection.Descending);

        Assert.Throws<ArgumentOutOfRangeException>("direction", () => builder.MatchPhase("quantity", direction: (SortDirection)42));
        var ranking = builder.Build();
        Assert.Equal("price", ranking.MatchPhaseAttribute);
        Assert.False(ranking.MatchPhaseAscending);
    }

    [Fact]
    public void MatchPhaseDiversity_SetsFields()
    {
        var config = RankingBuilder.Create()
            .MatchPhaseDiversity("category", minGroups: 5)
            .Build();
        Assert.Equal("category", config.MatchPhaseDiversityAttribute);
        Assert.Equal(5, config.MatchPhaseDiversityMinGroups);
    }

    [Fact]
    public void FullPipeline_WithAllNewFields()
    {
        var config = RankingBuilder.WithProfile("semantic")
            .Feature("query(threshold)", 0.7)
            .RerankCount(200)
            .Sorting("+year")
            .SoftTimeout(true, 0.5)
            .Freshness("1709596800")
            .QueryCache()
            .KeepRankCount(300)
            .RankScoreDropLimit(0.01)
            .GlobalPhaseRerankCount(500)
            .MatchPhase("timestamp", maxHits: 5000, direction: SortDirection.Descending)
            .MatchPhaseDiversity("genre", minGroups: 3)
            .Build();

        Assert.Equal("semantic", config.Profile);
        Assert.Equal(200, config.RerankCount);
        Assert.Equal("+year", config.Sorting);
        Assert.True(config.SoftTimeoutEnable);
        Assert.Equal(0.5, config.SoftTimeoutFactor);
        Assert.Equal("1709596800", config.Freshness);
        Assert.True(config.QueryCache);
        Assert.Equal(300, config.KeepRankCount);
        Assert.Equal(0.01, config.RankScoreDropLimit);
        Assert.Equal(500, config.GlobalPhaseRerankCount);
        Assert.Equal("timestamp", config.MatchPhaseAttribute);
        Assert.Equal(5000, config.MatchPhaseMaxHits);
        Assert.False(config.MatchPhaseAscending);
        Assert.Equal("genre", config.MatchPhaseDiversityAttribute);
        Assert.Equal(3, config.MatchPhaseDiversityMinGroups);
    }

    // --- M13: Matching parameters ---

    [Fact]
    public void Matching_SetsAllFields()
    {
        var config = RankingBuilder.WithProfile("p")
            .Matching(numThreadsPerSearch: 4, minHitsPerThread: 100, termwiseLimit: 0.01, approximateThreshold: 0.05)
            .Build();

        Assert.Equal(4, config.MatchingNumThreadsPerSearch);
        Assert.Equal(100, config.MatchingMinHitsPerThread);
        Assert.Equal(0.01, config.MatchingTermwiseLimit);
        Assert.Equal(0.05, config.MatchingApproximateThreshold);
    }

    [Fact]
    public void Matching_PartialFields()
    {
        var config = RankingBuilder.WithProfile("p")
            .Matching(numThreadsPerSearch: 2)
            .Build();

        Assert.Equal(2, config.MatchingNumThreadsPerSearch);
        Assert.Null(config.MatchingMinHitsPerThread);
        Assert.Null(config.MatchingTermwiseLimit);
    }

    [Fact]
    public void NearestNeighborMatching_SerializesVespaParametersAlongsideMatching()
    {
        var config = RankingBuilder.WithProfile("semantic")
            .Matching(approximateThreshold: .02)
            .NearestNeighborMatching(postFilterThreshold: .9, filterFirstThreshold: .7,
                filterFirstExploration: .03, explorationSlack: .1, targetHitsMaxAdjustmentFactor: 2)
            .Build();
        var json = JsonSerializer.SerializeToElement(config, JsonOpts);
        Assert.Equal(.02, json.GetProperty("matching.approximateThreshold").GetDouble());
        Assert.Equal(.9, json.GetProperty("matching.postFilterThreshold").GetDouble());
        Assert.Equal(.7, json.GetProperty("matching.filterFirstThreshold").GetDouble());
        Assert.Equal(.03, json.GetProperty("matching.filterFirstExploration").GetDouble());
        Assert.Equal(.1, json.GetProperty("matching.explorationSlack").GetDouble());
        Assert.Equal(2, json.GetProperty("matching.targetHitsMaxAdjustmentFactor").GetDouble());

        var defaultMatching = JsonSerializer.SerializeToElement(RankingBuilder.Create().NearestNeighborMatching().Build(), JsonOpts);
        Assert.Empty(defaultMatching.EnumerateObject());
    }

    [Fact]
    public void NearestNeighborMatching_RejectsOutOfRangeAndUnusedOptions()
    {
        var builder = RankingBuilder.Create();
        Assert.Throws<ArgumentOutOfRangeException>("postFilterThreshold", () => builder.NearestNeighborMatching(postFilterThreshold: -.01));
        Assert.Throws<ArgumentOutOfRangeException>("filterFirstThreshold", () => builder.NearestNeighborMatching(filterFirstThreshold: double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>("filterFirstExploration", () => builder.NearestNeighborMatching(filterFirstThreshold: .4, filterFirstExploration: 1.01));
        Assert.Throws<ArgumentOutOfRangeException>("explorationSlack", () => builder.NearestNeighborMatching(explorationSlack: double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>("targetHitsMaxAdjustmentFactor", () => builder.NearestNeighborMatching(targetHitsMaxAdjustmentFactor: .99));
        Assert.Throws<ArgumentException>("filterFirstExploration", () => builder.NearestNeighborMatching(filterFirstExploration: .01));
        Assert.Throws<ArgumentException>("filterFirstThreshold", () => builder.NearestNeighborMatching(filterFirstThreshold: .4));
    }

    [Fact]
    public void AnnTimeBudget_SerializesAsWholeMilliseconds()
    {
        var request = new VespaSearchRequest().WithRanking(RankingBuilder.WithProfile("semantic")
            .AnnTimeBudget(TimeSpan.FromTicks(255_000))
            .NearestNeighborMatching(postFilterThreshold: .9));
        var json = JsonSerializer.SerializeToElement(request, VespaProtocolJsonContext.Default.VespaSearchRequest);
        var ranking = json.GetProperty("ranking");

        Assert.Equal("25ms", ranking.GetProperty("matching.anntimebudget").GetString());
        Assert.Equal(.9, ranking.GetProperty("matching.postFilterThreshold").GetDouble());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(9_999)]
    public void AnnTimeBudget_RejectsLessThanOneMillisecond(long ticks)
    {
        var builder = RankingBuilder.Create();
        Assert.Throws<ArgumentOutOfRangeException>("budget", () => builder.AnnTimeBudget(TimeSpan.FromTicks(ticks)));
    }

    [Fact]
    public void AnnTimeout_SerializesVespaOverridesAndOmitsUnsetValues()
    {
        const string enable = "matching.anntimeout.enable";
        const string factor = "matching.anntimeout.factor";
        var builder = RankingBuilder.WithProfile("semantic");
        var unset = SerializeRanking(builder);
        Assert.False(unset.TryGetProperty(enable, out _));
        Assert.False(unset.TryGetProperty(factor, out _));

        var enabled = SerializeRanking(builder.AnnTimeout(factor: .5));
        Assert.True(enabled.GetProperty(enable).GetBoolean());
        Assert.Equal(.5, enabled.GetProperty(factor).GetDouble());

        var disabled = SerializeRanking(builder.AnnTimeout(enable: false));
        Assert.False(disabled.GetProperty(enable).GetBoolean());
        Assert.False(disabled.TryGetProperty(factor, out _));

        static JsonElement SerializeRanking(RankingBuilder builder) =>
            JsonSerializer.SerializeToElement(new VespaSearchRequest().WithRanking(builder),
                VespaProtocolJsonContext.Default.VespaSearchRequest).GetProperty("ranking");
    }

    [Theory]
    [InlineData(-.01)]
    [InlineData(1.01)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void AnnTimeout_RejectsFactorOutsideUnitInterval(double factor)
    {
        var builder = RankingBuilder.Create();
        Assert.Throws<ArgumentOutOfRangeException>("factor", () => builder.AnnTimeout(factor: factor));
    }

    [Fact]
    public void SignificanceUseModel_SetsTrue()
    {
        var config = RankingBuilder.WithProfile("p").SignificanceUseModel().Build();
        Assert.True(config.SignificanceUseModel);
    }

    [Fact]
    public void SignificanceUseModel_NotCalled_IsNull()
    {
        var config = RankingBuilder.WithProfile("p").Build();
        Assert.Null(config.SignificanceUseModel);
    }
}
