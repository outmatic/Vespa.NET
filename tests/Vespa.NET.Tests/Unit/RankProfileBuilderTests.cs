using System.Globalization;
using System.IO.Compression;
using Vespa.Models.Attributes;
using Vespa.Models.Schema;
using Vespa.Query;
using Vespa.Schema;
using Xunit;

namespace Vespa.Tests.Unit;

public class RankProfileBuilderTests
{
    [Fact]
    public void Package_UsesTheFrozenProfilesForTheirOwnSchema()
    {
        var original = new ApplicationPackageOptions();
        RankProfileBuilder<RankedArticle> builder = null!;
        var parameters = new[] { "factor" };
        var options = original.WithRankProfile<RankedArticle>("hybrid-score", profile =>
        {
            builder = profile;
            profile.Inherits("default")
                .FirstPhase(0.75 * profile.Bm25(article => article.Headline) + profile.Closeness(article => article.Embedding))
                .SecondPhase(RankExpression.Call("boost", 2), rerankCount: 50)
                .Function("boost", profile.Attribute(article => article.Popularity) * RankExpression.Reference("factor"), parameters)
                .GlobalPhase(RankExpression.Raw("if(query(weight) > 0,\n    query(weight), 1)"), rerankCount: 10);
        });
        builder.FirstPhase(3);
        parameters[0] = "changed";

        var schema = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);
        Assert.Contains("rank-profile hybrid-score inherits default {", schema);
        Assert.Contains("index: enable-bm25", schema);
        Assert.Contains("expression: ((0.75 * bm25(article_title)) + closeness(field, vector_embedding))", schema);
        Assert.Contains("expression: boost(2)\n            rerank-count: 50", schema);
        Assert.Contains("function boost(factor)", schema);
        Assert.Contains("expression: (attribute(popularity_score) * factor)", schema);
        Assert.Contains("expression {\n                if(query(weight) > 0,", schema);
        Assert.Contains("rerank-count: 10", schema);
        Assert.Single(schema.Split("query(query_vector_embedding)").Skip(1));
        Assert.DoesNotContain("hybrid-score", VespaSchemaBuilder.GenerateSchema<RankedArticle>(original));

        using var output = new MemoryStream();
        VespaSchemaBuilder.GenerateApplicationPackage(output, [typeof(RankedArticle), typeof(OtherArticle)], options);
        output.Position = 0;
        using var zip = new ZipArchive(output);
        using var articleSchema = new StreamReader(zip.GetEntry("schemas/ranked_article.sd")!.Open());
        Assert.Equal(schema, articleSchema.ReadToEnd());
        using var otherSchema = new StreamReader(zip.GetEntry("schemas/other_article.sd")!.Open());
        Assert.DoesNotContain("hybrid-score", otherSchema.ReadToEnd());
    }

    [Fact]
    public void Profiles_KeepAttributeFunctionTargetsAndAllowARuntimeDefault()
    {
        var options = new ApplicationPackageOptions()
            .WithRankProfile<OtherArticle>("runtime", p => p.FirstPhase(1))
            .WithRankProfile<RankedArticle>("default", p => p.FirstPhase(p.Closeness(a => a.Embedding)));

        var attributed = VespaSchemaBuilder.GenerateSchema<OtherArticle>(options);
        Assert.Contains("function original_score()", attributed.Split("rank-profile runtime")[0]);
        var runtime = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);
        Assert.Single(runtime.Split("rank-profile default {").Skip(1));
        Assert.Contains("query(query_vector_embedding) tensor<float>(x[2])", runtime);
        Assert.Contains("expression: closeness(field, vector_embedding)", runtime);
    }

    [Fact]
    public void Profiles_RejectDuplicateNamesAndMissingTargets()
    {
        var options = new ApplicationPackageOptions()
            .WithRankProfile<OtherArticle>("runtime", p => p.FirstPhase(1));

        Assert.Throws<ArgumentException>("name", () => options.WithRankProfile<OtherArticle>(
            "runtime", _ => throw new InvalidOperationException("Duplicate profiles must fail before invoking the callback.")));
        var conflict = options.WithRankProfile<OtherArticle>("original", p => p.FirstPhase(1));
        Assert.Throws<InvalidOperationException>(() => VespaSchemaBuilder.GenerateSchema<OtherArticle>(conflict));
        using var output = new MemoryStream();
        Assert.Throws<ArgumentException>("options", () => VespaSchemaBuilder.GenerateApplicationPackage<RankedArticle>(output, options));
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void QueryInputs_FreezeDefaultsAndRenderIndependentlyOfInheritedTensorInputs()
    {
        RankProfileBuilder<RankedArticle> builder = null!;
        var options = new ApplicationPackageOptions().WithRankProfile<RankedArticle>("weighted", profile =>
        {
            builder = profile;
            profile.Inherits("default").QueryInput("weight", 0.25).FirstPhase(RankExpression.Query("weight"));
        });
        builder.QueryInput("added_later", 1);

        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("it-IT");
            var schema = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);
            var weighted = schema.Split("rank-profile weighted inherits default")[1];
            Assert.Contains("query(weight) double: 0.25", weighted);
            Assert.DoesNotContain("query(query_vector_embedding)", weighted);
            Assert.DoesNotContain("added_later", schema);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void WeakAnd_UsesInvariantFrequenciesAndWritesExplicitFalse()
    {
        var options = new ApplicationPackageOptions()
            .WithRankProfile<RankedArticle>("pruned", p => p.WeakAnd(.6, .01, allowDropAll: false))
            .WithRankProfile<RankedArticle>("inherited", p => p.Inherits("pruned").WeakAnd());

        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("it-IT");
            var schema = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);
            Assert.Contains("weakand {\n            stopword-limit: 0.6\n            adjust-target: 0.01\n            allow-drop-all: false\n", schema);
            Assert.Single(schema.Split("weakand {").Skip(1));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Throws<ArgumentOutOfRangeException>("stopwordLimit", () =>
            new ApplicationPackageOptions().WithRankProfile<RankedArticle>("invalid", p => p.WeakAnd(stopwordLimit: -1)));
        Assert.Throws<ArgumentOutOfRangeException>("adjustTarget", () =>
            new ApplicationPackageOptions().WithRankProfile<RankedArticle>("invalid", p => p.WeakAnd(adjustTarget: double.NaN)));
    }

    [Theory]
    [InlineData(0, 0.000001, "0.0", "0.000001")]
    [InlineData(1, 0.00000005, "1.0", "0.00000005")]
    public void RankProfileNumbers_UsePlainDecimalLiterals(double limit, double target, string limitLiteral, string targetLiteral)
    {
        var options = new ApplicationPackageOptions().WithRankProfile<RankedArticle>("pruned", p => p
            .WeakAnd(stopwordLimit: limit, adjustTarget: target)
            .QueryInput("weight", -target));
        var schema = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);

        Assert.Contains($"stopword-limit: {limitLiteral}\n", schema);
        Assert.Contains($"adjust-target: {targetLiteral}\n", schema);
        Assert.Contains($"query(weight) double: -{targetLiteral}\n", schema);
    }

    [Fact]
    public void MatchPhaseAndTotalKeepRankCount_PersistBudgetsAndMappedAttribute()
    {
        var options = new ApplicationPackageOptions().WithRankProfile<RankedArticle>("bounded", profile => profile
            .Inherits("default")
            .MatchPhase(article => article.Popularity, totalMaxHits: 400, direction: SortDirection.Ascending)
            .TotalKeepRankCount(250));

        var schema = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);
        Assert.Contains("match-phase {\n            attribute: popularity_score\n            order: ascending\n            total-max-hits: 400\n", schema);
        Assert.Contains("first-phase {\n            total-keep-rank-count: 250\n", schema);
    }

    [Fact]
    public void MatchPhaseAndKeepRankCount_EmitPerNodeBudgets()
    {
        var options = new ApplicationPackageOptions().WithRankProfile<RankedArticle>("bounded", profile => profile
            .Inherits("default").MatchPhase(article => article.Popularity, maxHits: 400).KeepRankCount(250));

        var schema = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);
        Assert.Contains("match-phase {\n            attribute: popularity_score\n            max-hits: 400\n", schema);
        Assert.Contains("first-phase {\n            keep-rank-count: 250\n", schema);
    }

    [Theory]
    [InlineData(false, "8.650.16")]
    [InlineData(true, "8.657.27")]
    public void TotalRankBudgets_DeclareTheRequiredVersion(bool includeTotalMatchPhase, string requiredVersion)
    {
        var options = new ApplicationPackageOptions().WithRankProfile<RankedArticle>("bounded", profile =>
        {
            profile.Inherits("default").TotalKeepRankCount(250);
            if (includeTotalMatchPhase)
                profile.MatchPhase(article => article.Popularity, totalMaxHits: 400);
        });

        using var package = new MemoryStream();
        Assert.Throws<ArgumentException>("options", () => VespaSchemaBuilder.GenerateApplicationPackage<RankedArticle>(
            package, options with { MinimumRequiredVespaVersion = new Version(8, 640, 27) }));
        VespaSchemaBuilder.GenerateApplicationPackage<RankedArticle>(package, options);
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var services = new StreamReader(archive.GetEntry("services.xml")!.Open());
        Assert.Contains("minimum-required-vespa-version=\"" + requiredVersion + "\"", services.ReadToEnd());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void MatchPhaseAndTotalKeepRankCount_RejectNonPositiveCounts(int count)
    {
        var options = new ApplicationPackageOptions();
        Assert.Throws<ArgumentOutOfRangeException>("totalMaxHits", () => options.WithRankProfile<RankedArticle>(
            "bounded", profile => profile.MatchPhase(article => article.Popularity, totalMaxHits: count)));
        Assert.Throws<ArgumentException>("totalMaxHits", () => options.WithRankProfile<RankedArticle>(
            "bounded", profile => profile.MatchPhase(article => article.Popularity, maxHits: 1, totalMaxHits: 2)));
        Assert.Throws<ArgumentOutOfRangeException>("count", () => options.WithRankProfile<RankedArticle>(
            "bounded", profile => profile.TotalKeepRankCount(count)));
    }

    [Fact]
    public void TensorInputsAndTotalRerankCount_AreDeclaredInTheProfile()
    {
        var tensor = TensorTypeSpec.Float().WithIndexedDimension("x", 3);
        var options = new ApplicationPackageOptions().WithRankProfile<RankedArticle>("weighted", profile => profile
            .QueryInput("search_vector", tensor)
            .SecondPhase(1, totalRerankCount: 20));
        tensor.WithMappedDimension("late");

        var schema = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);
        Assert.Contains("query(search_vector) tensor<float>(x[3])\n", schema);
        Assert.Contains("total-rerank-count: 20", schema);
        Assert.Throws<ArgumentException>("totalRerankCount", () => options.WithRankProfile<RankedArticle>(
            "ambiguous", profile => profile.SecondPhase(1, rerankCount: 10, totalRerankCount: 20)));

        using var package = new MemoryStream();
        Assert.Throws<ArgumentException>("options", () => VespaSchemaBuilder.GenerateApplicationPackage<RankedArticle>(
            package, options with { MinimumRequiredVespaVersion = new Version(8, 640, 27) }));
        VespaSchemaBuilder.GenerateApplicationPackage<RankedArticle>(package, options);
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var services = new StreamReader(archive.GetEntry("services.xml")!.Open());
        Assert.Contains("minimum-required-vespa-version=\"8.650.16\"", services.ReadToEnd());
    }

    [Fact]
    public void QueryInputs_RejectDuplicateNamesInvalidDefaultsAndTensorConflicts()
    {
        var options = new ApplicationPackageOptions();
        Assert.Throws<ArgumentException>("name", () => options.WithRankProfile<RankedArticle>(
            "weighted", profile => profile.QueryInput("query(weight)", 1)));
        Assert.Throws<ArgumentOutOfRangeException>("defaultValue", () => options.WithRankProfile<RankedArticle>(
            "weighted", profile => profile.QueryInput("weight", double.PositiveInfinity)));
        Assert.Throws<ArgumentException>("name", () => options.WithRankProfile<RankedArticle>(
            "weighted", profile => profile.QueryInput("weight", 1).QueryInput("weight", 2)));

        var conflict = options.WithRankProfile<RankedArticle>(
            "weighted", profile => profile.Inherits("default").QueryInput("query_vector_embedding", 1));
        Assert.Throws<InvalidOperationException>(() => VespaSchemaBuilder.GenerateSchema<RankedArticle>(conflict));
    }

    [Fact]
    public void MultipleParentsAndScoreCutoffs_AreFrozenAndUseInvariantCulture()
    {
        var additionalParents = new[] { "functions" };
        var options = new ApplicationPackageOptions()
            .WithRankProfile<RankedArticle>("functions", profile => profile.Function("quality", 1))
            .WithRankProfile<RankedArticle>("filtered", profile => profile
                .Inherits("default", additionalParents)
                .RankScoreDropLimits(firstPhase: -.5, secondPhase: 1.25, globalPhase: 2));
        additionalParents[0] = "late";

        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("it-IT");
            var schema = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);
            var filtered = schema.Split("rank-profile filtered inherits default, functions {")[1];
            Assert.Contains("first-phase {\n            rank-score-drop-limit: -0.5", filtered);
            Assert.Contains("second-phase {\n            rank-score-drop-limit: 1.25", filtered);
            Assert.Contains("global-phase {\n            rank-score-drop-limit: 2.0\n", filtered);
            Assert.DoesNotContain("inputs {", filtered);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Theory]
    [InlineData(1e-20, "0.00000000000000000001")]
    [InlineData(1e20, "100000000000000000000.0")]
    public void ScoreCutoffs_ExpandScientificNotation(double limit, string literal)
    {
        var options = new ApplicationPackageOptions().WithRankProfile<RankedArticle>("cutoff",
            profile => profile.FirstPhase(1).RankScoreDropLimits(firstPhase: limit));

        Assert.Contains($"rank-score-drop-limit: {literal}\n", VespaSchemaBuilder.GenerateSchema<RankedArticle>(options));
    }

    [Fact]
    public void RankProfiles_RejectDuplicateParentsAndNonFiniteCutoffs()
    {
        var options = new ApplicationPackageOptions();
        Assert.Throws<ArgumentException>("additionalProfiles", () => options.WithRankProfile<RankedArticle>(
            "duplicate", profile => profile.Inherits("default", "default")));
        Assert.Throws<ArgumentOutOfRangeException>("globalPhase", () => options.WithRankProfile<RankedArticle>(
            "invalid", profile => profile.RankScoreDropLimits(globalPhase: double.NaN)));
    }

    [Fact]
    public void Expressions_PreserveOperandGroupingAndIgnoreCurrentCulture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("it-IT");
            var score = (RankExpression.Raw("x + y") - 0.5) / (RankExpression.Query("scale") * 2);
            Assert.Equal("(((x + y) - 0.5) / (query(scale) * 2))", score.ToString());
            var lexical = RankExpression.Bm25("article_title");
            var distance = RankExpression.Distance("vector_embedding");
            Assert.Equal("normalize_linear(bm25(article_title))", RankExpression.NormalizeLinear(lexical).ToString());
            Assert.Equal("reciprocal_rank(bm25(article_title))", RankExpression.ReciprocalRank(lexical).ToString());
            Assert.Equal("reciprocal_rank(bm25(article_title), 10.5)", RankExpression.ReciprocalRank(lexical, 10.5).ToString());
            Assert.Equal("reciprocal_rank_fusion(bm25(article_title), distance(field, vector_embedding))",
                RankExpression.ReciprocalRankFusion(lexical, distance).ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Expressions_RejectMalformedIdentifiersAndNonFiniteLiterals()
    {
        Assert.Throws<ArgumentException>("name", () => RankExpression.Call("max)", 1, 2));
        Assert.Throws<ArgumentException>("field", () => RankExpression.Attribute("foo..bar"));
        Assert.Throws<ArgumentException>("field", () => RankExpression.Distance("foo..bar"));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => RankExpression.Call("max", double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>("k", () => RankExpression.ReciprocalRank(RankExpression.Reference("score"), double.NaN));
        Assert.Throws<ArgumentException>("features", () => RankExpression.ReciprocalRankFusion(RankExpression.Reference("score")));
        Assert.Throws<ArgumentException>("parameters", () => new ApplicationPackageOptions()
            .WithRankProfile<RankedArticle>("runtime", p => p.Function("score", 1, "x", "x")));
    }

    [Fact]
    public void FeatureConsumers_RejectLiteralsAndComputedExpressions()
    {
        var feature = RankExpression.Bm25("article_title");
        var score = feature + 1;

        Assert.Throws<ArgumentException>("feature", () => RankExpression.NormalizeLinear(score));
        Assert.Throws<ArgumentException>("feature", () => RankExpression.ReciprocalRank(1));
        Assert.Throws<ArgumentException>("features", () => RankExpression.ReciprocalRankFusion(feature, score));
        Assert.Throws<ArgumentException>("features", () => new ApplicationPackageOptions()
            .WithRankProfile<RankedArticle>("weighted", profile => profile.MatchFeatures(score)));
        Assert.Throws<ArgumentException>("features", () => new ApplicationPackageOptions()
            .WithRankProfile<RankedArticle>("weighted", profile => profile.SummaryFeatures(1)));
    }

    [Fact]
    public void ExportedFeatures_UseBlocksForMultilineReferences()
    {
        var options = new ApplicationPackageOptions().WithRankProfile<RankedArticle>("features", profile => profile
            .MatchFeatures(RankExpression.Raw("distance(field,\n vector_embedding)"))
            .SummaryFeatures(RankExpression.Raw("bm25(\r\n article_title)")));

        var schema = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);

        Assert.Contains("match-features {\n", schema);
        Assert.Contains("summary-features {\n", schema);
        Assert.DoesNotContain('\r', schema);
    }

    [Fact]
    public void SameNameInheritedProfile_DeclaresTheChildTensorInput()
    {
        var options = new ApplicationPackageOptions().WithRankProfile<ChildArticle>("hybrid", profile => profile
            .Inherits("hybrid").FirstPhase(profile.Closeness(article => article.Embedding)));
        var schema = VespaSchemaBuilder.GenerateSchema<ChildArticle>(options);

        Assert.Contains("query(query_embedding) tensor<float>(x[2])", schema.Split("rank-profile hybrid inherits hybrid")[1]);
    }

    [Fact]
    public void ExportedFeatures_AreFrozenAndCanClearInheritedLists()
    {
        RankProfileBuilder<RankedArticle> builder = null!;
        var features = new[] { RankExpression.Reference("firstPhase") };
        var options = new ApplicationPackageOptions()
            .WithRankProfile<RankedArticle>("with-features", profile =>
            {
                builder = profile;
                profile.FirstPhase(1)
                    .MatchFeatures(profile.Distance(article => article.Embedding), profile.Bm25(article => article.Headline))
                    .SummaryFeatures(features);
            })
            .WithRankProfile<RankedArticle>("without-features", profile => profile
                .Inherits("with-features").MatchFeatures().SummaryFeatures());
        features[0] = RankExpression.Reference("changed_later");
        builder.MatchFeatures().SummaryFeatures();
        var schema = VespaSchemaBuilder.GenerateSchema<RankedArticle>(options);

        Assert.Contains("match-features: distance(field, vector_embedding) bm25(article_title)", schema);
        Assert.Contains("summary-features: firstPhase", schema);
        Assert.DoesNotContain("changed_later", schema);
        var child = schema.Split("rank-profile without-features inherits with-features")[1];
        Assert.Contains("match-features {}", child);
        Assert.Contains("summary-features {}", child);
    }

    [Fact]
    public void Schema_RejectsBm25OnAnAttributeWithoutAnIndex()
    {
        var error = Assert.Throws<InvalidOperationException>(() => VespaSchemaBuilder.GenerateSchema<InvalidBm25Article>());
        Assert.Contains("EnableBm25 requires an indexed string field", error.Message);
    }

    [VespaDocument("ranked_article")]
    private sealed record RankedArticle
    {
        [VespaField(Name = "article_title", IndexingMode = IndexingMode.SummaryIndex, EnableBm25 = true)]
        public string Headline { get; init; } = "";

        [VespaField(Name = "popularity_score")]
        public double Popularity { get; init; }

        [VespaField(Name = "vector_embedding")]
        [VespaTensor("tensor<float>(x[2])")]
        public float[]? Embedding { get; init; }
    }

    [VespaDocument("other_article")]
    [VespaRankProfile("original", FirstPhase = "original_score")]
    [VespaRankFunction("original_score", "1")]
    private sealed record OtherArticle;

    [VespaDocument("child_article", Inherits = "parent_article")]
    private sealed record ChildArticle
    {
        [VespaTensor("tensor<float>(x[2])")]
        public float[]? Embedding { get; init; }
    }

    [VespaDocument("invalid_bm25_article")]
    private sealed record InvalidBm25Article
    {
        [VespaField(EnableBm25 = true)]
        public string Title { get; init; } = "";
    }
}
